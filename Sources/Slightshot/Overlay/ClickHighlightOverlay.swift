import AppKit

/// Displays brief translucent click ripples inside the recording region when
/// `Settings.shared.highlightClicks` is enabled. Because its `windowID` is
/// passed to ScreenCaptureKit's `exceptingWindows`, ripples appear in the video.
final class ClickHighlightOverlay {
    private let panel: NSPanel
    private let rippleView: ClickRippleView
    private let selectionFrame: CGRect
    private var globalMonitor: Any?
    private var localMonitor: Any?

    var windowID: CGWindowID { CGWindowID(panel.windowNumber) }

    init(screen: NSScreen, selection: CGRect) {
        let frame = CGRect(
            x: screen.frame.minX + selection.minX,
            y: screen.frame.maxY - selection.maxY,
            width: selection.width,
            height: selection.height
        )
        selectionFrame = frame
        rippleView = ClickRippleView(frame: CGRect(origin: .zero, size: frame.size))
        panel = NSPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel],
                        backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hidesOnDeactivate = false
        panel.contentView = rippleView
    }

    func start() {
        panel.orderFrontRegardless()
        globalMonitor = NSEvent.addGlobalMonitorForEvents(
            matching: [.leftMouseDown, .rightMouseDown]
        ) { [weak self] _ in
            Task { @MainActor [weak self] in self?.recordClick(at: NSEvent.mouseLocation) }
        }
        localMonitor = NSEvent.addLocalMonitorForEvents(
            matching: [.leftMouseDown, .rightMouseDown]
        ) { [weak self] event in
            self?.recordClick(at: NSEvent.mouseLocation)
            return event
        }
    }

    func stop() {
        if let globalMonitor { NSEvent.removeMonitor(globalMonitor) }
        globalMonitor = nil
        if let localMonitor { NSEvent.removeMonitor(localMonitor) }
        localMonitor = nil
        panel.close()
    }

    private func recordClick(at screenPoint: CGPoint) {
        guard selectionFrame.contains(screenPoint) else { return }
        let local = CGPoint(x: screenPoint.x - selectionFrame.minX, y: screenPoint.y - selectionFrame.minY)
        rippleView.spawnRipple(at: local)
    }
}

private final class ClickRippleView: NSView {
    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        wantsLayer = true
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    func spawnRipple(at point: CGPoint) {
        guard let root = layer else { return }
        let startSize: CGFloat = 14
        let endSize: CGFloat = 46
        let ring = CAShapeLayer()
        ring.frame = CGRect(x: point.x - endSize / 2, y: point.y - endSize / 2, width: endSize, height: endSize)
        ring.fillColor = NSColor.systemYellow.withAlphaComponent(0.25).cgColor
        ring.strokeColor = NSColor.systemYellow.withAlphaComponent(0.95).cgColor
        ring.lineWidth = 2.5

        let smallRect = CGRect(x: (endSize - startSize) / 2, y: (endSize - startSize) / 2,
                               width: startSize, height: startSize)
        let largeRect = CGRect(x: 2, y: 2, width: endSize - 4, height: endSize - 4)
        let startPath = CGPath(ellipseIn: smallRect, transform: nil)
        let endPath = CGPath(ellipseIn: largeRect, transform: nil)
        ring.path = endPath
        ring.opacity = 0
        root.addSublayer(ring)

        let pathAnim = CABasicAnimation(keyPath: "path")
        pathAnim.fromValue = startPath
        pathAnim.toValue = endPath

        let fadeAnim = CABasicAnimation(keyPath: "opacity")
        fadeAnim.fromValue = 1.0
        fadeAnim.toValue = 0.0

        let group = CAAnimationGroup()
        group.animations = [pathAnim, fadeAnim]
        group.duration = 0.35
        group.timingFunction = CAMediaTimingFunction(name: .easeOut)
        group.isRemovedOnCompletion = false
        group.fillMode = .forwards
        ring.add(group, forKey: "ripple")

        Task { @MainActor [weak ring] in
            try? await Task.sleep(for: .milliseconds(380))
            ring?.removeFromSuperlayer()
        }
    }
}
