import AppKit

/// Transient floating pill used for quick confirmation messages (e.g. `#HEX` copy or OCR result).
final class OverlayToastView: NSView {
    private var dismissal: Task<Void, Never>?
    private let label = NSTextField(labelWithString: "")
    private let swatch = NSView()

    init() {
        super.init(frame: .zero)
        wantsLayer = true
        layer?.cornerRadius = 9
        layer?.masksToBounds = true
        layer?.backgroundColor = NSColor.black.withAlphaComponent(0.82).cgColor
        layer?.borderWidth = 1
        layer?.borderColor = NSColor.white.withAlphaComponent(0.22).cgColor

        swatch.wantsLayer = true
        swatch.layer?.cornerRadius = 3
        swatch.layer?.borderWidth = 1
        swatch.layer?.borderColor = NSColor.white.withAlphaComponent(0.6).cgColor
        swatch.translatesAutoresizingMaskIntoConstraints = false
        swatch.widthAnchor.constraint(equalToConstant: 14).isActive = true
        swatch.heightAnchor.constraint(equalToConstant: 14).isActive = true

        label.font = .systemFont(ofSize: 13, weight: .medium)
        label.textColor = .white

        let stack = NSStackView(views: [swatch, label])
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = 8
        stack.edgeInsets = NSEdgeInsets(top: 7, left: 12, bottom: 7, right: 12)
        stack.translatesAutoresizingMaskIntoConstraints = false
        addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: leadingAnchor),
            stack.trailingAnchor.constraint(equalTo: trailingAnchor),
            stack.topAnchor.constraint(equalTo: topAnchor),
            stack.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        isHidden = true
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    func show(_ message: String, swatchColor: NSColor? = nil, in host: NSView, duration: Duration = .seconds(1.4)) {
        dismissal?.cancel()
        label.stringValue = message
        swatch.isHidden = swatchColor == nil
        swatch.layer?.backgroundColor = swatchColor?.cgColor
        if superview !== host { removeFromSuperview(); host.addSubview(self) }
        layoutSubtreeIfNeeded()
        let size = fittingSize
        let x = (host.bounds.width - size.width) / 2
        let y = min(max(16, host.bounds.height * 0.1), host.bounds.height - size.height - 16)
        frame = CGRect(origin: CGPoint(x: x.rounded(), y: y.rounded()), size: size)
        isHidden = false

        dismissal = Task { [weak self] in
            try? await Task.sleep(for: duration)
            guard !Task.isCancelled else { return }
            self?.isHidden = true
        }
    }

    func hide() {
        dismissal?.cancel()
        isHidden = true
    }
}
