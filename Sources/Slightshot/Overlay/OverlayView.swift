import AppKit

nonisolated enum CaptureAction: Sendable {
    case copy, save, saveAs, print, pin
}

@MainActor
protocol OverlayViewDelegate: AnyObject {
    func overlayDidCancel(_ view: OverlayView)
    func overlayDidTakeOver(_ view: OverlayView)
    func overlay(_ view: OverlayView, didComplete action: CaptureAction, image: CGImage)
    func overlay(_ view: OverlayView, didRequestRecording selection: CGRect)
}

/// The interactive capture surface for one display.
///
/// Coordinates throughout are *flipped display points* (origin top-left), which
/// is the same space `Annotation` and `Renderer` use, so nothing has to be
/// converted between drawing on screen and writing the file.
final class OverlayView: NSView {
    let source: EditorImageSource
    let capturedDisplay: CapturedDisplay?
    weak var delegate: OverlayViewDelegate?

    weak var toolbarHost: NSView?
    var snapWindows: [SnapWindow] = [] {
        didSet {
            canvas.hintText = snapWindows.isEmpty
                ? "Drag to select an area  ·  Esc to cancel"
                : "Drag to select  ·  Space / click window to snap  ·  Esc to cancel"
        }
    }

    // MARK: Subviews

    private let screenshotView: ScreenshotView
    private let dimView = DimView()
    let canvas = CanvasView()
    var magnifier: MagnifierView?
    var textEntry: TextEntryView?
    var sizeScroll = AnnotationSizeScroll()
    let sizeIndicator = AnnotationSizeIndicator()
    let toast = OverlayToastView()
    lazy var toolbars: ToolbarController = {
        let controller = ToolbarController(host: toolbarHost ?? self, color: color, lineWidth: lineWidth,
                                           allowsRecording: capturedDisplay != nil)
        controller.delegate = self
        return controller
    }()

    // MARK: Editing state

    /// On a captured display the selection sits on the device pixel grid so its outline matches the export.
    var selection: CGRect? {
        didSet {
            if capturedDisplay != nil { selection = selection?.pixelAligned(scale: source.scale) }
            canvas.selection = selection
            if selection != nil { canvas.snapRect = nil }
            dimView.update(hole: selection)
            layoutToolbars()
        }
    }
    var annotations: [Annotation] = [] { didSet { canvas.annotations = annotations } }
    var undoStack: [[Annotation]] = []
    var redoStack: [[Annotation]] = [] { didSet { updateRedoAvailability() } }
    var selectedAnnotationID: UUID? { didSet { canvas.selectedAnnotationID = selectedAnnotationID } }
    var activeTool: Tool? { toolbars.activeTool }

    var color: NSColor
    var lineWidth: CGFloat
    var fontSize: CGFloat
    var lastPointerLocation: CGPoint?
    var editingTextSnapshot: TextEditSnapshot?

    enum DragState {
        case none
        case pendingSelection(anchor: CGPoint)
        case newSelection(anchor: CGPoint, snapRect: CGRect?)
        case moveSelection(grabOffset: CGPoint)
        case resizeSelection(SelectionHandle)
        case drawing(start: CGPoint, points: [CGPoint])
        case moveAnnotation(id: UUID, lastPoint: CGPoint, before: [Annotation])
        case resizeAnnotation(id: UUID, handle: SelectionHandle, before: [Annotation])

        /// Toolbars stay hidden while the initial rectangle is still being dragged out.
        var isNotNewSelection: Bool {
            if case .newSelection = self { return false }
            return true
        }
    }
    var drag: DragState = .none
    private var copyOnRelease = false

    // MARK: - Init

    convenience init(display: CapturedDisplay) {
        self.init(source: display.source, capturedDisplay: display)
    }

