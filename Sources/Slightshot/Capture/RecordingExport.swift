import AVFoundation
import CoreImage

nonisolated enum RecordingExport {
    static let stagingPrefix = ".slightshot-"
    private static let stagingParentsKey = "RecordingExportStagingParents"
    private static let stagingParentsLock = NSLock()

    struct SourceMetadata: @unchecked Sendable {
        let asset: AVURLAsset
        let videoTrack: AVAssetTrack
        let audioTrack: AVAssetTrack?
        let duration: CMTime
        let preferredTransform: CGAffineTransform
        let sourceBounds: CGRect
        let minFrameDuration: CMTime
    }

    private struct ExportJob: Sendable {
        let metadata: SourceMetadata
        let destination: URL
        let quality: RecordingQuality
        let trim: VideoTrim?
        let annotations: [VideoFrameRenderer.PreparedAnnotation]
        let allow60FPS: Bool
        let onStagingCreated: (@Sendable (URL) -> Void)?
        let onProgress: (@Sendable (Double) -> Void)?
    }

    private struct MediaPump: @unchecked Sendable {
        let videoOutput: AVAssetReaderVideoCompositionOutput
        let videoInput: AVAssetWriterInput
        let adaptor: AVAssetWriterInputPixelBufferAdaptor?
        let audioOutput: AVAssetReaderTrackOutput?
        let audioInput: AVAssetWriterInput?
        let processor: VideoExportFrameProcessor?
        let cancellation: ExportCancellation
        let totalSeconds: Double
        let onProgress: (@Sendable (Double) -> Void)?
    }

    /// Folders where an export staged its output and has not yet cleaned up.
    /// Launch sweeps them, since a crash can leave staging beside any destination.
    static var stagingParents: [URL] {
        stagingParentsLock.withLock {
            (UserDefaults.standard.stringArray(forKey: stagingParentsKey) ?? []).map { URL(fileURLWithPath: $0) }
        }
    }

    static func forgetStagingParent(_ parent: URL) {
        stagingParentsLock.withLock {
            guard let children = try? FileManager.default.contentsOfDirectory(
                at: parent, includingPropertiesForKeys: nil),
                  !children.contains(where: {
                      let name = $0.lastPathComponent
                      return name.hasPrefix(stagingPrefix)
                          && UUID(uuidString: String(name.dropFirst(stagingPrefix.count))) != nil
                  }) else { return }
            let paths = UserDefaults.standard.stringArray(forKey: stagingParentsKey) ?? []
            UserDefaults.standard.set(paths.filter { $0 != parent.path }, forKey: stagingParentsKey)
        }
    }

    static func rememberStagingParent(_ parent: URL) {
        stagingParentsLock.withLock {
            rememberStagingParentWhileLocked(parent)
        }
    }

    private static func rememberStagingParentWhileLocked(_ parent: URL) {
        let paths = UserDefaults.standard.stringArray(forKey: stagingParentsKey) ?? []
        guard !paths.contains(parent.path) else { return }
        UserDefaults.standard.set(paths + [parent.path], forKey: stagingParentsKey)
    }

    /// Snapshot the editor's AppKit marks before entering the encoder worker.
    /// Only immutable cropped overlays cross the actor boundary.
    /// A trim keeps only its range, starting at zero; marks outside it are dropped.
    @MainActor static func save(
        source: URL, to destination: URL, quality: RecordingQuality,
        annotations: [VideoAnnotation] = [], trim: VideoTrim? = nil,
        allow60FPS: Bool = false,
        onStagingCreated: (@Sendable (URL) -> Void)? = nil,
        onProgress: (@Sendable (Double) -> Void)? = nil
    ) async throws {
        try Task.checkCancellation()
        try validateDestination(source: source, destination: destination)
        let metadata = try await loadSourceMetadata(url: source)
        let trimmedMarks = trim.map { trim in annotations.compactMap { $0.trimmed(to: trim) } } ?? annotations
        var prepared: [VideoFrameRenderer.PreparedAnnotation] = []
        if !trimmedMarks.isEmpty {
            prepared = try VideoFrameRenderer.prepare(
                trimmedMarks, size: metadata.sourceBounds.size,
                duration: trim?.duration ?? metadata.duration.seconds
            )
        }
        let job = ExportJob(
            metadata: metadata, destination: destination, quality: quality, trim: trim,
            annotations: prepared, allow60FPS: allow60FPS,
            onStagingCreated: onStagingCreated, onProgress: onProgress
        )
        try await savePrepared(job)
    }

    static func loadSourceMetadata(url: URL) async throws -> SourceMetadata {
        let asset = AVURLAsset(url: url)
        guard let videoTrack = try await asset.loadTracks(withMediaType: .video).first else {
            throw RecordingError.empty
        }
        let duration = try await asset.load(.duration)
        guard duration.isNumeric, duration.seconds > 0 else { throw RecordingError.empty }
        let naturalSize = try await videoTrack.load(.naturalSize)
        let preferredTransform = try await videoTrack.load(.preferredTransform)
        let minFrameDuration = try await videoTrack.load(.minFrameDuration)
        let audioTrack = try await asset.loadTracks(withMediaType: .audio).first
        let sourceBounds = CGRect(origin: .zero, size: naturalSize).applying(preferredTransform).integral
        return SourceMetadata(
            asset: asset, videoTrack: videoTrack, audioTrack: audioTrack,
            duration: duration, preferredTransform: preferredTransform,
            sourceBounds: sourceBounds, minFrameDuration: minFrameDuration
        )
    }

    static func validateDestination(source: URL, destination: URL) throws {
        let original = source.standardizedFileURL.resolvingSymlinksInPath()
        let target = destination.standardizedFileURL.resolvingSymlinksInPath()
        let keys: Set<URLResourceKey> = [.fileResourceIdentifierKey]
        let originalID = (try? original.resourceValues(forKeys: keys))?.fileResourceIdentifier
        let targetID = (try? target.resourceValues(forKeys: keys))?.fileResourceIdentifier
        let sameFile = originalID.map { identifier in
            targetID.map { identifier.isEqual($0) } ?? false
        } ?? false
        guard original != target, !sameFile else {
            throw RecordingError.failed("Choose a save location different from the temporary recording. "
                + "The original video has been preserved.")
        }
    }

    /// AVFoundation may create auxiliary .sb files beside its output. Keep the
    /// entire job in a private, locked directory so cancellation removes those
    /// too, while the final move still stays on the destination filesystem.
    static func makeStagingDirectory(beside destination: URL) throws -> (URL, () -> Void) {
        let parent = destination.deletingLastPathComponent()
        let directory = parent.appendingPathComponent(stagingPrefix + UUID().uuidString, isDirectory: true)
        do {
            let lock = try stagingParentsLock.withLock {
                rememberStagingParentWhileLocked(parent)
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                        attributes: [.posixPermissions: 0o700])
                return try FolderLock(directory: directory)
            }
            return (directory, {
                try? FileManager.default.removeItem(at: directory)
                lock.release()
                forgetStagingParent(parent)
            })
        } catch {
            try? FileManager.default.removeItem(at: directory)
            forgetStagingParent(parent)
            throw error
        }
    }

    static func commitStagedFile(_ staged: URL, to destination: URL) throws {
        if FileManager.default.fileExists(atPath: destination.path) {
            _ = try FileManager.default.replaceItemAt(destination, withItemAt: staged)
        } else {
            try FileManager.default.moveItem(at: staged, to: destination)
        }
    }

    /// Reader and writer backpressure keep encoding off the main actor.
    /// The output is staged alongside its destination; an existing
    /// file is replaced only after a complete, playable MP4 has been written.
    @concurrent private static func savePrepared(_ job: ExportJob) async throws {
        try Task.checkCancellation()
        let (stagingDirectory, removeStaging) = try makeStagingDirectory(beside: job.destination)
        defer { removeStaging() }
        job.onStagingCreated?(stagingDirectory)
        let staged = stagingDirectory.appendingPathComponent("recording.mp4")

        let keptMedia = try await kept(job.trim, of: job.metadata)
        let duration = try await keptMedia.asset.load(.duration)
        let frameDuration = job.quality.frameDuration(
            forSourceMinimum: job.metadata.minFrameDuration, allow60FPS: job.allow60FPS
        )
        let sourceSize = job.metadata.sourceBounds.size
        let size = job.quality.dimensions(for: sourceSize)
        let geometry = FrameGeometry(sourceBounds: job.metadata.sourceBounds,
                                     preferredTransform: job.metadata.preferredTransform, outputSize: size)

        let reader = try AVAssetReader(asset: keptMedia.asset)
        let videoOutput = compositionOutput(track: keptMedia.videoTrack, duration: duration, geometry: geometry,
                                            frameDuration: frameDuration, annotated: !job.annotations.isEmpty)
        reader.add(videoOutput)

        let writer = try AVAssetWriter(outputURL: staged, fileType: .mp4)
        writer.shouldOptimizeForNetworkUse = true
        let videoInput = encodingInput(size: size, quality: job.quality, allow60FPS: job.allow60FPS)
        writer.add(videoInput)

        let adaptor: AVAssetWriterInputPixelBufferAdaptor? = job.annotations.isEmpty ? nil
            : AVAssetWriterInputPixelBufferAdaptor(
                assetWriterInput: videoInput,
                sourcePixelBufferAttributes: [
                    kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
                    kCVPixelBufferWidthKey as String: Int(size.width),
                    kCVPixelBufferHeightKey as String: Int(size.height),
                ]
            )

        let (audioOutput, audioInput) = attachAudioIfPresent(keptMedia.audioTrack, reader: reader, writer: writer)
        let cancellation = ExportCancellation(reader: reader, writer: writer)
        do {
            try await withTaskCancellationHandler {
                try Task.checkCancellation()
                let processor = job.annotations.isEmpty ? nil
                    : try VideoExportFrameProcessor(sourceSize: sourceSize, outputSize: size,
                                                    annotations: job.annotations)
                try cancellation.start()
                let pump = MediaPump(
                    videoOutput: videoOutput, videoInput: videoInput, adaptor: adaptor,
                    audioOutput: audioOutput, audioInput: audioInput, processor: processor,
                    cancellation: cancellation, totalSeconds: max(0.001, duration.seconds),
                    onProgress: job.onProgress
                )
                let frameCount = try await pumpMedia(pump)
                guard frameCount > 0 else { throw RecordingError.empty }
                try cancellation.beginFinishing(at: duration) {
                    videoInput.markAsFinished()
                    audioInput?.markAsFinished()
                }
                try await finishAndCommit(writer: writer, staged: staged, destination: job.destination)
                job.onProgress?(1)
            } onCancel: {
                DispatchQueue.global(qos: .userInitiated).async { cancellation.cancel() }
            }
        } catch {
            cancellation.cancel()
            if Task.isCancelled { throw CancellationError() }
            throw error
        }
    }

    private static func attachAudioIfPresent(
        _ audioTrack: AVAssetTrack?, reader: AVAssetReader, writer: AVAssetWriter
    ) -> (AVAssetReaderTrackOutput?, AVAssetWriterInput?) {
        guard let audioTrack else { return (nil, nil) }
        let output = AVAssetReaderTrackOutput(track: audioTrack, outputSettings: nil)
        let input = AVAssetWriterInput(mediaType: .audio, outputSettings: nil)
        input.expectsMediaDataInRealTime = false
        guard reader.canAdd(output), writer.canAdd(input) else { return (nil, nil) }
        reader.add(output)
        writer.add(input)
        return (output, input)
    }

    /// Runs blocking AVAssetReader / AVAssetWriter frame pumping on a GCD worker
    /// thread so concurrent exports never starve Swift's cooperative thread pool.
    private static func pumpMedia(_ pump: MediaPump) async throws -> Int {
        try await withCheckedThrowingContinuation { continuation in
            DispatchQueue.global(qos: .userInitiated).async {
                do {
                    let count = try pumpMediaSync(pump)
                    continuation.resume(returning: count)
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    private static func pumpMediaSync(_ pump: MediaPump) throws -> Int {
        var frameCount = 0
        var audioFinished = pump.audioOutput == nil
        var lastReportedProgress = -1.0

        while let sample = pump.videoOutput.copyNextSampleBuffer() {
            if pump.cancellation.isCancelled { throw CancellationError() }
            let pts = CMSampleBufferGetPresentationTimeStamp(sample)

            if let adaptor = pump.adaptor, let processor = pump.processor {
                guard let imageBuffer = CMSampleBufferGetImageBuffer(sample), pts.isNumeric else { continue }
                guard let pool = adaptor.pixelBufferPool else {
                    throw RecordingError.failed("The video encoder buffer pool is unavailable.")
                }
                let outputBuffer = try processor.render(imageBuffer, at: pts.seconds, pool: pool)
                try appendWhenReadySync(cancellation: pump.cancellation) {
                    try pump.cancellation.append(
                        isReady: { pump.videoInput.isReadyForMoreMediaData },
                        perform: { adaptor.append(outputBuffer, withPresentationTime: pts) }
                    )
                }
            } else {
                try appendWhenReadySync(cancellation: pump.cancellation) {
                    try pump.cancellation.append(
                        isReady: { pump.videoInput.isReadyForMoreMediaData },
                        perform: { pump.videoInput.append(sample) }
                    )
                }
            }
            frameCount += 1

            if pts.isNumeric {
                let progress = min(0.99, max(0, pts.seconds / pump.totalSeconds))
                if progress - lastReportedProgress >= 0.02 {
                    lastReportedProgress = progress
                    pump.onProgress?(progress)
                }
            }

            if !audioFinished, let aOut = pump.audioOutput, let aIn = pump.audioInput {
                while aIn.isReadyForMoreMediaData {
                    guard let audioSample = aOut.copyNextSampleBuffer() else {
                        audioFinished = true
                        break
                    }
                    _ = try pump.cancellation.append(
                        isReady: { aIn.isReadyForMoreMediaData },
                        perform: { aIn.append(audioSample) }
                    )
                }
            }
        }

        if !audioFinished, let aOut = pump.audioOutput, let aIn = pump.audioInput {
            while let audioSample = aOut.copyNextSampleBuffer() {
                if pump.cancellation.isCancelled { throw CancellationError() }
                try appendWhenReadySync(cancellation: pump.cancellation) {
                    try pump.cancellation.append(
                        isReady: { aIn.isReadyForMoreMediaData },
                        perform: { aIn.append(audioSample) }
                    )
                }
            }
        }
        return frameCount
    }

    private static func appendWhenReadySync(
        cancellation: ExportCancellation, _ append: () throws -> Bool
    ) throws {
        while true {
            if cancellation.isCancelled { throw CancellationError() }
            if try append() { return }
            Thread.sleep(forTimeInterval: 0.001)
        }
    }

    private struct KeptMedia: @unchecked Sendable {
        let asset: AVAsset
        let videoTrack: AVAssetTrack
        let audioTrack: AVAssetTrack?
    }

    private static func kept(_ trim: VideoTrim?, of metadata: SourceMetadata) async throws -> KeptMedia {
        guard let trim = trim.map({ VideoTrim(start: $0.start, end: $0.end, recording: metadata.duration.seconds) }),
              !trim.isWhole(of: metadata.duration.seconds) else {
            return KeptMedia(asset: metadata.asset, videoTrack: metadata.videoTrack, audioTrack: metadata.audioTrack)
        }
        let composition = AVMutableComposition()
        guard let keptVideo = composition.addMutableTrack(withMediaType: .video,
                                                          preferredTrackID: kCMPersistentTrackID_Invalid) else {
            throw RecordingError.failed("The trimmed video could not be prepared.")
        }
        let range = CMTimeRange(start: CMTime(seconds: trim.start, preferredTimescale: 600),
                                end: CMTime(seconds: trim.end, preferredTimescale: 600))
        try keptVideo.insertTimeRange(range, of: metadata.videoTrack, at: .zero)
        keptVideo.preferredTransform = metadata.preferredTransform

        var keptAudio: AVAssetTrack?
        if let sourceAudio = metadata.audioTrack,
           let mutableAudio = composition.addMutableTrack(withMediaType: .audio,
                                                          preferredTrackID: kCMPersistentTrackID_Invalid) {
            try? mutableAudio.insertTimeRange(range, of: sourceAudio, at: .zero)
            keptAudio = mutableAudio
        }
        return KeptMedia(asset: composition, videoTrack: keptVideo, audioTrack: keptAudio)
    }

    /// Cooperative backpressure wait that yields while the encoder drains.
    nonisolated(nonsending) static func appendWhenReady(_ append: () throws -> Bool) async throws {
        while true {
            try Task.checkCancellation()
            if try append() { return }
            try await Task.sleep(for: .milliseconds(1))
        }
    }

    private static func finishAndCommit(writer: AVAssetWriter, staged: URL, destination: URL) async throws {
        await writer.finishWriting()
        try Task.checkCancellation()
        guard writer.status == .completed else {
            throw writer.error ?? RecordingError.failed("Video encoding failed.")
        }
        try commitStagedFile(staged, to: destination)
    }

    private struct FrameGeometry {
        let sourceBounds: CGRect
        let preferredTransform: CGAffineTransform
        let outputSize: CGSize
    }

    private static func compositionOutput(
        track: AVAssetTrack, duration: CMTime, geometry: FrameGeometry, frameDuration: CMTime, annotated: Bool
    ) -> AVAssetReaderVideoCompositionOutput {
        let bounds = geometry.sourceBounds
        let decodeSize = annotated ? bounds.size : geometry.outputSize
        let transform = geometry.preferredTransform
            .concatenating(CGAffineTransform(translationX: -bounds.minX, y: -bounds.minY))
            .concatenating(CGAffineTransform(scaleX: decodeSize.width / bounds.width,
                                             y: decodeSize.height / bounds.height))

        let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: track)
        layer.setTransform(transform, at: .zero)
        let instruction = AVMutableVideoCompositionInstruction()
        instruction.timeRange = CMTimeRange(start: .zero, duration: duration)
        instruction.layerInstructions = [layer]

        let composition = AVMutableVideoComposition()
        composition.frameDuration = frameDuration
        composition.renderSize = decodeSize
        composition.instructions = [instruction]

        let output = AVAssetReaderVideoCompositionOutput(videoTracks: [track], videoSettings: [
            kCVPixelBufferPixelFormatTypeKey as String: annotated
                ? kCVPixelFormatType_32BGRA : kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
        ])
        output.videoComposition = composition
        return output
    }

    private static func encodingInput(size: CGSize, quality: RecordingQuality, allow60FPS: Bool) -> AVAssetWriterInput {
        let fps = Int((quality == .high && allow60FPS) ? 60 : quality.framesPerSecond)
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: Int(size.width),
            AVVideoHeightKey: Int(size.height),
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: quality.bitrate(for: size, allow60FPS: allow60FPS),
                AVVideoExpectedSourceFrameRateKey: fps,
                AVVideoMaxKeyFrameIntervalKey: fps * 2,
                AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
            ],
        ])
        input.expectsMediaDataInRealTime = false
        return input
    }
}
