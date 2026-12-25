import AppKit
import UserNotifications

/// The "Show a notification after saving" setting and Reveal-in-Finder handling.
enum SaveNotification {
    /// macOS moves an attachment file into its own store when the notification is added,
    /// so the notification carries a thumbnail copy and never the saved file itself.
    nonisolated static let attachmentDirectory = FileManager.default.temporaryDirectory
        .appendingPathComponent("SaveNotificationAttachments", isDirectory: true)
    static let thumbnailMaxPixels = 640

    nonisolated private static let categoryID = "SLIGHTSHOT_SAVED_FILE"
    nonisolated private static let revealActionID = "SLIGHTSHOT_REVEAL_IN_FINDER"
    nonisolated private static let filePathKey = "savedFilePath"
    private static let delegate = NotificationDelegate()

    /// Notification Center needs an app bundle; an unbundled `swift run` binary has none.
    private static var center: UNUserNotificationCenter? {
        Bundle.main.bundleIdentifier == nil ? nil : .current()
    }

    static var settingsURL: URL {
        let id = Bundle.main.bundleIdentifier.map { "?id=\($0)" } ?? ""
        return URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension\(id)")!
    }

    /// Installs the notification delegate and Reveal-in-Finder category once at launch.
    static func configure() {
        guard let center else { return }
        center.delegate = delegate
        let reveal = UNNotificationAction(identifier: revealActionID, title: "Reveal in Finder", options: [])
        let category = UNNotificationCategory(identifier: categoryID, actions: [reveal],
                                              intentIdentifiers: [], options: [])
        center.setNotificationCategories([category])
    }

    /// Removes stale temporary thumbnail files left behind if the app crashed or
    /// macOS rejected a notification.
    nonisolated static func sweepStaleAttachments(olderThan cutoff: Date = Date().addingTimeInterval(-300)) {
        let manager = FileManager.default
        guard let items = try? manager.contentsOfDirectory(
            at: attachmentDirectory, includingPropertiesForKeys: [.creationDateKey]
        ) else { return }
        for item in items {
            let created = (try? item.resourceValues(forKeys: [.creationDateKey]))?.creationDate ?? .distantPast
            if created < cutoff {
                try? manager.removeItem(at: item)
            }
        }
    }

    /// Tests replace this to count requests instead of showing them.
    static var deliver: @MainActor (UNNotificationRequest) -> Void = add

    static func post(savedFile: URL, image: CGImage, copied: Bool) {
        let content = content(savedFile: savedFile, image: image, copied: copied)
        deliver(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }

    static func post(savedRecording: URL, thumbnail: CGImage? = nil) {
        let content = UNMutableNotificationContent()
        content.title = "Recording saved"
        content.body = savedRecording.lastPathComponent
        content.sound = nil
        content.categoryIdentifier = categoryID
        content.userInfo = [filePathKey: savedRecording.path]
        if let thumbnail, let attachment = thumbnailAttachment(of: thumbnail) {
            content.attachments = [attachment]
        }
        deliver(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }

    private static func add(_ request: UNNotificationRequest) {
        Task {
            do {
                try await center?.add(request)
            } catch {
                Log.output.error("Save notification failed: \(error.localizedDescription, privacy: .public)")
            }
            // Normally already moved into the notification store; this removes a copy it rejected.
            for attachment in request.content.attachments { try? FileManager.default.removeItem(at: attachment.url) }
        }
    }

    static func content(savedFile: URL, image: CGImage, copied: Bool) -> UNMutableNotificationContent {
        let content = UNMutableNotificationContent()
        content.title = copied ? "Saved and copied to clipboard" : "Saved"
        content.body = savedFile.lastPathComponent
        content.sound = nil
        content.categoryIdentifier = categoryID
        content.userInfo = [filePathKey: savedFile.path]
        if let attachment = thumbnailAttachment(of: image) { content.attachments = [attachment] }
        return content
    }

    /// Asks only while undecided; afterwards macOS answers with the stored choice.
    static func requestAuthorization() async -> Bool {
        guard let center else { return false }
        do {
            return try await center.requestAuthorization(options: [.alert])
        } catch {
            Log.app.error("Notification authorisation failed: \(error.localizedDescription, privacy: .public)")
            return false
        }
    }

    static func isDenied() async -> Bool {
        guard let center else { return false }
        return await center.notificationSettings().authorizationStatus == .denied
    }

    private static func thumbnailAttachment(of image: CGImage) -> UNNotificationAttachment? {
        let scale = min(1, CGFloat(thumbnailMaxPixels) / CGFloat(max(image.width, image.height)))
        let width = max(1, Int((CGFloat(image.width) * scale).rounded()))
        let height = max(1, Int((CGFloat(image.height) * scale).rounded()))
        guard let space = CGColorSpace(name: CGColorSpace.sRGB),
              let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: 0, space: space,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)
        else { return nil }
        context.interpolationQuality = .high
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        guard let thumbnail = context.makeImage(),
              let png = Renderer.encode(thumbnail, as: .png, quality: 1) else { return nil }

        let url = attachmentDirectory.appendingPathComponent(UUID().uuidString + ".png")
        do {
            try FileManager.default.createDirectory(at: attachmentDirectory, withIntermediateDirectories: true)
            try png.write(to: url, options: .atomic)
            return try UNNotificationAttachment(identifier: url.lastPathComponent, url: url)
        } catch {
            try? FileManager.default.removeItem(at: url)
            Log.output.error("Save notification thumbnail failed: \(error.localizedDescription, privacy: .public)")
            return nil
        }
    }

    private final class NotificationDelegate: NSObject, UNUserNotificationCenterDelegate {
        nonisolated func userNotificationCenter(
            _ center: UNUserNotificationCenter,
            didReceive response: UNNotificationResponse,
            withCompletionHandler completionHandler: @escaping () -> Void
        ) {
            let path = response.notification.request.content.userInfo[SaveNotification.filePathKey] as? String
            let action = response.actionIdentifier
            if let path, action == SaveNotification.revealActionID || action == UNNotificationDefaultActionIdentifier {
                let url = URL(fileURLWithPath: path)
                DispatchQueue.main.async {
                    NSWorkspace.shared.activateFileViewerSelecting([url])
                }
            }
            completionHandler()
        }
    }
}
