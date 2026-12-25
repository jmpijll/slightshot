import AppKit

/// Video frames and screenshot annotations share the same top-left source coordinates.
final class VideoCanvasView: NSView {
    let sourceSize: CGSize
    var onCommit: ((Annotation) -> Void)?
    var onSelect: ((UUID?) -> Void)?
    var onPause: (() -> Void)?
    var tool: Tool?
    var color: NSColor = .systemRed {
        didSet {
            if let entry = textEntry {
                entry.textColor = color
                entry.insertionPointColor = color
                entry.needsDisplay = true
            }
        }
    }
    var lineWidth: CGFloat = 4
    var fontSize: CGFloat = 24
    var onWidthChange: ((CGFloat) -> Void)?
    var onFontSizeChange: ((CGFloat) -> Void)?
    private var sizeScroll = AnnotationSizeScroll()
    private let sizeIndicator = AnnotationSizeIndicator()
    var annotations: [VideoAnnotation] = [] { didSet { invalidateCommittedCache() } }
    var selectedID: UUID?
    var time: TimeInterval = 0 { didSet { if oldValue != time { invalidateCommittedCache() } } }
    private var sourceImage: CGImage?
    private var hasPreparedBlur = false
    private var committedImage: CGImage?
    private var committedCacheValid = false
    private var renderedImage: CGImage?
    private var anchor: CGPoint?
    private var points: [CGPoint] = []
    private var live: Annotation?
    private var textEntry: TextEntryView?
    private var textOrigin: CGPoint = .zero
    private var textScale: CGFloat = 1

