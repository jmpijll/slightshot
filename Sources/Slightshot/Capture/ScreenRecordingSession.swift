import AppKit
import AVFoundation
import os
import ScreenCaptureKit

/// Options captured at the start of a screen recording session.
nonisolated struct RecordingOptions: Sendable {
    var includeCursor: Bool = false
    var recordMicrophone: Bool = false
    var recordSystemAudio: Bool = false
    var record60FPS: Bool = false
    var exceptingWindowIDs: Set<CGWindowID> = []
}

/// Owns ScreenCaptureKit and one private temporary directory. Its filter excludes
/// every Slightshot window, including the live Stop control and timer.
final class ScreenRecordingSession: NSObject {
    nonisolated static let directoryPrefix = "Slightshot-Recording-"
    let directory: URL
    let sourceURL: URL
    let size: CGSize
    let is60FPS: Bool
    var onStarted: (() -> Void)?
    var onFinished: ((Result<URL, Error>) -> Void)?

    private var stream: SCStream?
    private var recording: SCRecordingOutput?
    private var result: Result<URL, Error>?
    private var isStopping = false
    private var hasStartedRecording = false
    private var streamError: Error?
    private var recovery: Task<Void, Never>?
    private let lock: FolderLock

    init(display: CapturedDisplay, selection: CGRect, is60FPS: Bool = false) throws {
        directory = FileManager.default.temporaryDirectory
            .appendingPathComponent(Self.directoryPrefix + UUID().uuidString, isDirectory: true)
        sourceURL = directory.appendingPathComponent("source.mp4")
        size = RecordingQuality.high.dimensions(for: display.pixelRect(for: selection).size)
        self.is60FPS = is60FPS
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        lock = try FolderLock(directory: directory)
        super.init()
    }

    var duration: TimeInterval { recording?.recordedDuration.seconds ?? 0 }

    func start(displayID: CGDirectDisplayID, selection: CGRect, options: RecordingOptions) async throws {
        guard ScreenRecordingPermission.isGranted else { throw CaptureError.permissionDenied }
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let display = content.displays.first(where: { $0.displayID == displayID }) else {
            throw RecordingError.displayDisconnected
        }
        try Task.checkCancellation()
        let ownApps = content.applications.filter { $0.processID == ProcessInfo.processInfo.processIdentifier }
        let excepted = options.exceptingWindowIDs.isEmpty
            ? []
            : content.windows.filter { options.exceptingWindowIDs.contains($0.windowID) }
        let filter = SCContentFilter(display: display, excludingApplications: ownApps, exceptingWindows: excepted)
        let configuration = SCStreamConfiguration()
        // sourceRect uses display points with its origin at the top-left, exactly
        // the same coordinates as the region-selection overlay.
        configuration.sourceRect = selection
        configuration.width = Int(size.width)
        configuration.height = Int(size.height)
        configuration.minimumFrameInterval = CMTime(value: 1, timescale: options.record60FPS ? 60 : 30)
        configuration.queueDepth = options.record60FPS ? 8 : 5
        configuration.showsCursor = options.includeCursor
        configuration.capturesAudio = options.recordSystemAudio
        configuration.captureMicrophone = options.recordMicrophone
        configuration.pixelFormat = kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
        configuration.colorSpaceName = CGColorSpace.sRGB
        configuration.scalesToFit = true

        let stream = SCStream(filter: filter, configuration: configuration, delegate: self)
        self.stream = stream
        let outputConfiguration = SCRecordingOutputConfiguration()
        outputConfiguration.outputURL = sourceURL
        outputConfiguration.videoCodecType = .h264
        outputConfiguration.outputFileType = .mp4
        let recording = SCRecordingOutput(configuration: outputConfiguration, delegate: self)
        self.recording = recording
        try stream.addRecordingOutput(recording)
        try await stream.startCapture()
        if case .failure(let error) = result { throw error }
    }

    func stop() async {
        guard !isStopping, let stream else { return }
        isStopping = true
        do {
            try await stream.stopCapture()
        } catch {
            finish(.failure(error))
        }
    }

    /// Also covers startup failures, before ScreenCaptureKit can notify its delegate.
    func failed(_ error: Error) { finish(.failure(error)) }

    func cleanUp() {
        recovery?.cancel()
        try? FileManager.default.removeItem(at: directory)
        lock.release()
        stream = nil
        recording = nil
    }

    func recordingDidStart() {
        hasStartedRecording = true
        onStarted?()
    }

    func recordingDidFinish() { finish(.success(sourceURL)) }

    func recordingDidFail(_ error: Error) { finish(.failure(streamError ?? error)) }

