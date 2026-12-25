import AppKit

/// The menu-bar presence. Slightshot has no Dock icon and no main window, so
/// this menu is the app's only permanent surface.
final class StatusItemController: NSObject, NSMenuDelegate {
    private let statusItem: NSStatusItem
    private let onCaptureArea: () -> Void
    private let onSaveFullScreen: () -> Void
    private let onCopyFullScreen: () -> Void
    private let onEditClipboard: () -> Void
    private let onDelayedCapture: () -> Void

    init(onCaptureArea: @escaping () -> Void,
         onSaveFullScreen: @escaping () -> Void,
         onCopyFullScreen: @escaping () -> Void,
         onDelayedCapture: @escaping () -> Void = {},
         onEditClipboard: @escaping () -> Void = {},
         showInMenuBar: Bool = true) {
        self.onCaptureArea = onCaptureArea
        self.onSaveFullScreen = onSaveFullScreen
        self.onCopyFullScreen = onCopyFullScreen
        self.onDelayedCapture = onDelayedCapture
        self.onEditClipboard = onEditClipboard
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.isVisible = showInMenuBar
        super.init()

        if let button = statusItem.button {
            if let url = Bundle.main.url(forResource: "MenuBarTemplate", withExtension: "png"),
               let image = NSImage(contentsOf: url) {
                image.size = NSSize(width: 18, height: 18)
                image.accessibilityDescription = "Slightshot"
                button.image = image
            } else {
                button.image = ProductIcon.capture.image(accessibilityDescription: "Slightshot")
            }
            button.image?.isTemplate = true
            button.toolTip = "Slightshot"
        }

        let menu = NSMenu()
        menu.delegate = self
        // Otherwise AppKit re-enables every item with a valid target/action and
        // "Check for Updates…" appears live even without an update feed.
        menu.autoenablesItems = false
        statusItem.menu = menu
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        let settings = Settings.shared
        menu.removeAllItems()

        menu.addItem(item("Capture Area", settings.captureAreaHotKey, #selector(captureArea)))
        menu.addItem(item("Capture Area in \(settings.delayedCaptureSeconds) Seconds",
                          settings.delayedCaptureHotKey, #selector(delayedCapture)))
        menu.addItem(item("Capture Full Screen", settings.saveFullScreenHotKey, #selector(saveFullScreen)))
        menu.addItem(item("Copy Full Screen", settings.copyFullScreenHotKey, #selector(copyFullScreen)))
        let editClipboardItem = item("Edit Image from Clipboard", nil, #selector(editClipboard))
        editClipboardItem.isEnabled = ClipboardImage.hasImage()
        menu.addItem(editClipboardItem)
        menu.addItem(.separator())

        menu.addItem(item("Open Screenshots Folder", nil, #selector(openFolder)))
        menu.addItem(.separator())

        let settingsItem = item("Settings…", nil, #selector(openSettings))
        settingsItem.keyEquivalent = ","
        settingsItem.keyEquivalentModifierMask = .command
        menu.addItem(settingsItem)

        let updates = item("Check for Updates…", nil, #selector(checkForUpdates))
        updates.isEnabled = UpdaterController.shared.canCheckForUpdates
        menu.addItem(updates)

        menu.addItem(item("About Slightshot", nil, #selector(about)))
        menu.addItem(.separator())

        let quit = item("Quit Slightshot", nil, #selector(quit))
        quit.keyEquivalent = "q"
        quit.keyEquivalentModifierMask = .command
        menu.addItem(quit)
    }

    private func item(_ title: String, _ combo: KeyCombo?, _ action: Selector) -> NSMenuItem {
        let menuItem = NSMenuItem(title: title, action: action, keyEquivalent: "")
        menuItem.target = self
        if let combo, !combo.isEmpty, let keyEquivalent = combo.menuKeyEquivalent {
            menuItem.keyEquivalent = keyEquivalent
            menuItem.keyEquivalentModifierMask = combo.cocoaModifiers
        }
        return menuItem
    }

    // MARK: - Actions

    @objc private func captureArea() { onCaptureArea() }
    @objc private func delayedCapture() { onDelayedCapture() }
    @objc private func saveFullScreen() { onSaveFullScreen() }
    @objc private func copyFullScreen() { onCopyFullScreen() }
    @objc private func editClipboard() { onEditClipboard() }

    @objc private func openFolder() {
        let directory = Settings.shared.saveDirectory
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        NSWorkspace.shared.open(directory)
    }

    @objc private func openSettings() { PreferencesWindowController.shared.show() }
    @objc private func checkForUpdates() { UpdaterController.shared.checkForUpdates() }
    @objc private func about() { AboutPanel.show() }
    @objc private func quit() { NSApp.terminate(nil) }
}
