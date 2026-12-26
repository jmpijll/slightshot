import AppKit
import AVFoundation
import Carbon.HIToolbox
import Testing
import UniformTypeIdentifiers
@testable import Slightshot

@MainActor @Suite(.serialized)
struct V180BugFixTests {
    private struct StreamFailure: Error {}

    @Test func videoEditorRedoShortcutWholeVideoButtonAndSpacebarWork() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }
        let source = dir.appendingPathComponent("source.mp4")
        try await createSmallVideo(at: source, frameCount: 30)

        let window = VideoEditorWindow(source: source, duration: 1.0, sourceSize: CGSize(width: 160, height: 90))
        defer { window.close() }
        await window.seek(to: 0)

        let buttons = descendants(window.contentView!).compactMap { $0 as? NSButton }
        let wholeButton = try #require(buttons.first { $0.title == "Whole video" })
        #expect(!wholeButton.isEnabled, "Whole video button must be disabled when no annotation is selected.")

        window.add(Annotation(shape: .rectangle(CGRect(x: 10, y: 10, width: 40, height: 30)),
                              color: .red, lineWidth: 3))
        #expect(wholeButton.isEnabled)
        #expect(window.edit.annotations.count == 1)

        // ⌘Z undoes; ⇧⌘Z with uppercase "Z" redoes!
        let undoEvent = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command,
            timestamp: 0, windowNumber: window.windowNumber, context: nil,
            characters: "z", charactersIgnoringModifiers: "z", isARepeat: false, keyCode: 6))
        let redoEvent = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero,
            modifierFlags: [.command, .shift], timestamp: 0, windowNumber: window.windowNumber,
            context: nil, characters: "Z", charactersIgnoringModifiers: "Z", isARepeat: false, keyCode: 6))
        #expect(window.performKeyEquivalent(with: undoEvent))
        #expect(window.edit.annotations.isEmpty)
        #expect(window.performKeyEquivalent(with: redoEvent))
        #expect(window.edit.annotations.count == 1)
    }

    @Test func streamDidStopBoundsRetriesAndFailsInsteadOfHanging() async throws {
        let screen = try #require(NSScreen.main)
        let image = try solidImage(width: 64, height: 64)
        let display = CapturedDisplay(screen: screen, displayID: 0, image: image, scale: 1)
        let session = try ScreenRecordingSession(display: display, selection: CGRect(x: 0, y: 0, width: 64, height: 64))
        defer { session.cleanUp() }

        var results: [Result<URL, Error>] = []
        session.onFinished = { results.append($0) }
        session.recordingDidStart()
        session.streamDidStop(with: StreamFailure(), recheckEvery: .milliseconds(25), timeout: .milliseconds(90))
        for _ in 0..<40 where results.isEmpty { try await Task.sleep(for: .milliseconds(20)) }
        #expect(results.count == 1)
        #expect(throws: StreamFailure.self) { try results.first?.get() }
    }

    @Test func folderLockReleaseIsThreadSafe() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }

        let lock = try FolderLock(directory: dir)
        await withTaskGroup(of: Void.self) { group in
            for _ in 0..<32 {
                group.addTask { lock.release() }
            }
        }
        // Re-acquiring proves the descriptor was released cleanly once.
        let reacquired = try FolderLock(directory: dir)
        reacquired.release()
    }

    @Test func keyComboNameResolutionIsSafeOffMainThread() async {
        let name = await Task.detached {
            KeyCombo.keyName(for: UInt32(kVK_ANSI_A))
        }.value
        #expect(!name.isEmpty && name != "?")
    }

    @Test func relinquishClearsSelectionAnnotationsAndHistoryOnPreviousMonitor() throws {
        let image = try solidImage(width: 120, height: 100)
        let view = OverlayView(source: EditorImageSource(image: image, scale: 1))
        view.selectAll()
        view.commitAnnotation(Annotation(shape: .line(from: .zero, to: CGPoint(x: 20, y: 20)),
                                         color: .red, lineWidth: 3))
        view.undo()
        #expect(view.selection != nil)
        #expect(!view.redoStack.isEmpty)

        view.relinquish()
        #expect(view.selection == nil)
        #expect(view.annotations.isEmpty)
        #expect(view.undoStack.isEmpty)
        #expect(view.redoStack.isEmpty)
        #expect(view.selectedAnnotationID == nil)
    }

    @Test func doubleClickIgnoredWhileDrawingToolIsActive() throws {
        let image = try solidImage(width: 120, height: 100)
        let view = OverlayView(source: EditorImageSource(image: image, scale: 1))
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 120, height: 100),
                              styleMask: .borderless, backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = view
        view.frame = CGRect(x: 0, y: 0, width: 120, height: 100)
        defer { view.toolbars.select(nil); window.close() }

        let spy = ActionSpy()
        view.delegate = spy
        view.selectAll()
        view.toolbars.select(.pen)
        let doubleClick = try #require(NSEvent.mouseEvent(with: .leftMouseDown,
            location: view.convert(CGPoint(x: 50, y: 50), to: nil), modifierFlags: [],
            timestamp: 0, windowNumber: window.windowNumber, context: nil,
            eventNumber: 0, clickCount: 2, pressure: 1))
        view.mouseDown(with: doubleClick)
        #expect(spy.actions.isEmpty, "Double-click while Pen is active must never finish/close the capture.")

        view.toolbars.select(nil)
        view.mouseDown(with: doubleClick)
        #expect(spy.actions.count == 1)
    }

    @Test func liveTextColorSyncAndVideoCanvasNaNGuardsAndHexClamping() throws {
        // Out-of-gamut colors must clamp to 0...1 in hexString.
        let wide = NSColor(srgbRed: 1.4, green: -0.3, blue: 0.5, alpha: 1)
        #expect(wide.hexString == "#FF0080")

        // VideoCanvasView zero bounds and zero sourceSize must never produce NaN.
        let zeroCanvas = VideoCanvasView(sourceSize: .zero)
        #expect(zeroCanvas.imageRect == .zero)
        #expect(!zeroCanvas.imageRect.origin.x.isNaN && !zeroCanvas.imageRect.size.width.isNaN)

        // VideoRangeControl with zero width handles mouse events safely.
        let range = VideoRangeControl(frame: .zero)
        range.duration = 0
        range.isEnabled = true
        let drag = try #require(NSEvent.mouseEvent(with: .leftMouseDragged, location: .zero,
            modifierFlags: [], timestamp: 0, windowNumber: 0, context: nil,
            eventNumber: 0, clickCount: 1, pressure: 1))
        range.mouseDragged(with: drag)
        #expect(!range.start.isNaN && !range.end.isNaN)

        // Live text color sync in OverlayView.
        let image = try solidImage(width: 200, height: 150)
        let overlay = OverlayView(source: EditorImageSource(image: image, scale: 1))
        overlay.selectAll()
        overlay.beginTextEntry(at: CGPoint(x: 20, y: 20))
        overlay.toolbarDidChangeColor(.systemGreen)
        #expect(overlay.textEntry?.textColor == .systemGreen)
        #expect(overlay.textEntry?.insertionPointColor == .systemGreen)
    }

    @Test func retinaDPIAndDisplayP3ArePreserved() throws {
        let p3 = try #require(CGColorSpace(name: CGColorSpace.displayP3))
        let ctx = try #require(CGContext(data: nil, width: 200, height: 100, bitsPerComponent: 8,
            bytesPerRow: 0, space: p3,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue))
        ctx.setFillColor(CGColor(colorSpace: p3, components: [0.9, 0.2, 0.1, 1])!)
        ctx.fill(CGRect(x: 0, y: 0, width: 200, height: 100))
        let source = try #require(ctx.makeImage())

        let flat = try #require(Renderer.flatten(image: source, scale: 2,
                                                 selection: CGRect(x: 0, y: 0, width: 100, height: 50),
                                                 annotations: []))
        #expect(flat.colorSpace?.name == CGColorSpace.displayP3)

        let pngData = try #require(Renderer.encode(flat, as: .png, quality: 1, scale: 2))
        let rep = try #require(NSBitmapImageRep(data: pngData))
        #expect(rep.pixelsWide == 200 && rep.pixelsHigh == 100)
        // 144 DPI encodes logical point size = 100 x 50 (within rounding of pHYs px/meter).
        #expect(abs(rep.size.width - 100) < 1 && abs(rep.size.height - 50) < 1)
    }

    @Test func outputServiceFilenameSanitizationClipboardFormatsLazyTIFFAndMenuItems() throws {
        #expect(OutputService.sanitizeFilename("..hidden/a:b..c") == "hidden-a-b-c")
        #expect(OutputService.sanitizeFilename("...") == "Screenshot")
        #expect(OutputService.sanitizeFilename("  .  ") == "Screenshot")

        // JPEG clipboard reading & hasImage check.
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        #expect(!ClipboardImage.hasImage(in: board))
        let img = try solidImage(width: 40, height: 30)
        let jpeg = try #require(Renderer.encode(img, as: .jpeg, quality: 0.9))
        board.setData(jpeg, forType: NSPasteboard.PasteboardType(UTType.jpeg.identifier))
        #expect(ClipboardImage.hasImage(in: board))
        let decoded = try #require(ClipboardImage.read(from: board))
        #expect(decoded.width == 40 && decoded.height == 30)

        // Lazy TIFF provider serves both PNG and TIFF on demand.
        OutputService.copyToClipboard(img, scale: 2, to: board)
        #expect(board.data(forType: .png) != nil)
        #expect(board.data(forType: .tiff) != nil)

        // Main menu includes ⌘,, ⌘Q, ⌘W and keeps Edit menu last.
        let menu = EditMenu.makeMainMenu()
        let allItems = menu.items.compactMap(\.submenu).flatMap(\.items)
        #expect(allItems.contains { $0.keyEquivalent == "," })
        #expect(allItems.contains { $0.keyEquivalent == "q" })
        #expect(allItems.contains { $0.keyEquivalent == "w" })
        #expect(menu.items.last?.submenu?.title == "Edit")

        // Delayed capture supports configurable delay (3s / 10s).
        var shownSeconds: [Int] = []
        let controller = DelayedCaptureController(
            now: { 0 },
            schedule: { _, _ in {} },
            isBusy: { false },
            show: { shownSeconds.append($0) },
            hide: {},
            capture: {}
        )
        #expect(controller.start(seconds: 3))
        #expect(shownSeconds == [3])
        controller.cancel()
        #expect(controller.start(seconds: 10))
        #expect(shownSeconds == [3, 10])
        controller.cancel()
    }

    @Test func bundleSnapshotDetectsExternallyReplacedAppOnDisk() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let contents = dir.appendingPathComponent("Slightshot.app/Contents")
        let macos = contents.appendingPathComponent("MacOS")
        try FileManager.default.createDirectory(at: macos, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let bundleURL = dir.appendingPathComponent("Slightshot.app")
        let execURL = macos.appendingPathComponent("Slightshot")
        let plistURL = contents.appendingPathComponent("Info.plist")
        try Data("v1".utf8).write(to: execURL)
        let plist1 = try PropertyListSerialization.data(
            fromPropertyList: ["CFBundleVersion": "361"], format: .xml, options: 0
        )
        try plist1.write(to: plistURL)

        let snapshot = BundleSnapshot.capture(bundleURL: bundleURL, executableURL: execURL)
        #expect(!snapshot.wasReplacedOnDisk(bundleURL: bundleURL, executableURL: execURL))

        // Changing Info.plist CFBundleVersion flags replacement.
        let plist2 = try PropertyListSerialization.data(
            fromPropertyList: ["CFBundleVersion": "372"], format: .xml, options: 0
        )
        try plist2.write(to: plistURL)
        #expect(snapshot.wasReplacedOnDisk(bundleURL: bundleURL, executableURL: execURL))

        // Restoring plist matches again; replacing executable with a new inode flags replacement.
        try plist1.write(to: plistURL)
        #expect(!snapshot.wasReplacedOnDisk(bundleURL: bundleURL, executableURL: execURL))
        try FileManager.default.removeItem(at: execURL)
        try Data("v2".utf8).write(to: execURL)
        #expect(snapshot.wasReplacedOnDisk(bundleURL: bundleURL, executableURL: execURL))
    }

    // MARK: - Helpers

    private final class ActionSpy: OverlayViewDelegate {
        var actions: [CaptureAction] = []
        func overlayDidCancel(_ view: OverlayView) {}
        func overlayDidTakeOver(_ view: OverlayView) {}
        func overlay(_ view: OverlayView, didComplete action: CaptureAction, image: CGImage) { actions.append(action) }
        func overlay(_ view: OverlayView, didRequestRecording selection: CGRect) {}
    }

    private func descendants(_ view: NSView) -> [NSView] { view.subviews.flatMap { [$0] + descendants($0) } }

    private func solidImage(width: Int, height: Int) throws -> CGImage {
        let space = try #require(CGColorSpace(name: CGColorSpace.sRGB))
        let ctx = try #require(CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
            bytesPerRow: 0, space: space,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        ctx.setFillColor(CGColor(srgbRed: 0.3, green: 0.4, blue: 0.5, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: width, height: height))
        return try #require(ctx.makeImage())
    }

    private func createSmallVideo(at url: URL, frameCount: Int) async throws {
        let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: 160, AVVideoHeightKey: 90,
        ])
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(
            assetWriterInput: input,
            sourcePixelBufferAttributes: [
                kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
                kCVPixelBufferWidthKey as String: 160,
                kCVPixelBufferHeightKey as String: 90,
            ]
        )
        writer.add(input)
        #expect(writer.startWriting())
        writer.startSession(atSourceTime: .zero)
        for frame in 0..<frameCount {
            var rawBuffer: CVPixelBuffer?
            #expect(CVPixelBufferCreate(kCFAllocatorDefault, 160, 90, kCVPixelFormatType_32BGRA, nil, &rawBuffer)
                    == kCVReturnSuccess)
            let buffer = try #require(rawBuffer)
            try await RecordingExport.appendWhenReady {
                guard input.isReadyForMoreMediaData else { return false }
                return adaptor.append(buffer, withPresentationTime: CMTime(value: Int64(frame), timescale: 30))
            }
        }
        input.markAsFinished()
        writer.endSession(atSourceTime: CMTime(value: Int64(frameCount), timescale: 30))
        await writer.finishWriting()
        #expect(writer.status == .completed)
    }
}
