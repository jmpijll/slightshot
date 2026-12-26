import AppKit
import Sparkle

/// Tracks the running bundle's executable identity and Info.plist build at launch
/// so we can detect if the `.app` on disk was overwritten while running.
nonisolated struct BundleSnapshot: Equatable, Sendable {
    let executableInode: UInt64?
    let buildVersion: String?

    static func capture(bundleURL: URL, executableURL: URL?) -> BundleSnapshot {
        let inode = executableURL.flatMap { Self.fileInode(at: $0) }
        let plistURL = bundleURL.appendingPathComponent("Contents/Info.plist")
        let build = Self.readBuildVersion(at: plistURL)
        return BundleSnapshot(executableInode: inode, buildVersion: build)
    }

    func wasReplacedOnDisk(bundleURL: URL, executableURL: URL?) -> Bool {
        guard executableInode != nil || buildVersion != nil else { return false }
        let current = Self.capture(bundleURL: bundleURL, executableURL: executableURL)
        if let originalInode = executableInode, current.executableInode != originalInode {
            return true
        }
        if let originalBuild = buildVersion, current.buildVersion != originalBuild {
            return true
        }
        return false
    }

    private static func fileInode(at url: URL) -> UInt64? {
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: url.path),
              let number = attrs[.systemFileNumber] as? NSNumber else { return nil }
        return number.uint64Value
    }

    private static func readBuildVersion(at plistURL: URL) -> String? {
        guard let data = try? Data(contentsOf: plistURL),
              let dict = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any]
        else { return nil }
        return dict["CFBundleVersion"] as? String
    }
}

/// Thin wrapper around Sparkle so the rest of the app never imports it.
final class UpdaterController: NSObject, SPUUpdaterDelegate {
    static let shared = UpdaterController()

    private var controller: SPUStandardUpdaterController?
    private var launchSnapshot: BundleSnapshot?

    /// Sparkle needs a real bundle with `SUFeedURL`; in a bare `swift run` build
    /// there is none, so updating is simply disabled rather than crashing.
    func start() {
        launchSnapshot = BundleSnapshot.capture(
            bundleURL: Bundle.main.bundleURL, executableURL: Bundle.main.executableURL
        )
        guard Bundle.main.object(forInfoDictionaryKey: "SUFeedURL") != nil else {
            Log.updater.notice("No SUFeedURL in Info.plist. Automatic updates disabled.")
            return
        }
        controller = SPUStandardUpdaterController(startingUpdater: true,
                                                  updaterDelegate: self,
                                                  userDriverDelegate: nil)
    }

    var canCheckForUpdates: Bool { controller?.updater.canCheckForUpdates ?? false }

    func checkForUpdates() {
        guard let controller else {
            OutputService.presentError("This build of Slightshot has no update feed configured.")
            return
        }
        if let launchSnapshot,
           launchSnapshot.wasReplacedOnDisk(bundleURL: Bundle.main.bundleURL,
                                            executableURL: Bundle.main.executableURL) {
            OutputService.presentError(
                "Slightshot on disk was replaced while this copy was running. "
                + "Quit and relaunch Slightshot before checking for updates."
            )
            return
        }
        NSApp.activate(ignoringOtherApps: true)
        controller.checkForUpdates(nil)
    }

    func updaterMayCheck(forUpdates updater: SPUUpdater) -> Bool {
        guard let launchSnapshot else { return true }
        return !launchSnapshot.wasReplacedOnDisk(
            bundleURL: Bundle.main.bundleURL, executableURL: Bundle.main.executableURL
        )
    }

    var automaticallyChecksForUpdates: Bool {
        get { controller?.updater.automaticallyChecksForUpdates ?? false }
        set { controller?.updater.automaticallyChecksForUpdates = newValue }
    }
}
