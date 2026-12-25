import AppKit
import Carbon.HIToolbox
import SwiftUI

/// Click, then press a combination. Escape clears it, Return leaves it unchanged.
/// Global shortcuts are suspended while it listens.
final class ShortcutRecorderView: NSView {
    var combo: KeyCombo { didSet { needsDisplay = true } }
    /// Returns false to refuse a combination and keep listening.
    var onRecord: ((KeyCombo) -> Bool)?
    var onClear: (() -> Void)?

    private var recording = false { didSet { needsDisplay = true } }
    private let tokens = RecorderMonitorTokens()

    init(combo: KeyCombo) {
        self.combo = combo
        super.init(frame: NSRect(x: 0, y: 0, width: 150, height: 24))
        wantsLayer = true
        layer?.cornerRadius = 6
        setAccessibilityRole(.button)
        setAccessibilityLabel("Keyboard shortcut")
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override var acceptsFirstResponder: Bool { true }
    override var intrinsicContentSize: NSSize { NSSize(width: 150, height: 24) }

    override func mouseDown(with event: NSEvent) {
        if recording { stopRecording() } else { startRecording() }
    }

    private func startRecording() {
        // Becoming first responder stops any other recorder, which resumes hotkeys.
        window?.makeFirstResponder(self)
        recording = true
        HotKeyCenter.shared.setSuspended(true)
        let resignObserver = NotificationCenter.default.addObserver(
            forName: NSWindow.didResignKeyNotification, object: window, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.stopRecording() }
        }
        // A local monitor beats `keyDown`, which never sees ⌘-combinations that
        // the main menu would otherwise swallow.
        let monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .flagsChanged]) { [weak self] event in
            guard let self, self.recording else { return event }
            if event.type == .keyDown { self.handleKeyDown(event) }
            return nil
        }
        tokens.store(monitor: monitor, resignObserver: resignObserver)
    }

    func handleKeyDown(_ event: NSEvent) {
        guard recording else { return }
        switch Int(event.keyCode) {
        case kVK_Escape:
            combo = .none
            onClear?()
            stopRecording()
        case kVK_Return:
            stopRecording()
        default:
            let recorded = KeyCombo(event: event)
            guard onRecord?(recorded) ?? true else {
                NSSound.beep()
                return
            }
            combo = recorded
            stopRecording()
        }
    }

    private func stopRecording() {
        guard recording else { return }
        recording = false
        let snapshot = tokens.take()
        if let monitor = snapshot.monitor { NSEvent.removeMonitor(monitor) }
        if let resignObserver = snapshot.resignObserver { NotificationCenter.default.removeObserver(resignObserver) }
        HotKeyCenter.shared.setSuspended(false)
    }

    override func viewWillMove(toWindow newWindow: NSWindow?) {
        if newWindow == nil { stopRecording() }
        super.viewWillMove(toWindow: newWindow)
    }

    override func resignFirstResponder() -> Bool {
        stopRecording()
        return true
    }

    nonisolated deinit {
        let snapshot = tokens.take()
        if let resignObserver = snapshot.resignObserver { NotificationCenter.default.removeObserver(resignObserver) }
        if snapshot.monitor != nil || snapshot.wasActive {
            let box = UncheckedBox(snapshot.monitor)
            let wasActive = snapshot.wasActive
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    if let m = box.value { NSEvent.removeMonitor(m) }
                    if wasActive { HotKeyCenter.shared.setSuspended(false) }
                }
            }
        }
    }

    nonisolated private struct UncheckedBox: @unchecked Sendable {
        let value: Any?
        init(_ value: Any?) { self.value = value }
    }

    override func draw(_ dirtyRect: NSRect) {
        let background = recording
            ? NSColor.controlAccentColor.withAlphaComponent(0.18)
            : NSColor.unemphasizedSelectedContentBackgroundColor
        background.setFill()
        NSBezierPath(roundedRect: bounds, xRadius: 6, yRadius: 6).fill()

        (recording ? NSColor.controlAccentColor : NSColor.separatorColor).setStroke()
        let border = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 6, yRadius: 6)
        border.lineWidth = 1
        border.stroke()

        let text = recording ? "Press a shortcut…" : combo.displayString
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 12, weight: recording ? .regular : .medium),
            .foregroundColor: recording ? NSColor.secondaryLabelColor : NSColor.labelColor,
        ]
        let string = NSAttributedString(string: text, attributes: attributes)
        let size = string.size()
        string.draw(at: CGPoint(x: (bounds.width - size.width) / 2,
                                y: (bounds.height - size.height) / 2))
    }
}

struct ShortcutRecorder: NSViewRepresentable {
    let combo: KeyCombo
    let onRecord: (KeyCombo) -> Bool
    let onClear: () -> Void

    func makeNSView(context: Context) -> ShortcutRecorderView {
        ShortcutRecorderView(combo: combo)
    }

    func updateNSView(_ view: ShortcutRecorderView, context: Context) {
        view.onRecord = onRecord
        view.onClear = onClear
        if view.combo != combo { view.combo = combo }
    }
}

nonisolated private struct RecorderMonitorSnapshot: @unchecked Sendable {
    let monitor: Any?
    let resignObserver: NSObjectProtocol?
    let wasActive: Bool
}

nonisolated private final class RecorderMonitorTokens: @unchecked Sendable {
    private let lock = NSLock()
    private var monitor: Any?
    private var resignObserver: NSObjectProtocol?
    private var active = false

    func store(monitor: Any?, resignObserver: NSObjectProtocol?) {
        lock.withLock {
            self.monitor = monitor
            self.resignObserver = resignObserver
            self.active = true
        }
    }

    func take() -> RecorderMonitorSnapshot {
        lock.withLock {
            let result = RecorderMonitorSnapshot(monitor: monitor, resignObserver: resignObserver, wasActive: active)
            monitor = nil
            resignObserver = nil
            active = false
            return result
        }
    }
}
