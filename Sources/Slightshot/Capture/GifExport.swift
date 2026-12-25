import AVFoundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

/// Native ImageIO animated GIF exporter with trimmed range, 15 fps cadence,
/// and timed annotations burned in.
nonisolated enum GifExport {
    static let defaultFPS = 15

    private struct Job: Sendable {
        let metadata: RecordingExport.SourceMetadata
        let destination: URL
        let quality: RecordingQuality
        let trim: VideoTrim
        let annotations: [VideoFrameRenderer.PreparedAnnotation]
        let fps: Int
        let onProgress: (@Sendable (Double) -> Void)?
    }

    static func dimensions(for source: CGSize, quality: RecordingQuality) -> CGSize {
        let maxSide: CGFloat = switch quality {
        case .compact: 640
        case .balanced: 960
        case .high: 1280
        }
        let scale = min(1, maxSide / max(1, max(source.width, source.height)))
        return CGSize(width: max(2, (source.width * scale).rounded()),
                      height: max(2, (source.height * scale).rounded()))
    }

    @MainActor static func save(
        source: URL, to destination: URL, quality: RecordingQuality = .balanced,
        annotations: [VideoAnnotation] = [], trim: VideoTrim? = nil,
        fps: Int = defaultFPS,
        onProgress: (@Sendable (Double) -> Void)? = nil
    ) async throws {
        try Task.checkCancellation()
        try RecordingExport.validateDestination(source: source, destination: destination)
        let metadata = try await RecordingExport.loadSourceMetadata(url: source)
        let effectiveTrim = trim.map { VideoTrim(start: $0.start, end: $0.end, recording: metadata.duration.seconds) }
            ?? .whole(metadata.duration.seconds)
        let trimmedMarks = annotations.compactMap { $0.trimmed(to: effectiveTrim) }
        var prepared: [VideoFrameRenderer.PreparedAnnotation] = []
        if !trimmedMarks.isEmpty {
            prepared = try VideoFrameRenderer.prepare(
                trimmedMarks, size: metadata.sourceBounds.size, duration: effectiveTrim.duration
            )
        }
        let job = Job(metadata: metadata, destination: destination, quality: quality,
                      trim: effectiveTrim, annotations: prepared, fps: max(1, fps), onProgress: onProgress)
        try await encodePrepared(job)
    }

    @concurrent private static func encodePrepared(_ job: Job) async throws {
        try Task.checkCancellation()
        let (stagingDirectory, removeStaging) = try RecordingExport.makeStagingDirectory(beside: job.destination)
        defer { removeStaging() }
        let staged = stagingDirectory.appendingPathComponent("recording.gif")

        let sourceSize = job.metadata.sourceBounds.size
        let outputSize = dimensions(for: sourceSize, quality: job.quality)
        let step = 1.0 / Double(job.fps)
        let frameCount = max(1, Int((job.trim.duration * Double(job.fps)).rounded()))

        guard let destinationRef = CGImageDestinationCreateWithURL(
            staged as CFURL, UTType.gif.identifier as CFString, frameCount, nil
        ) else {
            throw RecordingError.failed("Could not create the GIF file.")
        }

        let fileProperties = [
            kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]
        ] as CFDictionary
        CGImageDestinationSetProperties(destinationRef, fileProperties)

        let frameProperties = [
            kCGImagePropertyGIFDictionary: [
                kCGImagePropertyGIFDelayTime: step,
                kCGImagePropertyGIFUnclampedDelayTime: step,
            ]
        ] as CFDictionary

        let generator = AVAssetImageGenerator(asset: job.metadata.asset)
        generator.appliesPreferredTrackTransform = true
        generator.requestedTimeToleranceBefore = CMTime(seconds: step / 2, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: step / 2, preferredTimescale: 600)
        if job.annotations.isEmpty {
            generator.maximumSize = outputSize
        }

        let drawingContext = job.annotations.isEmpty ? nil : VideoFrameRenderer.makeContext(size: sourceSize)
        let scaleContext = VideoFrameRenderer.makeContext(size: outputSize)
        var writtenFrames = 0

        for index in 0..<frameCount {
            try Task.checkCancellation()
            let relativeTime = Double(index) * step
            let sourceTime = min(job.trim.end - 1.0 / 600, job.trim.start + relativeTime)
            let cmTime = CMTime(seconds: max(job.trim.start, sourceTime), preferredTimescale: 600)

            let rawFrame: CGImage
            do {
                rawFrame = try await generator.image(at: cmTime).image
            } catch {
                continue
            }

            let finalFrame: CGImage = try autoreleasepool {
                var current = rawFrame
                if let drawingContext, !job.annotations.isEmpty {
                    current = try VideoFrameRenderer.render(
                        image: current, at: relativeTime, prepared: job.annotations, context: drawingContext
                    )
                }
                if current.width != Int(outputSize.width) || current.height != Int(outputSize.height),
                   let scaleContext {
                    scaleContext.interpolationQuality = .high
                    scaleContext.draw(current, in: CGRect(origin: .zero, size: outputSize))
                    if let scaled = scaleContext.makeImage() { current = scaled }
                }
                return current
            }

            CGImageDestinationAddImage(destinationRef, finalFrame, frameProperties)
            writtenFrames += 1
            job.onProgress?(min(0.95, Double(index + 1) / Double(frameCount)))
        }

        guard writtenFrames > 0 else { throw RecordingError.empty }
        try Task.checkCancellation()
        guard CGImageDestinationFinalize(destinationRef) else {
            throw RecordingError.failed("Could not finalize the GIF file.")
        }
        try RecordingExport.commitStagedFile(staged, to: job.destination)
        job.onProgress?(1)
    }
}