    init(source: EditorImageSource, capturedDisplay: CapturedDisplay? = nil) {
        self.source = source
        self.capturedDisplay = capturedDisplay
        let settings = Settings.shared
        self.color = settings.annotationColor
        self.lineWidth = settings.lineWidth
        self.fontSize = settings.fontSize
        self.screenshotView = ScreenshotView(image: source.image, frame: source.bounds)
        let size = capturedDisplay == nil ? CGSize(width: max(640, source.size.width),
                                                  height: max(460, source.size.height)) : source.size
        super.init(frame: NSRect(origin: .zero, size: size))

        wantsLayer = true
        autoresizesSubviews = false

        screenshotView.frame = source.bounds
        dimView.frame = bounds
        dimView.opacity = settings.dimOpacity
        canvas.frame = bounds
        canvas.onSourceVisibilityChanged = { [weak screenshotView] rect in screenshotView?.exclude(rect) }
        canvas.sourceImage = source.image
        canvas.imageScale = source.scale
        canvas.alignSelectionToPoints = false
        canvas.dimensionScale = capturedDisplay == nil ? source.scale : 1
        canvas.showDimensions = settings.showDimensions

        addSubview(screenshotView)
        addSubview(dimView)
        addSubview(canvas)
        dimView.update(hole: nil)
        if capturedDisplay == nil {
            layer?.backgroundColor = NSColor.windowBackgroundColor.cgColor
        }
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        guard window != nil else { return }
        updateTrackingAreas()
        window?.makeFirstResponder(self)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas { removeTrackingArea(area) }
        addTrackingArea(NSTrackingArea(
            rect: bounds,
            options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect],
            owner: self
        ))
    }

    // MARK: - Chrome visibility

    /// Shows the "drag to select" hint only on the display the pointer is on.
    func prepare(isUnderMouse: Bool) {
        canvas.showHint = isUnderMouse
        if isUnderMouse {
            let point = convert(window?.mouseLocationOutsideOfEventStream ?? .zero, from: nil)
            lastPointerLocation = point
            updateSnapHighlight(at: point)
            updateMagnifier(at: point)
        }
    }

    /// Called when the user starts working on a different display. Clears all
    /// capture state so only one monitor holds an active selection or toolbars.
    func relinquish() {
        cancelTextEntry()
        drag = .none
        selectedAnnotationID = nil
        canvas.liveAnnotation = nil
        canvas.snapRect = nil
        annotations.removeAll()
        clearHistory()
        selection = nil
        hideMagnifier()
        sizeIndicator.hide()
        toast.hide()
        canvas.showHint = false
        toolbars.hidePalette()
    }

    func location(of event: NSEvent) -> CGPoint {
        convert(event.locationInWindow, from: nil)
    }

    // MARK: - Mouse

    override func mouseEntered(with event: NSEvent) {
        let point = location(of: event)
        lastPointerLocation = point
        if selection == nil {
            canvas.showHint = true
            updateSnapHighlight(at: point)
        }
        updateMagnifier(at: point)
    }

    override func mouseExited(with event: NSEvent) {
        sizeIndicator.hide()
        hideMagnifier()
        canvas.snapRect = nil
    }

    override func mouseMoved(with event: NSEvent) {
        let point = location(of: event)
        lastPointerLocation = point
        updateSnapHighlight(at: point)
        updateMagnifier(at: point)
        updateCursor(at: point)
    }

    override func mouseDown(with event: NSEvent) {
        sizeIndicator.hide()
        delegate?.overlayDidTakeOver(self)
        canvas.showHint = false
        commitTextEntry()

        let point = location(of: event)
        lastPointerLocation = point

        if event.clickCount == 2, let selection, selection.contains(point), handleDoubleClick(at: point) {
            return
        }

        if let selection, handleSelectionMouseDown(at: point, in: selection) {
            return
        }

        // Anywhere else: a fresh selection, which discards the current one only once the press is dragged.
        copyOnRelease = event.modifierFlags.contains(.command)
        let anchor = clampToBounds(point)
        if selection == nil {
            beginNewSelection(at: anchor, snapRect: canvas.snapRect)
        } else {
            drag = .pendingSelection(anchor: anchor)
        }
    }

    private func handleDoubleClick(at point: CGPoint) -> Bool {
        guard activeTool == nil || activeTool == .select else { return false }
        if let textHit = hitAnnotation(at: point), case .text = textHit.annotation.shape {
            beginEditingTextAnnotation(at: textHit.index)
            return true
        }
        if activeTool == nil || hitAnnotation(at: point) == nil {
            performDefaultAction()
            return true
        }
        return false
    }

    private func handleSelectionMouseDown(at point: CGPoint, in selection: CGRect) -> Bool {
        if activeTool == .select, let selectedID = selectedAnnotationID,
           let selected = annotations.first(where: { $0.id == selectedID }),
           selected.isResizable,
           let handle = annotationResizeHandle(at: point, for: selected) {
            drag = .resizeAnnotation(id: selectedID, handle: handle, before: annotations)
            return true
        }
        if let handle = SelectionHandle.hit(point, in: selection, zoom: viewingZoom) {
            drag = .resizeSelection(handle)
            return true
        }
        guard selection.contains(point) else { return false }
        if activeTool == .select {
            if let hit = hitAnnotation(at: point) {
                selectedAnnotationID = hit.annotation.id
                drag = .moveAnnotation(id: hit.annotation.id, lastPoint: point, before: annotations)
            } else {
                selectedAnnotationID = nil
                drag = .moveSelection(grabOffset: CGPoint(x: point.x - selection.minX,
                                                          y: point.y - selection.minY))
            }
            return true
        }
        if let tool = activeTool {
            if tool == .text {
                beginTextEntry(at: point)
            } else {
                drag = .drawing(start: point, points: [point])
                if [.step, .pen, .marker].contains(tool) {
                    canvas.liveAnnotation = makeAnnotation(start: point, current: point,
                                                           points: [point], constrained: false)
                }
                updateRedoAvailability()
            }
            return true
        }
        drag = .moveSelection(grabOffset: CGPoint(x: point.x - selection.minX, y: point.y - selection.minY))
        return true
    }

    private func beginNewSelection(at anchor: CGPoint, snapRect: CGRect? = nil) {
        selectedAnnotationID = nil
        annotations.removeAll()
        clearHistory()
        drag = .newSelection(anchor: anchor, snapRect: snapRect)
        selection = CGRect(corner: anchor, corner: anchor)
    }

    override func mouseDragged(with event: NSEvent) {
        let point = clampToBounds(location(of: event))
        lastPointerLocation = point
        moveSizeIndicator(at: location(of: event))
        if case .pendingSelection(let anchor) = drag, point.distance(to: anchor) * viewingZoom >= 4 {
            beginNewSelection(at: anchor)
        }

        switch drag {
        case .none, .pendingSelection:
            break

        case .newSelection(let anchor, _):
            selection = event.modifierFlags.contains(.shift)
                ? CGRect(square: anchor, toward: point, within: source.bounds)
                : CGRect(corner: anchor, corner: point)
            updateMagnifier(at: point)

        case .moveSelection(let grabOffset):
            guard let current = selection else { break }
            var origin = CGPoint(x: point.x - grabOffset.x, y: point.y - grabOffset.y)
            origin.x = min(max(0, origin.x), source.size.width - current.width)
            origin.y = min(max(0, origin.y), source.size.height - current.height)
            selection = CGRect(origin: origin, size: current.size)

        case .resizeSelection(let handle):
            guard let current = selection else { break }
            selection = handle.resized(current, to: point).clamped(to: source.bounds)
            updateMagnifier(at: point)

        case .drawing(let start, var points):
            guard let selection else { break }
            let confined = CGPoint(x: min(max(selection.minX, point.x), selection.maxX),
                                   y: min(max(selection.minY, point.y), selection.maxY))
            if activeTool == .pen || activeTool == .marker,
               let last = points.last, last.distance(to: confined) * viewingZoom < 1.5 {
                break
            }
            points.append(confined)
            drag = .drawing(start: start, points: points)
            canvas.liveAnnotation = makeAnnotation(start: start, current: confined, points: points,
                                                   constrained: event.modifierFlags.contains(.shift))
            updateRedoAvailability()

        case .moveAnnotation(let id, let lastPoint, let before):
            guard let index = annotations.firstIndex(where: { $0.id == id }) else { break }
            let delta = CGSize(width: point.x - lastPoint.x, height: point.y - lastPoint.y)
            annotations[index].translate(by: delta)
            drag = .moveAnnotation(id: id, lastPoint: point, before: before)

        case .resizeAnnotation(let id, let handle, let before):
            guard let selection, let index = annotations.firstIndex(where: { $0.id == id }) else { break }
            annotations[index].resize(handle: handle, to: point, within: selection)
            drag = .resizeAnnotation(id: id, handle: handle, before: before)
        }
    }

    override func mouseUp(with event: NSEvent) {
        switch drag {
        case .drawing:
            if let live = canvas.liveAnnotation {
                commitAnnotation(live)
                canvas.liveAnnotation = nil
            }
        case .newSelection(_, let snapRect):
            let minSide: CGFloat = capturedDisplay == nil ? 1 / source.scale : 4
            if let selection, selection.width < minSide || selection.height < minSide {
                if let snapRect, snapRect.width >= minSide, snapRect.height >= minSide {
                    self.selection = snapRect
                    if copyOnRelease {
                        drag = .none
                        copyOnRelease = false
                        perform(.copy)
                        return
                    }
                } else {
                    self.selection = nil
                    canvas.showHint = true
                }
            } else if copyOnRelease {
                drag = .none
                copyOnRelease = false
                perform(.copy)
                return
            }
        case .moveAnnotation(_, _, let before), .resizeAnnotation(_, _, let before):
            recordMutation(from: before)
        default:
            break
        }
        drag = .none
        updateRedoAvailability()
        copyOnRelease = false
        if selection != nil { hideMagnifier() }
        layoutToolbars()
        if selection != nil { toolbars.restoreRememberedTool() }
        updateCursor(at: location(of: event))
    }

    override func rightMouseDown(with event: NSEvent) {
        delegate?.overlayDidCancel(self)
    }

    private func updateSnapHighlight(at point: CGPoint) {
        guard selection == nil, !snapWindows.isEmpty else {
            canvas.snapRect = nil
            return
        }
        canvas.snapRect = WindowSnapper.hitTest(point, in: snapWindows)
    }

    private func hitAnnotation(at point: CGPoint) -> (index: Int, annotation: Annotation)? {
        let tolerance = 8 / viewingZoom
        for index in annotations.indices.reversed()
        where annotations[index].hitTest(point, tolerance: tolerance) {
            return (index, annotations[index])
        }
        return nil
    }

    private func annotationResizeHandle(at point: CGPoint, for annotation: Annotation) -> SelectionHandle? {
        let corners: [SelectionHandle] = [.topLeft, .topRight, .bottomLeft, .bottomRight]
        let bounds = annotation.selectionBounds
        return corners.first { $0.hitRect(in: bounds, zoom: viewingZoom).contains(point) }
    }

    private func updateCursor(at point: CGPoint) {
        moveSizeIndicator(at: point)
        guard let selection else { NSCursor.crosshair.set(); return }
        if activeTool == .select, let id = selectedAnnotationID,
           let selected = annotations.first(where: { $0.id == id }),
           selected.isResizable,
           let handle = annotationResizeHandle(at: point, for: selected) {
            handle.cursor.set()
            return
        }
        if let handle = SelectionHandle.hit(point, in: selection, zoom: viewingZoom) {
            handle.cursor.set()
        } else if activeTool == .select, selection.contains(point) {
            (hitAnnotation(at: point) != nil ? NSCursor.openHand : NSCursor.arrow).set()
        } else if activeTool != nil, selection.contains(point) {
            NSCursor.crosshair.set()
        } else if selection.contains(point) {
            NSCursor.openHand.set()
        } else {
            NSCursor.crosshair.set()
        }
    }
}
