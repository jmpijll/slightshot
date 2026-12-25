import AppKit
import AVFoundation
import ImageIO
import Synchronization
import Testing
import UniformTypeIdentifiers
@testable import Slightshot

@MainActor @Suite(.serialized)
struct V180FeatureTests {
    @Test func ellipseSpotlightAndThinRectanglesRenderCleanly() throws {
        let source = try solidImage(width: 120, height: 100, red: 0.2, green: 0.5, blue: 0.8)
        let selection = CGRect(x: 0, y: 0, width: 120, height: 100)

        let ellipse = Annotation(shape: .ellipse(CGRect(x: 20, y: 20, width: 60, height: 40)),
                                 color: NSColor(srgbRed: 1, green: 0, blue: 0, alpha: 1), lineWidth: 4)
        let renderedEllipse = try #require(Renderer.flatten(image: source, scale: 1,
                                                            selection: selection, annotations: [ellipse]))
        // Top of ellipse stroke should be red; center should remain original blue-ish background.
        #expect(pixel(renderedEllipse, x: 50, y: 22)[0] > 200)
        #expect(pixel(renderedEllipse, x: 50, y: 40)[2] > 170)

        // Thin rectangle & thin ellipse narrower than lineWidth must not produce CGRect.null.
        let thinRect = Annotation(shape: .rectangle(CGRect(x: 10, y: 10, width: 2, height: 40)),
                                  color: .red, lineWidth: 8)
        let thinOval = Annotation(shape: .ellipse(CGRect(x: 30, y: 10, width: 40, height: 2)),
                                  color: .red, lineWidth: 8)
        #expect(Renderer.flatten(image: source, scale: 1, selection: selection,
                                 annotations: [thinRect, thinOval]) != nil)

        // Spotlight dims exterior while keeping interior bright.
        let spotlight = Annotation(shape: .spotlight(CGRect(x: 30, y: 25, width: 50, height: 40)),
                                   color: .white, lineWidth: 2)
        let lit = try #require(Renderer.flatten(image: source, scale: 1,
                                                selection: selection, annotations: [spotlight]))
        let insideBlue = pixel(lit, x: 55, y: 45)[2]
        let outsideBlue = pixel(lit, x: 5, y: 5)[2]
        #expect(insideBlue > outsideBlue + 60)
    }

    @Test func selectMoveResizeDeleteAndReeditAnnotationsWithUndoRedo() throws {
        let source = try solidImage(width: 240, height: 180, red: 0.1, green: 0.1, blue: 0.1)
        let view = OverlayView(source: EditorImageSource(image: source, scale: 1))
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 240, height: 180),
                              styleMask: .borderless, backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = view
        view.frame = CGRect(x: 0, y: 0, width: 240, height: 180)
        defer { view.toolbars.select(nil); window.close() }

        view.selectAll()
        let rect = Annotation(shape: .rectangle(CGRect(x: 30, y: 30, width: 60, height: 40)),
                              color: .red, lineWidth: 4)
        let text = Annotation(shape: .text("Hello", origin: CGPoint(x: 120, y: 40)),
                              color: .white, lineWidth: 3, fontSize: 18)
        view.commitAnnotation(rect)
        view.commitAnnotation(text)

        // Switch to Select tool via single-key shortcut 'v'.
        view.keyDown(with: try keyEvent("v", keyCode: 9, window: window))
        #expect(view.activeTool == .select)

        // Drag rectangle border by (+20, +15).
        view.mouseDown(with: try mouseEvent(.leftMouseDown, at: CGPoint(x: 30, y: 50), in: view))
        #expect(view.selectedAnnotationID == rect.id)
        view.mouseDragged(with: try mouseEvent(.leftMouseDragged, at: CGPoint(x: 50, y: 65), in: view))
        view.mouseUp(with: try mouseEvent(.leftMouseUp, at: CGPoint(x: 50, y: 65), in: view))
        if case .rectangle(let moved) = view.annotations[0].shape {
            #expect(moved == CGRect(x: 50, y: 45, width: 60, height: 40))
        } else {
            Issue.record("Expected moved rectangle")
        }

        // Undo moves it back, Redo restores the move.
        view.undo()
        if case .rectangle(let original) = view.annotations[0].shape {
            #expect(original == CGRect(x: 30, y: 30, width: 60, height: 40))
        }
        view.redo()
        if case .rectangle(let movedAgain) = view.annotations[0].shape {
            #expect(movedAgain == CGRect(x: 50, y: 45, width: 60, height: 40))
        }

        // Delete removes selected annotation, Undo restores it.
        view.selectedAnnotationID = rect.id
        view.keyDown(with: try keyEvent("\u{7F}", keyCode: 51, window: window))
        #expect(view.annotations.count == 1)
        view.undo()
        #expect(view.annotations.count == 2)

        // Double-click text annotation re-edits it in place.
        view.mouseDown(with: try mouseEvent(.leftMouseDown, at: CGPoint(x: 132, y: 50), in: view, clicks: 2))
        let entry = try #require(view.textEntry)
        #expect(entry.string == "Hello")
        entry.string = "Updated"
        view.commitTextEntry()
        if case .text(let updated, _, _) = view.annotations.last?.shape {
            #expect(updated == "Updated")
        } else {
            Issue.record("Expected updated text annotation")
        }
        view.undo()
        if case .text(let restored, _, _) = view.annotations.last?.shape {
            #expect(restored == "Hello")
        } else {
            Issue.record("Expected restored text annotation")
        }
    }

    @Test func singleKeyShortcutsAndColorPickerCopyHex() throws {
        #expect(Tool.from(shortcutKey: "v") == .select)
        #expect(Tool.from(shortcutKey: "0") == .select)
        #expect(Tool.from(shortcutKey: "o") == .ellipse)
        #expect(Tool.from(shortcutKey: "h") == .spotlight)
        #expect(Tool.from(shortcutKey: "n") == .step)
        #expect(Tool.ellipse.tooltip == "Ellipse  O")
        #expect(Tool.spotlight.tooltip == "Spotlight  H")

        let source = try solidImage(width: 80, height: 60, red: 0.2, green: 0.6, blue: 0.4)
        let view = OverlayView(source: EditorImageSource(image: source, scale: 1))
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 80, height: 60),
                              styleMask: .borderless, backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = view
        view.frame = CGRect(x: 0, y: 0, width: 80, height: 60)
        defer { view.toolbars.select(nil); window.close() }

        let savedClipboard = NSPasteboard.general.string(forType: .string)
        defer {
            if let savedClipboard {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(savedClipboard, forType: .string)
            }
        }
        view.lastPointerLocation = CGPoint(x: 20, y: 20)
        view.keyDown(with: try keyEvent("c", keyCode: 8, window: window))
        let copied = try #require(NSPasteboard.general.string(forType: .string))
        #expect(copied.hasPrefix("#") && copied.count == 7)
    }

    @Test func windowSnapGeometryAndSpacebarSnap() throws {
        // Primary screen 1440x900; secondary screen 1920x1080 positioned to the right at y=0.
        let secondaryFrame = CGRect(x: 1440, y: 0, width: 1920, height: 1080)
        // A CG window at x=1500, y=100 (where primaryHeight=900, secondary top in CG is 900 - 1080 = -180).
        let local = try #require(WindowSnapper.convertWindowBounds(
            CGRect(x: 1500, y: 100, width: 600, height: 400),
            displayFrame: secondaryFrame,
            primaryScreenHeight: 900
        ))
        #expect(local == CGRect(x: 60, y: 280, width: 600, height: 400))

        // Tiny sliver is rejected.
        #expect(WindowSnapper.convertWindowBounds(
            CGRect(x: 10, y: 10, width: 10, height: 10),
            displayFrame: CGRect(x: 0, y: 0, width: 1440, height: 900),
            primaryScreenHeight: 900
        ) == nil)

        // Frontmost window wins in Z-order.
        let front = SnapWindow(bounds: CGRect(x: 40, y: 40, width: 100, height: 80), ownerPID: 10)
        let back = SnapWindow(bounds: CGRect(x: 0, y: 0, width: 300, height: 200), ownerPID: 11)
        #expect(WindowSnapper.hitTest(CGPoint(x: 60, y: 60), in: [front, back]) == front.bounds)
        #expect(WindowSnapper.hitTest(CGPoint(x: 200, y: 150), in: [front, back]) == back.bounds)

        // Spacebar snaps selection in OverlayView.
        let source = try solidImage(width: 300, height: 200, red: 0.2, green: 0.2, blue: 0.2)
        let view = OverlayView(source: EditorImageSource(image: source, scale: 1))
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 300, height: 200),
                              styleMask: .borderless, backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = view
        view.frame = CGRect(x: 0, y: 0, width: 300, height: 200)
        defer { view.toolbars.select(nil); window.close() }
        view.snapWindows = [front]
        view.canvas.snapRect = front.bounds
        view.keyDown(with: try keyEvent(" ", keyCode: 49, window: window))
        #expect(view.selection == front.bounds)
    }

    @Test func backdropAddsPaddingAndPreservesDisplayP3() throws {
        let p3 = try #require(CGColorSpace(name: CGColorSpace.displayP3))
        let ctx = try #require(CGContext(data: nil, width: 200, height: 120, bitsPerComponent: 8,
            bytesPerRow: 0, space: p3,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue))
        ctx.setFillColor(CGColor(colorSpace: p3, components: [0.95, 0.1, 0.1, 1])!)
        ctx.fill(CGRect(x: 0, y: 0, width: 200, height: 120))
        let image = try #require(ctx.makeImage())

        let styled = try #require(BackdropRenderer.apply(to: image, scale: 2))
        #expect(styled.width > image.width)
        #expect(styled.height > image.height)
        #expect(styled.colorSpace?.name == CGColorSpace.displayP3)
    }

    @Test func onDeviceOCRRecognizesRenderedText() async throws {
        let width = 420, height = 120
        let space = try #require(CGColorSpace(name: CGColorSpace.sRGB))
        let ctx = try #require(CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
            bytesPerRow: 0, space: space,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue))
        ctx.setFillColor(CGColor(gray: 1, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: width, height: height))

        ctx.saveGState()
        ctx.translateBy(x: 0, y: CGFloat(height))
        ctx.scaleBy(x: 1, y: -1)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: true)
        let text = NSAttributedString(string: "SLIGHTSHOT 180", attributes: [
            .font: NSFont.systemFont(ofSize: 38, weight: .bold),
            .foregroundColor: NSColor.black,
        ])
        text.draw(at: CGPoint(x: 30, y: 36))
        NSGraphicsContext.restoreGraphicsState()
        ctx.restoreGState()

        let image = try #require(ctx.makeImage())
        let recognized = try await OCRService.recognizeText(in: image)
        #expect(recognized.uppercased().contains("SLIGHTSHOT"))
    }

    @Test func pinnedScreenshotWindowClampsZoomAndClosesCleanly() throws {
        let image = try solidImage(width: 200, height: 100, red: 0.3, green: 0.4, blue: 0.5)
        var closed = false
        let pinned = PinnedScreenshotWindow(image: image, scale: 1) { _ in closed = true }
        #expect(pinned.level == .floating)
        pinned.setZoom(10)
        #expect(pinned.currentZoom == PinnedScreenshotWindow.maxZoom)
        pinned.setZoom(0.05)
        #expect(pinned.currentZoom == PinnedScreenshotWindow.minZoom)
        pinned.setZoom(1)
        #expect(pinned.currentZoom == 1)
        pinned.close()
        #expect(closed)
    }

    @Test func gifExportProducesAnimatedGIFWithTrimAndAnnotations() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: dir) }

        let source = dir.appendingPathComponent("source.mp4")
        try await createSmallVideo(at: source, frameCount: 30)

        let destination = dir.appendingPathComponent("clip.gif")
        let mark = VideoAnnotation(
            annotation: Annotation(shape: .ellipse(CGRect(x: 20, y: 20, width: 80, height: 50)),
                                   color: .red, lineWidth: 6),
            start: 0, end: 1
        )
        let trim = VideoTrim(start: 0.2, end: 0.8, recording: 1)
        let progressValues = Mutex<[Double]>([])
        try await GifExport.save(
            source: source, to: destination, quality: .compact,
            annotations: [mark], trim: trim, fps: 10,
            onProgress: { value in progressValues.withLock { $0.append(value) } }
        )
        #expect(progressValues.withLock { $0.last } == 1.0)

        let imgSource = try #require(CGImageSourceCreateWithURL(destination as CFURL, nil))
        #expect(CGImageSourceGetType(imgSource) as String? == UTType.gif.identifier)
        #expect(CGImageSourceGetCount(imgSource) >= 4)
    }

    // MARK: - Helpers

    private func solidImage(width: Int, height: Int, red: CGFloat, green: CGFloat, blue: CGFloat) throws -> CGImage {
        let space = try #require(CGColorSpace(name: CGColorSpace.sRGB))
        let ctx = try #require(CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
            bytesPerRow: 0, space: space,
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        ctx.setFillColor(CGColor(srgbRed: red, green: green, blue: blue, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: width, height: height))
        return try #require(ctx.makeImage())
    }

    private func pixel(_ image: CGImage, x: Int, y: Int) -> [Int] {
        guard let crop = image.cropping(to: CGRect(x: x, y: y, width: 1, height: 1)),
              let color = NSBitmapImageRep(cgImage: crop).colorAt(x: 0, y: 0)?.usingColorSpace(.sRGB) else { return [] }
        return [color.redComponent, color.greenComponent, color.blueComponent, color.alphaComponent]
            .map { Int(max(0, min(255, ($0 * 255).rounded()))) }
    }

    private func mouseEvent(_ type: NSEvent.EventType, at point: CGPoint, in view: NSView,
                            clicks: Int = 1) throws -> NSEvent {
        try #require(NSEvent.mouseEvent(with: type, location: view.convert(point, to: nil), modifierFlags: [],
            timestamp: 0, windowNumber: view.window?.windowNumber ?? 0, context: nil,
            eventNumber: 0, clickCount: clicks, pressure: 1))
    }

    private func keyEvent(_ chars: String, keyCode: UInt16, window: NSWindow,
                          modifiers: NSEvent.ModifierFlags = []) throws -> NSEvent {
        try #require(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers,
            timestamp: 0, windowNumber: window.windowNumber, context: nil,
            characters: chars, charactersIgnoringModifiers: chars, isARepeat: false, keyCode: keyCode))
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
            CVPixelBufferLockBaseAddress(buffer, [])
            memset(CVPixelBufferGetBaseAddress(buffer), Int32((frame * 7) % 255), CVPixelBufferGetDataSize(buffer))
            CVPixelBufferUnlockBaseAddress(buffer, [])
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
