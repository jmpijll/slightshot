import AVFoundation
import CoreImage

/// Save-time choices. Capture always keeps the best source so changing this
/// slider after stopping can never reduce the quality of a later retry.
nonisolated enum RecordingQuality: Int, CaseIterable, Sendable {
    case compact, balanced, high

    var title: String {
        switch self {
        case .compact: "Small & fast"
        case .balanced: "Balanced"
        case .high: "High quality"
        }
    }

    var framesPerSecond: Int32 {
        switch self {
        case .compact: 15
        case .balanced: 24
        case .high: 30
        }
    }

    var maximumDimension: CGFloat {
        switch self {
        case .compact: 1280
        case .balanced: 1920
        case .high: 4096
        }
    }

    func frameDuration(forSourceMinimum source: CMTime, allow60FPS: Bool = false) -> CMTime {
        let capFPS: Int32 = (self == .high && allow60FPS) ? 60 : framesPerSecond
        let limit = CMTime(value: 1, timescale: capFPS)
        // A slower source must keep its own cadence instead of rounding its
        // frames onto a faster grid. Unknown timing still uses the quality cap.
        guard source.isNumeric, source.seconds > 0 else { return limit }
        return CMTimeCompare(source, limit) > 0 ? source : limit
    }

    func dimensions(for source: CGSize) -> CGSize {
        let scale = min(1, maximumDimension / max(source.width, source.height))
        // H.264 chroma samples require even dimensions. Round inward so neither
        // the capture nor the export accidentally includes pixels outside it.
        return CGSize(width: max(2, floor(source.width * scale / 2) * 2),
                      height: max(2, floor(source.height * scale / 2) * 2))
    }

    func bitrate(for size: CGSize, allow60FPS: Bool = false) -> Int {
        let bitsPerPixel: Double = switch self {
        case .compact: 0.08
        case .balanced: 0.14
        case .high: 0.24
        }
        let fps = Double((self == .high && allow60FPS) ? 60 : framesPerSecond)
        return max(150_000, Int(size.width * size.height * fps * bitsPerPixel))
    }

    func detail(for source: CGSize) -> String {
        let size = dimensions(for: source)
        let tradeoff: String = switch self {
        case .compact: "Prioritize smaller files and quicker saving"
        case .balanced: "Balance detail and file size"
        case .high: "Preserve more detail and smoother motion"
        }
        return "\(Int(size.width)) × \(Int(size.height)) · up to \(framesPerSecond) fps\n\(tradeoff)"
    }
}

nonisolated enum RecordingError: LocalizedError {
    case failed(String)
    case empty
    case displayDisconnected

    var errorDescription: String? {
        switch self {
        case .failed(let reason): "The recording could not be saved: \(reason)"
        case .empty: "No video frames were recorded. Try recording for a little longer."
        case .displayDisconnected: "The selected display is no longer available."
        }
    }
}

nonisolated final class ExportCancellation: @unchecked Sendable {
    private enum Phase { case configuring, writing, finishing, cancelled }

    let reader: AVAssetReader
    let writer: AVAssetWriter
    private let lock = NSLock()
    private var phase = Phase.configuring

    init(reader: AVAssetReader, writer: AVAssetWriter) {
        self.reader = reader
        self.writer = writer
    }

    var isCancelled: Bool {
        lock.withLock { phase == .cancelled }
    }

    func cancel() {
        lock.withLock {
            guard phase != .finishing, phase != .cancelled else { return }
            phase = .cancelled
            if reader.status == .reading { reader.cancelReading() }
            if writer.status == .writing { writer.cancelWriting() }
        }
    }

    func start() throws {
        try lock.withLock {
            try Task.checkCancellation()
            guard phase != .cancelled else { throw CancellationError() }
            guard reader.startReading() else {
                throw reader.error ?? RecordingError.failed("The video reader could not start.")
            }
            guard writer.startWriting() else {
                throw writer.error ?? RecordingError.failed("The video encoder could not start.")
            }
            writer.startSession(atSourceTime: .zero)
            phase = .writing
        }
    }

    func append(isReady: () -> Bool, perform: () -> Bool) throws -> Bool {
        try lock.withLock {
            try Task.checkCancellation()
            guard phase == .writing else { throw CancellationError() }
            guard writer.status == .writing else {
                throw writer.error ?? RecordingError.failed("Video encoding failed.")
            }
            guard isReady() else { return false }
            guard perform() else {
                throw writer.error ?? RecordingError.failed("Video frame could not be encoded.")
            }
            return true
        }
    }

    func beginFinishing(at duration: CMTime, finishInputs: () -> Void) throws {
        try lock.withLock {
            try Task.checkCancellation()
            guard phase == .writing else { throw CancellationError() }
            guard writer.status == .writing else {
                throw writer.error ?? RecordingError.failed("Video encoding failed.")
            }
            phase = .finishing
            finishInputs()
            writer.endSession(atSourceTime: duration)
        }
    }
}

