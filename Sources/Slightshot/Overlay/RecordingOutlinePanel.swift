import AppKit

/// A click-through boundary sized tightly around the recording selection so it
/// never allocates a full-screen backing store. ScreenCaptureKit excludes this
/// panel along with every other Slightshot window.
final class RecordingOutlinePanel: NSPanel {
    init(screen: NSScreen, selection: CGRect) {
        let panelFrame = CGRect(
            x: screen.frame.minX + selection.minX,
            y: screen.frame.maxY - selection.maxY,
            width: selection.width,
            height: selection.height
        )
        super.init(contentRect: panelFrame, styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered, defer: false)
        isReleasedWhenClosed = false
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        ignoresMouseEvents = true
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        hidesOnDeactivate = false
        contentView = RecordingOutlineView(frame: CGRect(origin: .zero, size: panelFrame.size))
        setAccessibilityElement(false)
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

private final class RecordingOutlineView: NSView {
    override var isFlipped: Bool { true }

    override init(frame: CGRect) {
        super.init(frame: frame)
        setAccessibilityElement(false)
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func draw(_ dirtyRect: NSRect) {
        // Four points inside the exact crop edge: dark / red / red / dark.
        // The contrast remains readable over both light and dark source content.
        fillRing(inset: 0, width: 4, color: NSColor(srgbRed: 0.09, green: 0.09, blue: 0.1, alpha: 1))
        fillRing(inset: 1, width: 2, color: NSColor(srgbRed: 1, green: 0.231, blue: 0.188, alpha: 1))
    }

    private func fillRing(inset: CGFloat, width: CGFloat, color: NSColor) {
        let outer = bounds.insetBy(dx: inset, dy: inset)
        let inner = bounds.insetBy(dx: inset + width, dy: inset + width)
        guard !outer.isNull, !outer.isEmpty else { return }
        let path = NSBezierPath(rect: outer)
        if !inner.isNull, !inner.isEmpty { path.appendRect(inner) }
        path.windingRule = .evenOdd
        color.setFill()
        path.fill()
    }
}
