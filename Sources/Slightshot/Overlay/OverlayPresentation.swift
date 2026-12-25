import AppKit

/// Native window operations are kept at the edge of the editable capture session.
@MainActor
protocol OverlayPresentation {
    func show(_ views: [OverlayView], focused: OverlayView?)
    func focus(_ view: OverlayView)
    func hide()
    func close()
}

/// Checks whether any non-overlay Slightshot window (Settings, Video Editor,
/// Clipboard Editor, Pinned screenshots) is visible before hiding the app.
@MainActor
enum AppWindowVisibility {
    static func hasOtherVisibleWindows(excluding excluded: Set<ObjectIdentifier> = []) -> Bool {
        if PinnedWindowManager.shared.hasVisibleWindows { return true }
        return NSApp.windows.contains { window in
            guard window.isVisible, !excluded.contains(ObjectIdentifier(window)) else { return false }
            if window is OverlayWindow { return false }
            // Exclude status bar private windows (zero/system level without title or content).
            return window.level == .normal || window.level == .floating
        }
    }
}

final class OverlayWindows: OverlayPresentation {
    private var windows: [OverlayWindow] = []
    private var didEscalateActivationPolicy = false

    func show(_ views: [OverlayView], focused: OverlayView?) {
        NSApp.activate(ignoringOtherApps: true)
        if windows.isEmpty {
            for view in views {
                guard let display = view.capturedDisplay else { continue }
                let window = OverlayWindow(screen: display.screen)
                window.contentView = view
                windows.append(window)
            }
        }
        for window in windows { window.orderFrontRegardless() }
        if let focused { focus(focused) }
        NSCursor.crosshair.set()
        if !NSApp.isActive {
            didEscalateActivationPolicy = true
            NSApp.setActivationPolicy(.regular)
            NSApp.activate(ignoringOtherApps: true)
            if let focused { focus(focused) }
        }
    }

    func focus(_ view: OverlayView) {
        guard let window = view.window else { return }
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(view)
    }

    func hide() {
        for window in windows { window.orderOut(nil) }
        NSCursor.arrow.set()
    }

    func close() {
        let closing = Set(windows.map(ObjectIdentifier.init))
        for window in windows {
            window.orderOut(nil)
            window.contentView = nil
            window.close()
        }
        windows.removeAll()
        NSCursor.arrow.set()
        let otherVisible = AppWindowVisibility.hasOtherVisibleWindows(excluding: closing)
        if didEscalateActivationPolicy {
            didEscalateActivationPolicy = false
            if !otherVisible { NSApp.setActivationPolicy(.accessory) }
        }
        if !otherVisible {
            NSApp.hide(nil)
        }
    }
}
