import AppKit
import SwiftUI

final class PreferencesWindowController: NSWindowController, NSWindowDelegate {
    static let shared = PreferencesWindowController()

    private init() {
        let hosting = NSHostingController(rootView: PreferencesView())
        let window = NSWindow(contentViewController: hosting)
        window.title = "Slightshot Settings"
        window.styleMask = [.titled, .closable, .miniaturizable]
        window.isReleasedWhenClosed = false
        window.center()
        super.init(window: window)
        window.delegate = self
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    func show() {
        // Briefly become a regular app so the Settings window can take focus and
        // show up in the window list; it drops back to accessory on close.
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) {
        let excluded: Set<ObjectIdentifier> = window.map { [ObjectIdentifier($0)] } ?? []
        if !AppWindowVisibility.hasOtherVisibleWindows(excluding: excluded) {
            NSApp.setActivationPolicy(.accessory)
        }
    }
}