    /// ScreenCaptureKit can report a stopped stream before its recording output
    /// finalises the movie, so a started recording waits briefly for that verdict
    /// or a playable file. Bounded by `timeout` (default 10 s / 5 checks at 2 s)
    /// so an empty or stalled output never hangs forever.
    func streamDidStop(
        with error: Error,
        recheckEvery interval: Duration = .seconds(2),
        timeout: Duration = .seconds(10)
    ) {
        guard hasStartedRecording else { return finish(.failure(error)) }
        guard streamError == nil else { return }
        streamError = error
        isStopping = true
        let deadline = ContinuousClock.now + timeout
        recovery = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: interval)
                guard let session = self, session.result == nil else { return }
                if await session.playableDuration() != nil, session.result == nil {
                    session.finish(.success(session.sourceURL))
                    return
                }
                if ContinuousClock.now >= deadline, session.result == nil {
                    session.finish(.failure(error))
                    return
                }
            }
        }
    }

    private func finish(_ result: Result<URL, Error>) {
        guard self.result == nil else { return }
        self.result = result
        recovery?.cancel()
        onFinished?(result)
    }
}

extension ScreenRecordingSession: SCRecordingOutputDelegate, SCStreamDelegate {
    nonisolated func recordingOutputDidStartRecording(_ recordingOutput: SCRecordingOutput) {
        Task { @MainActor [weak self] in self?.recordingDidStart() }
    }

    nonisolated func recordingOutputDidFinishRecording(_ recordingOutput: SCRecordingOutput) {
        Task { @MainActor [weak self] in self?.recordingDidFinish() }
    }

    nonisolated func recordingOutput(_ recordingOutput: SCRecordingOutput, didFailWithError error: Error) {
        Task { @MainActor [weak self] in self?.recordingDidFail(error) }
    }

    nonisolated func stream(_ stream: SCStream, didStopWithError error: Error) {
        Task { @MainActor [weak self] in self?.streamDidStop(with: error) }
    }
}

extension ScreenRecordingSession {
    /// Duration of the movie on disk, or nil unless it has a video track whose
    /// first frame decodes.
    func playableDuration() async -> TimeInterval? {
        guard FileManager.default.fileExists(atPath: sourceURL.path) else { return nil }
        let asset = AVURLAsset(url: sourceURL)
        guard let tracks = try? await asset.loadTracks(withMediaType: .video), !tracks.isEmpty,
              let duration = try? await asset.load(.duration),
              duration.seconds.isFinite, duration.seconds > 0 else { return nil }
        let generator = AVAssetImageGenerator(asset: asset)
        generator.requestedTimeToleranceAfter = duration
        guard (try? await generator.image(at: .zero)) != nil else { return nil }
        return duration.seconds
    }

    /// Removes recording folders a crash or forced quit left behind. A folder is
    /// kept while another process holds its lock, or if it was created after `cutoff`.
    nonisolated static func removeAbandonedDirectories(prefix: String, in parent: URL, createdBefore cutoff: Date) {
        let manager = FileManager.default
        let keys: Set<URLResourceKey> = [.creationDateKey, .isDirectoryKey]
        guard let children = try? manager.contentsOfDirectory(at: parent, includingPropertiesForKeys: Array(keys))
        else { return }
        for child in children {
            let name = child.lastPathComponent
            guard name.hasPrefix(prefix), UUID(uuidString: String(name.dropFirst(prefix.count))) != nil,
                  let values = try? child.resourceValues(forKeys: keys), values.isDirectory == true,
                  let created = values.creationDate, created < cutoff,
                  let lock = try? FolderLock(directory: child) else { continue }
            defer { lock.release() }
            do {
                try manager.removeItem(at: child)
            } catch {
                Log.capture.error("Abandoned recording not removed: \(error.localizedDescription, privacy: .public)")
            }
        }
    }
}

/// An exclusive `flock` on a marker file inside a temporary folder. The kernel
/// drops it when the owning process exits, so a held lock proves the folder is live.
nonisolated final class FolderLock: Sendable {
    static let filename = ".slightshot-lock"
    private let descriptorLock: OSAllocatedUnfairLock<Int32>

    /// Throws when another process already holds the folder.
    init(directory: URL) throws {
        let path = directory.appendingPathComponent(Self.filename).path
        let fd = open(path, O_RDWR | O_CREAT | O_EXLOCK | O_NONBLOCK | O_CLOEXEC, 0o600)
        guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        descriptorLock = OSAllocatedUnfairLock(initialState: fd)
    }

    func release() {
        let fd: Int32 = descriptorLock.withLock { current in
            let previous = current
            current = -1
            return previous
        }
        guard fd >= 0 else { return }
        close(fd)
    }

    deinit { release() }
}
