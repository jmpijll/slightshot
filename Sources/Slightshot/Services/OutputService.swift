import AppKit
import UniformTypeIdentifiers

/// Everything that happens *after* a capture: clipboard, disk, printer, and pin.
enum OutputService {
    private static let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter
    }()

    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH.mm.ss"
        return formatter
    }()

    /// Retains the most recent lazy TIFF provider while it owns the pasteboard.
    private static var lastPasteboardProvider: LazyTIFFDataProvider?

    /// Returns false when the user cancels or an output operation fails.
    static func perform(_ action: CaptureAction, image: CGImage) -> Bool {
        perform(action, image: image, scale: 1)
    }

    static func perform(_ action: CaptureAction, image: CGImage, scale: CGFloat) -> Bool {
        switch action {
        case .copy:
            copyToClipboard(image, scale: scale)
            playShutter()
            return true
        case .save:
            guard save(image, scale: scale) != nil else { return false }
            playShutter()
            return true
        case .saveAs:
            return saveAs(image, scale: scale) != nil
        case .print:
            return print(image, scale: scale)
        case .pin:
            PinnedWindowManager.shared.pin(image: image, scale: scale)
            playShutter()
            return true
        }
    }

    // MARK: - Clipboard

    /// Places PNG on the pasteboard immediately and provides TIFF lazily only
    /// if a receiving application requests it.
    static func copyToClipboard(_ image: CGImage, scale: CGFloat = 1, to pasteboard: NSPasteboard = .general) {
        pasteboard.clearContents()

        let item = NSPasteboardItem()
        if let png = Renderer.encode(image, as: .png, quality: 1, scale: scale) {
            item.setData(png, forType: .png)
        }
        let provider = LazyTIFFDataProvider(image: image, scale: scale)
        item.setDataProvider(provider, forTypes: [.tiff])
        lastPasteboardProvider = provider
        pasteboard.writeObjects([item])
    }

    static func copyToClipboard(text: String, to pasteboard: NSPasteboard = .general) {
        pasteboard.clearContents()
        pasteboard.setString(text, forType: .string)
    }

    static func copyFileToClipboard(_ url: URL, to pasteboard: NSPasteboard = .general) {
        pasteboard.clearContents()
        pasteboard.writeObjects([url as NSURL])
    }

    // MARK: - Saving

    /// Writes straight to the configured folder without prompting.
    @discardableResult
    static func save(_ image: CGImage, scale: CGFloat = 1) -> URL? {
        let settings = Settings.shared
        let directory = settings.saveDirectory
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        } catch {
            presentError("Could not create \(directory.path): \(error.localizedDescription)")
            return nil
        }

        let url = uniqueURL(in: directory, base: filename(size: CGSize(width: image.width, height: image.height)),
                            ext: settings.imageFormat.fileExtension)
        return write(image, scale: scale, to: url)
    }

    /// Shows a standard save panel, starting in the configured folder.
    @discardableResult
    static func saveAs(
        _ image: CGImage,
        scale: CGFloat = 1,
        chooseURL: @MainActor (CGImage) -> URL? = runSavePanel
    ) -> URL? {
        guard let url = chooseURL(image) else { return nil }
        return write(image, scale: scale, to: url)
    }

    private static func runSavePanel(for image: CGImage) -> URL? {
        let settings = Settings.shared
        let format = settings.imageFormat

        let panel = NSSavePanel()
        panel.directoryURL = settings.saveDirectory
        panel.nameFieldStringValue = filename(size: CGSize(width: image.width, height: image.height))
            + "." + format.fileExtension
        panel.allowedContentTypes = [format.contentType]
        panel.canCreateDirectories = true
        panel.level = .popUpMenu   // above the capture overlay

        NSApp.activate(ignoringOtherApps: true)
        return panel.runModal() == .OK ? panel.url : nil
    }

    /// Save and Save As both end here, so each successful save copies and notifies once.
    static func write(_ image: CGImage, scale: CGFloat = 1, to url: URL,
                      pasteboard: NSPasteboard = .general) -> URL? {
        let settings = Settings.shared
        guard let data = Renderer.encode(image, as: settings.imageFormat,
                                         quality: settings.jpegQuality, scale: scale) else {
            presentError("Slightshot could not encode the image.")
            return nil
        }
        do {
            try data.write(to: url, options: .atomic)
        } catch {
            presentError("Could not save to \(url.path): \(error.localizedDescription)")
            return nil
        }

        if settings.copyAfterSave { copyToClipboard(image, scale: scale, to: pasteboard) }
        if settings.showNotification {
            SaveNotification.post(savedFile: url, image: image, copied: settings.copyAfterSave)
        }
        return url
    }

    // MARK: - Printing

    @discardableResult
    static func print(_ image: CGImage, scale: CGFloat = 1) -> Bool {
        let effectiveScale = scale.isFinite && scale > 0 ? scale : 1
        let pointSize = NSSize(width: CGFloat(image.width) / effectiveScale,
                               height: CGFloat(image.height) / effectiveScale)
        let nsImage = NSImage(cgImage: image, size: pointSize)
        let view = NSImageView(frame: NSRect(origin: .zero, size: pointSize))
        view.image = nsImage
        view.imageScaling = .scaleProportionallyUpOrDown

        let info = (NSPrintInfo.shared.copy() as? NSPrintInfo) ?? NSPrintInfo()
        info.horizontalPagination = .fit
        info.verticalPagination = .fit
        info.isHorizontallyCentered = true
        info.isVerticallyCentered = true

        let operation = NSPrintOperation(view: view, printInfo: info)
        operation.showsPrintPanel = true
        operation.showsProgressPanel = true
        NSApp.activate(ignoringOtherApps: true)
        return operation.run()
    }

    // MARK: - Naming

    static func filename(size: CGSize, template: String? = nil, date: Date = Date()) -> String {
        var name = template ?? Settings.shared.filenameTemplate
        if name.trimmingCharacters(in: .whitespaces).isEmpty { name = "Screenshot {date} at {time}" }
        let replacements = [
            "{date}": dateFormatter.string(from: date),
            "{time}": timeFormatter.string(from: date),
            "{timestamp}": String(Int(date.timeIntervalSince1970)),
            "{width}": String(Int(size.width)),
            "{height}": String(Int(size.height)),
        ]
        for (token, value) in replacements { name = name.replacingOccurrences(of: token, with: value) }
        return sanitizeFilename(name)
    }

    /// Removes path separators, HFS colons, parent-directory traversals, and
    /// leading dots so filenames are always safe on APFS/HFS+.
    static func sanitizeFilename(_ raw: String) -> String {
        var name = raw
            .replacingOccurrences(of: "/", with: "-")
            .replacingOccurrences(of: ":", with: "-")
            .replacingOccurrences(of: "\0", with: "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        while name.hasPrefix(".") {
            name.removeFirst()
        }
        while name.contains("..") {
            name = name.replacingOccurrences(of: "..", with: "-")
        }
        name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        while name.hasPrefix(".") {
            name.removeFirst()
        }
        return name.isEmpty ? "Screenshot" : name
    }

    private static func uniqueURL(in directory: URL, base: String, ext: String) -> URL {
        var candidate = directory.appendingPathComponent("\(base).\(ext)")
        var counter = 2
        while FileManager.default.fileExists(atPath: candidate.path) {
            candidate = directory.appendingPathComponent("\(base) (\(counter)).\(ext)")
            counter += 1
        }
        return candidate
    }

    // MARK: - Feedback

    static func playShutter() {
        guard Settings.shared.playSound else { return }
        let candidates = [
            "/System/Library/Components/CoreAudio.component/Contents/SharedSupport/SystemSounds/system/Grab.aif",
            "/System/Library/Sounds/Tink.aiff",
        ]
        for path in candidates where FileManager.default.fileExists(atPath: path) {
            NSSound(contentsOfFile: path, byReference: true)?.play()
            return
        }
    }

    static func presentError(_ message: String) {
        Log.output.error("\(message, privacy: .public)")
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Slightshot"
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
}

private final class LazyTIFFDataProvider: NSObject, NSPasteboardItemDataProvider {
    private let image: CGImage
    private let scale: CGFloat

    init(image: CGImage, scale: CGFloat) {
        self.image = image
        self.scale = scale
    }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem,
                    provideDataForType type: NSPasteboard.PasteboardType) {
        guard type == .tiff,
              let tiff = Renderer.encode(image, as: .tiff, quality: 1, scale: scale) else { return }
        item.setData(tiff, forType: .tiff)
    }
}

extension ImageFormat {
    var contentType: UTType {
        switch self {
        case .png: .png
        case .jpeg: .jpeg
        case .tiff: .tiff
        }
    }
}
