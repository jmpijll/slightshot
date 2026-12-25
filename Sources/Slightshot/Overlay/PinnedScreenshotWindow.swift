import AppKit

/// Retains floating pinned screenshot windows until the user closes them.
final class PinnedWindowManager {
    static let shared = PinnedWindowManager()
    private var windows: [PinnedScreenshotWindow] = []

    var hasVisibleWindows: Bool { windows.contains { $0.isVisible } }

    @discardableResult
    func pin(image: CGImage, scale: CGFloat = 1) -> PinnedScreenshotWindow {
        let window = PinnedScreenshotWindow(image: image, scale: scale) { [weak self] closing in
            self?.windows.removeAll { $0 === closing }
        }
        windows.append(window)
        window.orderFrontRegardless()
        return window
    }

    func closeAll() {
        let copy = windows
        windows.removeAll()
        for window in copy { window.close() }
    }
}

/// Borderless, always-on-top floating screenshot reference window.
/// Drag anywhere to reposition, scroll to zoom (25%–400%), ⌘C to copy, ⌘S to save,
/// and Esc / ⌘W / double-click / right-click menu to close.
final class PinnedScreenshotWindow: NSPanel {
    private let image: CGImage
    private let imageScale: CGFloat
    private let baseSize: CGSize
    private var zoom: CGFloat = 1
    private let onClosed: (PinnedScreenshotWindow) -> Void

    static let minZoom: CGFloat = 0.25
    static let maxZoom: CGFloat = 4.0

    init(image: CGImage, scale: CGFloat = 1, onClosed: @escaping (PinnedScreenshotWindow) -> Void) {
        self.image = image
        let effectiveScale = scale.isFinite && scale > 0 ? scale : 1
        self.imageScale = effectiveScale
        self.onClosed = onClosed

        let natural = CGSize(width: max(24, CGFloat(image.width) / effectiveScale),
                             height: max(24, CGFloat(image.height) / effectiveScale))
        let screen = NSScreen.screen(containing: NSEvent.mouseLocation) ?? NSScreen.main
        let maxFit = screen.map { CGSize(width: $0.visibleFrame.width * 0.7, height: $0.visibleFrame.height * 0.7) }
            ?? CGSize(width: 900, height: 600)
        let fitScale = min(1, maxFit.width / natural.width, maxFit.height / natural.height)
        self.baseSize = natural
        self.zoom = max(Self.minZoom, fitScale)

        let initialSize = CGSize(width: (natural.width * zoom).rounded(),
                                 height: (natural.height * zoom).rounded())
        let origin: CGPoint
        if let screen {
            origin = CGPoint(x: screen.visibleFrame.midX - initialSize.width / 2,
                             y: screen.visibleFrame.midY - initialSize.height / 2)
        } else {
            origin = CGPoint(x: 120, y: 120)
        }

        super.init(contentRect: CGRect(origin: origin, size: initialSize),
                   styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered, defer: false)
        isReleasedWhenClosed = false
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isMovableByWindowBackground = true
        hidesOnDeactivate = false
        setAccessibilityLabel("Pinned screenshot")

        let content = PinnedImageView(image: image, frame: CGRect(origin: .zero, size: initialSize))
        content.onDoubleClick = { [weak self] in self?.close() }
        content.onScrollZoom = { [weak self] delta in self?.adjustZoom(by: delta) }
        content.onCopy = { [weak self] in self?.copyImage() }
        content.onSave = { [weak self] in self?.saveImage() }
        content.onResetZoom = { [weak self] in self?.setZoom(1) }
        content.onClose = { [weak self] in self?.close() }
        contentView = content
    }

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }

    var currentZoom: CGFloat { zoom }

    func setZoom(_ newZoom: CGFloat) {
        let clamped = min(Self.maxZoom, max(Self.minZoom, newZoom))
        guard abs(clamped - zoom) > 0.001 else { return }
        zoom = clamped
        let center = CGPoint(x: frame.midX, y: frame.midY)
        let size = CGSize(width: max(24, (baseSize.width * zoom).rounded()),
                          height: max(24, (baseSize.height * zoom).rounded()))
        let nextFrame = CGRect(x: center.x - size.width / 2, y: center.y - size.height / 2,
                               width: size.width, height: size.height)
        setFrame(nextFrame, display: true)
    }

    func adjustZoom(by delta: CGFloat) {
        let factor: CGFloat = delta > 0 ? 1.06 : (1.0 / 1.06)
        setZoom(zoom * factor)
    }

    private func copyImage() {
        OutputService.copyToClipboard(image, scale: imageScale)
        OutputService.playShutter()
    }

    private func saveImage() {
        _ = OutputService.saveAs(image, scale: imageScale)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard event.type == .keyDown, event.modifierFlags.contains(.command),
              let chars = event.charactersIgnoringModifiers?.lowercased() else {
            return super.performKeyEquivalent(with: event)
        }
        switch chars {
        case "c": copyImage(); return true
        case "s": saveImage(); return true
        case "w": close(); return true
        case "0": setZoom(1); return true
        case "+", "=": setZoom(zoom * 1.15); return true
        case "-": setZoom(zoom / 1.15); return true
        default: return super.performKeyEquivalent(with: event)
        }
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { close(); return }
        super.keyDown(with: event)
    }

    override func cancelOperation(_ sender: Any?) { close() }

    override func close() {
        super.close()
        onClosed(self)
    }
}

private final class PinnedImageView: NSView {
    private let image: CGImage
    var onDoubleClick: (() -> Void)?
    var onScrollZoom: ((CGFloat) -> Void)?
    var onCopy: (() -> Void)?
    var onSave: (() -> Void)?
    var onResetZoom: (() -> Void)?
    var onClose: (() -> Void)?

    init(image: CGImage, frame: CGRect) {
        self.image = image
        super.init(frame: frame)
        wantsLayer = true
        autoresizingMask = [.width, .height]
        layer?.cornerRadius = 6
        layer?.masksToBounds = true
        layer?.borderWidth = 1
        layer?.borderColor = NSColor.white.withAlphaComponent(0.32).cgColor
        layer?.contents = image
        layer?.contentsGravity = .resize
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 {
            onDoubleClick?()
            return
        }
        super.mouseDown(with: event)
    }

    override func scrollWheel(with event: NSEvent) {
        guard event.scrollingDeltaY != 0 else { return }
        let delta = event.scrollingDeltaY * (event.isDirectionInvertedFromDevice ? -1 : 1)
        onScrollZoom?(delta)
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let menu = NSMenu()
        let copyItem = NSMenuItem(title: "Copy", action: #selector(handleCopy), keyEquivalent: "c")
        copyItem.target = self
        menu.addItem(copyItem)

        let saveItem = NSMenuItem(title: "Save As…", action: #selector(handleSave), keyEquivalent: "s")
        saveItem.target = self
        menu.addItem(saveItem)

        let resetItem = NSMenuItem(title: "Actual Size (100%)", action: #selector(handleResetZoom), keyEquivalent: "0")
        resetItem.target = self
        menu.addItem(resetItem)

        menu.addItem(.separator())

        let closeItem = NSMenuItem(title: "Close", action: #selector(handleClose), keyEquivalent: "w")
        closeItem.target = self
        menu.addItem(closeItem)
        return menu
    }

    @objc private func handleCopy() { onCopy?() }
    @objc private func handleSave() { onSave?() }
    @objc private func handleResetZoom() { onResetZoom?() }
    @objc private func handleClose() { onClose?() }
}