    init(sourceSize: CGSize) {
        self.sourceSize = sourceSize
        super.init(frame: .zero)
        wantsLayer = true
        layer?.backgroundColor = NSColor.black.cgColor
        setAccessibilityLabel("Video annotation canvas")
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }
    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        window?.acceptsMouseMovedEvents = true
        updateTrackingAreas()
    }

    override func layout() {
        super.layout()
        repositionTextEntry()
    }

    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        repositionTextEntry()
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for area in trackingAreas { removeTrackingArea(area) }
        addTrackingArea(NSTrackingArea(rect: bounds,
            options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self))
    }

    override func mouseMoved(with event: NSEvent) {
        sizeIndicator.move(to: convert(event.locationInWindow, from: nil), in: self)
    }

    override func mouseExited(with event: NSEvent) { sizeIndicator.hide() }

    var imageRect: CGRect {
        guard sourceSize.width > 0, sourceSize.height > 0, bounds.width > 0, bounds.height > 0 else {
            return .zero
        }
        let scale = min(bounds.width / sourceSize.width, bounds.height / sourceSize.height)
        guard scale.isFinite, scale > 0 else { return .zero }
        let size = CGSize(width: sourceSize.width * scale, height: sourceSize.height * scale)
        return CGRect(x: (bounds.width - size.width) / 2, y: (bounds.height - size.height) / 2,
                      width: size.width, height: size.height)
    }

    private var displayScale: CGFloat {
        guard sourceSize.width > 0, imageRect.width > 0 else { return 1 }
        return max(0.001, imageRect.width / sourceSize.width)
    }

    func showFrame(_ image: CGImage, at time: TimeInterval) {
        sourceImage = image
        self.time = time
        invalidateCommittedCache()
        if imageRect.width > 0 {
            let blurScale = CGFloat(image.width) / imageRect.width
            if !hasPreparedBlur, blurScale.isFinite, blurScale > 0 {
                hasPreparedBlur = true
                Task.detached(priority: .utility) {
                    RasterEffects.prewarmBlur(scale: blurScale)
                }
            }
        }
        refresh()
    }

    private func invalidateCommittedCache() {
        committedCacheValid = false
        committedImage = nil
    }

    func refresh() {
        guard let image = sourceImage, sourceSize.width > 0, sourceSize.height > 0 else { return }
        let previewScale = CGFloat(image.width) / sourceSize.width
        let fullBounds = CGRect(origin: .zero, size: sourceSize)

        if !committedCacheValid {
            let committed = annotations.filter { time >= $0.start && time < $0.end }.map(\.annotation)
            committedImage = committed.isEmpty
                ? image
                : Renderer.flatten(image: image, scale: previewScale, selection: fullBounds, annotations: committed)
            committedCacheValid = true
        }

        guard let base = committedImage else { return }
        if let live {
            renderedImage = Renderer.flatten(image: base, scale: previewScale,
                                             selection: fullBounds, annotations: [live])
        } else {
            renderedImage = base
        }
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.black.setFill()
        bounds.fill()
        let rect = imageRect
        guard let image = renderedImage, !rect.isEmpty else { return }
        NSImage(cgImage: image, size: sourceSize).draw(in: rect, from: .zero,
            operation: .copy, fraction: 1, respectFlipped: true, hints: nil)
        if let selected = annotations.first(where: { $0.id == selectedID }),
           time >= selected.start, time < selected.end {
            let scale = displayScale
            let box = selected.annotation.selectionBounds
            let outline = CGRect(x: rect.minX + box.minX * scale, y: rect.minY + box.minY * scale,
                                 width: box.width * scale, height: box.height * scale)
            let path = NSBezierPath(rect: outline)
            path.setLineDash([4, 3], count: 2, phase: 0)
            path.lineWidth = 1
            NSColor.white.setStroke()
            path.stroke()
        }
    }

    private func sourcePoint(_ event: NSEvent) -> CGPoint {
        let p = convert(event.locationInWindow, from: nil)
        let rect = imageRect
        let scale = displayScale
        guard rect.width > 0, scale > 0 else { return .zero }
        return CGPoint(x: min(sourceSize.width, max(0, (p.x - rect.minX) / scale)),
                       y: min(sourceSize.height, max(0, (p.y - rect.minY) / scale)))
    }

    override func mouseDown(with event: NSEvent) {
        sizeIndicator.hide()
        commitTextEntry()
        guard imageRect.contains(convert(event.locationInWindow, from: nil)), sourceImage != nil else { return }
        onPause?()
        window?.makeFirstResponder(self)
        let point = sourcePoint(event)
        guard let tool, tool != .select else {
            let tolerance = 8 / displayScale
            let hit = annotations.reversed().first {
                time >= $0.start && time < $0.end && $0.annotation.hitTest(point, tolerance: tolerance)
            }
            onSelect?(hit?.id)
            return
        }
        if tool == .text { beginText(at: point); return }
        anchor = point
        points = [point]
        live = makeAnnotation(at: point, constrained: event.modifierFlags.contains(.shift))
        refresh()
    }

    override func mouseDragged(with event: NSEvent) {
        sizeIndicator.move(to: convert(event.locationInWindow, from: nil), in: self)
        guard anchor != nil else { return }
        let point = sourcePoint(event)
        if tool == .pen || tool == .marker,
           let last = points.last, last.distance(to: point) * displayScale < 1.5 {
            return
        }
        points.append(point)
        live = makeAnnotation(at: point, constrained: event.modifierFlags.contains(.shift))
        refresh()
    }

    override func mouseUp(with event: NSEvent) {
        guard anchor != nil else { return }
        if let live {
            // A click places a numbered step or a pen dot; other shapes need a visible extent.
            let hasExtent = points.dropFirst().contains {
                hypot($0.x - points[0].x, $0.y - points[0].y) >= 1
            }
            if [.step, .pen, .marker].contains(tool) || hasExtent { onCommit?(live) }
        }
        live = nil
        anchor = nil
        points = []
        refresh()
    }

    override func scrollWheel(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        handleSizeScroll(event, at: point)
    }

    func handleSizeScroll(_ event: NSEvent, at point: CGPoint) {
        guard sourceImage != nil, imageRect.contains(point), let tool,
              AnnotationSizeScroll.supports(tool), textEntry == nil else {
            sizeScroll.reset()
            super.scrollWheel(with: event)
            return
        }
        guard event.momentumPhase.isEmpty else { return }
        if event.phase.contains(.began) { sizeScroll.reset() }
        let delta = event.scrollingDeltaY * (event.isDirectionInvertedFromDevice ? -1 : 1)
        guard let change = sizeScroll.adjust(tool: tool, width: lineWidth, fontSize: fontSize,
                                            delta: delta, precise: event.hasPreciseScrollingDeltas) else { return }
        if change.isText {
            fontSize = change.value
            onFontSizeChange?(change.value)
        } else {
            lineWidth = change.value
            onWidthChange?(change.value)
            if var annotation = live {
                annotation.lineWidth = change.value * tool.widthMultiplier / displayScale
                live = annotation
                refresh()
            }
        }
        sizeIndicator.show(change, at: point, in: self)
    }

    func resetSizeScroll() { sizeScroll.reset(); sizeIndicator.hide() }

    private func makeAnnotation(at point: CGPoint, constrained: Bool) -> Annotation? {
        guard let start = anchor, let tool else { return nil }
        var end = point
        if constrained {
            let dx = point.x - start.x, dy = point.y - start.y
            let angle = (atan2(dy, dx) / (.pi / 4)).rounded() * (.pi / 4)
            end = CGPoint(x: start.x + cos(angle) * hypot(dx, dy), y: start.y + sin(angle) * hypot(dx, dy))
        }
        let rect = constrained
            ? CGRect(square: start, toward: point, within: CGRect(origin: .zero, size: sourceSize))
            : CGRect(corner: start, corner: point)

        let shape: Annotation.Shape
        switch tool {
        case .pen, .marker: shape = .stroke(points: points)
        case .line: shape = .line(from: start, to: end)
        case .arrow: shape = .arrow(from: start, to: end)
        case .rectangle: shape = .rectangle(rect)
        case .ellipse: shape = .ellipse(rect)
        case .spotlight: shape = .spotlight(CGRect(corner: start, corner: point))
        case .blur: shape = .blur(CGRect(corner: start, corner: point))
        case .pixelate: shape = .pixelate(CGRect(corner: start, corner: point))
        case .step:
            shape = .step(number: Annotation.nextStepNumber(in: annotations.map(\.annotation)), center: start)
        case .text, .select: return nil
        }
        let scale = displayScale
        return Annotation(shape: shape, color: color, lineWidth: lineWidth * tool.widthMultiplier / scale,
                          alpha: tool.strokeAlpha, fontSize: fontSize / scale,
                          rasterScale: tool == .blur || tool == .pixelate ? 1 / scale : 1,
                          stepScale: tool == .step ? 1 / scale : 1)
    }

    private func beginText(at point: CGPoint) {
        let rect = imageRect
        let scale = displayScale
        guard !rect.isEmpty, scale > 0 else { return }
        let origin = CGPoint(x: rect.minX + point.x * scale, y: rect.minY + point.y * scale)
        let entry = TextEntryView(origin: origin, color: color, fontSize: fontSize,
                                  maxWidth: max(64, rect.maxX - origin.x))
        textOrigin = point
        textScale = 1 / scale
        entry.onCommit = { [weak self] _ in self?.commitTextEntry() }
        entry.onCancel = { [weak self] in
            self?.textEntry?.removeFromSuperview()
            self?.textEntry = nil
            self?.window?.makeFirstResponder(self)
        }
        addSubview(entry)
        textEntry = entry
        window?.makeFirstResponder(entry)
    }

    /// Repositions and rescales an active text entry field when the editor window resizes.
    private func repositionTextEntry() {
        guard let entry = textEntry else { return }
        let rect = imageRect
        let scale = displayScale
        guard !rect.isEmpty, scale > 0 else { return }
        let origin = CGPoint(x: rect.minX + textOrigin.x * scale, y: rect.minY + textOrigin.y * scale)
        let previousFont = entry.font?.pointSize ?? fontSize
        let scaledFont = max(8, previousFont * textScale * scale)
        textScale = 1 / scale
        entry.font = NSFont.systemFont(ofSize: scaledFont, weight: .semibold)
        entry.textContainer?.size = NSSize(width: max(64, rect.maxX - origin.x),
                                           height: .greatestFiniteMagnitude)
        entry.setFrameOrigin(origin)
        entry.resizeToFit()
    }

    func commitTextEntry() {
        guard let entry = textEntry else { return }
        let text = entry.string
        let textColor = entry.textColor ?? color
        let origin = CGPoint(x: textOrigin.x + entry.textContainerOrigin.x * textScale,
                             y: textOrigin.y + entry.textContainerOrigin.y * textScale)
        entry.removeFromSuperview()
        textEntry = nil
        if !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            onCommit?(Annotation(shape: .text(text, origin: origin, wrapWidth: entry.wrapWidth), color: textColor,
                                 lineWidth: lineWidth, fontSize: entry.font?.pointSize ?? fontSize,
                                 textScale: textScale))
        }
        window?.makeFirstResponder(self)
    }
}
