import AVFoundation
import Testing
@testable import Slightshot

@Suite(.serialized)
struct RecordingExportTests {
    @Test func qualityDimensionsPreserveAspectAndNeverUpscale() {
        let source = CGSize(width: 3025, height: 1981)
        for quality in RecordingQuality.allCases {
            let size = quality.dimensions(for: source)
            #expect(size.width <= source.width && size.height <= source.height)
            #expect(max(size.width, size.height) <= quality.maximumDimension)
            #expect(Int(size.width).isMultiple(of: 2) && Int(size.height).isMultiple(of: 2))
            #expect(abs(size.width / size.height - source.width / source.height) < 0.005)
        }
        #expect(RecordingQuality.high.dimensions(for: CGSize(width: 101, height: 79)) == CGSize(width: 100, height: 78))
    }

    @Test func realExportsArePlayableAndApplyQuality() async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let source = directory.appendingPathComponent("source.mp4")
        try await createMovingVideo(at: source)
        var fileSizes: [RecordingQuality: Int] = [:]
        for quality in RecordingQuality.allCases {
            let destination = directory.appendingPathComponent("\(quality.rawValue).mp4")
            try await RecordingExport.save(source: source, to: destination, quality: quality)
            let asset = AVURLAsset(url: destination)
            #expect(try await asset.load(.isPlayable))
            let track = try #require(try await asset.loadTracks(withMediaType: .video).first)
            let dimensions = try await track.load(.naturalSize)
            #expect(dimensions == quality.dimensions(for: CGSize(width: 2048, height: 1200)))
            let duration = try await asset.load(.duration)
            #expect(abs(duration.seconds - 2) < 0.1)
            try await verifyFrameCadence(asset: asset, track: track, quality: quality, duration: duration)
            let descriptions = try await track.load(.formatDescriptions)
            #expect(descriptions.first.map { CMFormatDescriptionGetMediaSubType($0) } == kCMVideoCodecType_H264)
            fileSizes[quality] = try Data(contentsOf: destination).count
        }
        #expect(try #require(fileSizes[.compact]) < #require(fileSizes[.high]))
        #expect(try FileManager.default.contentsOfDirectory(atPath: directory.path)
            .contains(where: { $0.hasPrefix(".slightshot-") }) == false)
    }

    @MainActor @Test(arguments: [false, true])
    func highExportPreservesSlowerSourceCadence(annotated: Bool) async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let source = directory.appendingPathComponent("source.mp4")
        try await createMovingVideo(at: source, frameRate: 24)
        let destination = directory.appendingPathComponent("high.mp4")
        let annotations = annotated ? [VideoAnnotation(annotation: Annotation(
            shape: .line(from: CGPoint(x: 100, y: 100), to: CGPoint(x: 300, y: 100)),
            color: .red, lineWidth: 8), start: 0.5, end: 1.5)] : []
        try await RecordingExport.save(source: source, to: destination, quality: .high, annotations: annotations)
        let asset = AVURLAsset(url: destination)
        let track = try #require(try await asset.loadTracks(withMediaType: .video).first)
        try await verifyFrameCadence(asset: asset, track: track, quality: .high,
                                    duration: asset.load(.duration), sourceFramesPerSecond: 24)
    }

    @MainActor @Test(arguments: [false, true])
    func trimmedExportsKeepOnlyTheTrimAtEveryQuality(annotated: Bool) async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let source = directory.appendingPathComponent("source.mp4")
        try await createMovingVideo(at: source)
        let annotations = annotated ? [VideoAnnotation(annotation: Annotation(
            shape: .line(from: CGPoint(x: 100, y: 100), to: CGPoint(x: 300, y: 100)),
            color: .red, lineWidth: 8), start: 0, end: 2)] : []
        let trim = VideoTrim(start: 0.5, end: 1.7, recording: 2)
        for quality in RecordingQuality.allCases {
            let destination = directory.appendingPathComponent("\(quality.rawValue).mp4")
            try await RecordingExport.save(source: source, to: destination, quality: quality,
                                           annotations: annotations, trim: trim)
            let asset = AVURLAsset(url: destination)
            #expect(try await asset.load(.isPlayable))
            let track = try #require(try await asset.loadTracks(withMediaType: .video).first)
            let duration = try await asset.load(.duration)
            #expect(abs(duration.seconds - trim.duration) <= 1 / Double(quality.framesPerSecond),
                    "\(quality.title): \(duration.seconds) s; trim is \(trim.duration) s")
            try await verifyFrameCadence(asset: asset, track: track, quality: quality, duration: duration)
        }
    }

    @Test func wholeTrimExportsLikeAnUntrimmedRecording() async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let source = directory.appendingPathComponent("source.mp4")
        try await createMovingVideo(at: source)
        let duration = try await AVURLAsset(url: source).load(.duration).seconds
        let untrimmed = directory.appendingPathComponent("untrimmed.mp4")
        let whole = directory.appendingPathComponent("whole.mp4")
        try await RecordingExport.save(source: source, to: untrimmed, quality: .balanced)
        try await RecordingExport.save(source: source, to: whole, quality: .balanced, trim: .whole(duration))
        // H.264 encoding and decode order can vary between identical exports.
        // Compare the presentation timeline a player sees instead.
        let expected = try await streamLayout(of: untrimmed)
        #expect(expected.timestamps.count == 48)
        let actual = try await streamLayout(of: whole)
        #expect(actual.duration == expected.duration)
        #expect(actual.size == expected.size)
        #expect(actual.timestamps == expected.timestamps)
    }

    @Test func cancellationAndBadSourcePreserveExistingDestination() async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let destination = directory.appendingPathComponent("existing.mp4")
        let original = Data("Keep the existing file".utf8)
        try original.write(to: destination)
        let task = Task {
            try await RecordingExport.save(source: directory.appendingPathComponent("missing.mp4"),
                                           to: destination, quality: .compact)
        }
        task.cancel()
        await #expect(throws: CancellationError.self) { try await task.value }
        #expect(try Data(contentsOf: destination) == original)
        await #expect(throws: (any Error).self) {
            try await RecordingExport.save(source: directory.appendingPathComponent("missing.mp4"),
                                           to: destination, quality: .high)
        }
        #expect(try Data(contentsOf: destination) == original)
        #expect(try FileManager.default.contentsOfDirectory(atPath: directory.path) == ["existing.mp4"])

        let source = directory.appendingPathComponent("source.mp4")
        try await createMovingVideo(at: source)
        let activeExport = Task {
            try await RecordingExport.save(source: source, to: destination, quality: .high)
        }
        var didStartWriting = false
        for _ in 0..<500 {
            let stagedDirectories = try FileManager.default.contentsOfDirectory(at: directory,
                                                                                includingPropertiesForKeys: nil)
                .filter { $0.lastPathComponent.hasPrefix(".slightshot-") }
            if stagedDirectories.contains(where: {
                FileManager.default.fileExists(atPath: $0.appendingPathComponent("recording.mp4").path)
            }) {
                didStartWriting = true
                break
            }
            try await Task.sleep(for: .milliseconds(1))
        }
        #expect(didStartWriting)
        activeExport.cancel()
        await #expect(throws: CancellationError.self) { try await activeExport.value }
        #expect(try Data(contentsOf: destination) == original)
        let remaining = try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted()
        #expect(remaining == ["existing.mp4", "source.mp4"])
    }

    @Test func successfulExportAtomicallyReplacesExistingFile() async throws {
        let directory = try temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: directory) }
        let source = directory.appendingPathComponent("source.mp4")
        let destination = directory.appendingPathComponent("existing.mp4")
        try await createMovingVideo(at: source)
        try Data("Old file".utf8).write(to: destination)
        try await RecordingExport.save(source: source, to: destination, quality: .compact)
        #expect(try await AVURLAsset(url: destination).load(.isPlayable))
        #expect(try FileManager.default.contentsOfDirectory(atPath: directory.path).sorted()
            == ["existing.mp4", "source.mp4"])
    }

    /// Container nominalFrameRate can include a short boundary sample and vary
    /// with the encoder used by a hosted macOS runner. Inspect the encoded video
    /// samples instead: a broken fps choice must fail even if metadata looks right.
    nonisolated(nonsending) private func verifyFrameCadence(
        asset: AVAsset, track: AVAssetTrack, quality: RecordingQuality,
        duration: CMTime, sourceFramesPerSecond: Double? = nil
    ) async throws {
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: nil)
        reader.add(output)
        #expect(reader.startReading())
        var timestamps: [Double] = []
        while let sample = output.copyNextSampleBuffer() {
            let pts = CMSampleBufferGetPresentationTimeStamp(sample)
            guard CMSampleBufferGetDataBuffer(sample) != nil, pts.isNumeric else { continue }
            timestamps.append(pts.seconds)
        }
        timestamps.sort() // H.264 may store frames in decode order.
        let fps = min(Double(quality.framesPerSecond), sourceFramesPerSecond ?? Double(quality.framesPerSecond))
        let interval = 1 / fps
        let expectedCount = Int((duration.seconds * fps).rounded())
        #expect(abs(timestamps.count - expectedCount) <= 1,
                "\(quality.title): \(timestamps.count) frames; expected \(expectedCount)")
        let first = try #require(timestamps.first)
        let last = try #require(timestamps.last)
        // Frame reordering can introduce a leading offset in compressed H.264
        // samples. Check cadence and coverage independently of that offset.
        let span = last - first
        #expect(abs(span + interval - duration.seconds) <= interval + 0.001,
                "\(quality.title): frame span \(span); video duration \(duration.seconds)")
        for (previous, next) in zip(timestamps, timestamps.dropFirst()) {
            #expect(abs(next - previous - interval) < 0.001,
                    "\(quality.title): frame interval \(next - previous); expected \(interval)")
        }
    }

    private struct StreamLayout {
        let duration: CMTime
        let size: CGSize
        let timestamps: [CMTime]
    }

    nonisolated(nonsending) private func streamLayout(of url: URL) async throws -> StreamLayout {
        let asset = AVURLAsset(url: url)
        let track = try #require(try await asset.loadTracks(withMediaType: .video).first)
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: nil)
        reader.add(output)
        #expect(reader.startReading())
        var timestamps: [CMTime] = []
        while let sample = output.copyNextSampleBuffer() {
            let pts = CMSampleBufferGetPresentationTimeStamp(sample)
            guard CMSampleBufferGetDataBuffer(sample) != nil, pts.isNumeric else { continue }
            timestamps.append(pts)
        }
        timestamps.sort()
        return StreamLayout(duration: try await asset.load(.duration), size: try await track.load(.naturalSize),
                            timestamps: timestamps)
    }

    private func temporaryDirectory() throws -> URL {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        return directory
    }

    /// A moving, detailed fixture catches an ineffective quality slider and
    /// wrong fps/duration without needing Screen Recording permission or a UI.
    private func createMovingVideo(at url: URL, frameRate: Int32 = 30) async throws {
        let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: 2048, AVVideoHeightKey: 1200,
            AVVideoCompressionPropertiesKey: [AVVideoAverageBitRateKey: 18_000_000],
        ])
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(
            assetWriterInput: input,
            sourcePixelBufferAttributes: [
                kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
                kCVPixelBufferWidthKey as String: 2048,
                kCVPixelBufferHeightKey as String: 1200,
            ]
        )
        writer.add(input)
        #expect(writer.startWriting())
        writer.startSession(atSourceTime: .zero)
        for frame in 0..<(Int(frameRate) * 2) {
            var rawBuffer: CVPixelBuffer?
            let status = CVPixelBufferCreate(kCFAllocatorDefault, 2048, 1200, kCVPixelFormatType_32BGRA, nil, &rawBuffer)
            #expect(status == kCVReturnSuccess)
            let buffer = try #require(rawBuffer)
            CVPixelBufferLockBaseAddress(buffer, [])
            let context = CGContext(data: CVPixelBufferGetBaseAddress(buffer), width: 2048, height: 1200,
                                    bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(buffer),
                                    space: CGColorSpaceCreateDeviceRGB(),
                                    bitmapInfo: CGBitmapInfo.byteOrder32Little.rawValue
                                        | CGImageAlphaInfo.premultipliedFirst.rawValue)!
            for y in stride(from: 0, to: 1200, by: 16) {
                for x in stride(from: 0, to: 2048, by: 16) {
                    context.setFillColor(red: CGFloat((x + frame * 11) % 256) / 255,
                                         green: CGFloat((y + frame * 7) % 256) / 255,
                                         blue: CGFloat(((x / 7) ^ (y / 5) ^ (frame * 3)) % 256) / 255, alpha: 1)
                    context.fill(CGRect(x: x, y: y, width: 16, height: 16))
                }
            }
            CVPixelBufferUnlockBaseAddress(buffer, [])
            try await RecordingExport.appendWhenReady {
                guard input.isReadyForMoreMediaData else { return false }
                return adaptor.append(buffer, withPresentationTime: CMTime(value: Int64(frame), timescale: frameRate))
            }
        }
        input.markAsFinished()
        writer.endSession(atSourceTime: CMTime(value: 2, timescale: 1))
        await writer.finishWriting()
        #expect(writer.status == .completed)
    }
}