nonisolated struct VideoExportFrameProcessor {
    let sourceSize: CGSize
    let outputSize: CGSize
    let annotations: [VideoFrameRenderer.PreparedAnnotation]
    let drawingContext: CGContext
    let imageContext: CIContext
    let colorSpace: CGColorSpace

    init(sourceSize: CGSize, outputSize: CGSize,
         annotations: [VideoFrameRenderer.PreparedAnnotation]) throws {
        self.sourceSize = sourceSize
        self.outputSize = outputSize
        self.annotations = annotations
        guard let context = VideoFrameRenderer.makeContext(size: sourceSize) else {
            throw RecordingError.failed("The video drawing surface could not be allocated.")
        }
        drawingContext = context
        colorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        imageContext = CIContext(options: [.workingColorSpace: colorSpace, .cacheIntermediates: false])
    }

    func render(_ sourceBuffer: CVPixelBuffer, at seconds: TimeInterval,
                pool: CVPixelBufferPool) throws -> CVPixelBuffer {
        var rawBuffer: CVPixelBuffer?
        let status = CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &rawBuffer)
        guard status == kCVReturnSuccess, let buffer = rawBuffer else {
            throw RecordingError.failed("An encoded frame could not be allocated.")
        }

        // Fast path: when no annotations are active at this timestamp, scale
        // directly into the output pixel buffer without a full-res CGImage roundtrip.
        if !annotations.contains(where: { $0.isActive(at: seconds) }) {
            autoreleasepool {
                let ciInput = CIImage(cvPixelBuffer: sourceBuffer)
                let scaleX = outputSize.width / max(1, ciInput.extent.width)
                let scaleY = outputSize.height / max(1, ciInput.extent.height)
                let scaled = (abs(scaleX - 1) < 0.0001 && abs(scaleY - 1) < 0.0001)
                    ? ciInput
                    : ciInput.transformed(by: CGAffineTransform(scaleX: scaleX, y: scaleY))
                imageContext.render(scaled, to: buffer, bounds: CGRect(origin: .zero, size: outputSize),
                                    colorSpace: colorSpace)
            }
            return buffer
        }

        let rendered: CGImage = try autoreleasepool {
            let image = imageContext.createCGImage(CIImage(cvPixelBuffer: sourceBuffer),
                                                   from: CGRect(origin: .zero, size: sourceSize),
                                                   format: .RGBA8, colorSpace: colorSpace)
            guard let image else { throw RecordingError.failed("A video frame could not be decoded.") }
            return try VideoFrameRenderer.render(image: image, at: seconds,
                                                 prepared: annotations, context: drawingContext)
        }

        CVPixelBufferLockBaseAddress(buffer, [])
        defer { CVPixelBufferUnlockBaseAddress(buffer, []) }
        guard let context = CGContext(data: CVPixelBufferGetBaseAddress(buffer),
            width: Int(outputSize.width), height: Int(outputSize.height), bitsPerComponent: 8,
            bytesPerRow: CVPixelBufferGetBytesPerRow(buffer), space: colorSpace,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue
                | CGBitmapInfo.byteOrder32Little.rawValue) else {
            throw RecordingError.failed("An encoded frame could not be allocated.")
        }
        context.interpolationQuality = .high
        context.draw(rendered, in: CGRect(origin: .zero, size: outputSize))
        return buffer
    }
}
