import CoreGraphics
import CoreML
import Dispatch
import Vision

/// On-device text recognition using Apple Vision with zero network or external dependencies.
nonisolated enum OCRService {
    /// Runs synchronous Vision inference on a GCD worker thread so it never
    /// blocks Swift Concurrency's cooperative thread pool.
    static func recognizeText(in image: CGImage) async throws -> String {
        try Task.checkCancellation()
        return try await withCheckedThrowingContinuation { continuation in
            DispatchQueue.global(qos: .userInitiated).async {
                do {
                    let result = try runOnWorkerThread(image: image)
                    continuation.resume(returning: result)
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    private static func runOnWorkerThread(image: CGImage) throws -> String {
        if supportsNeuralEngine() {
            if let text = try? performRecognition(in: image, level: .accurate, forceCPU: false) {
                return text
            }
        }
        do {
            return try performRecognition(in: image, level: .accurate, forceCPU: true)
        } catch {
            return try performRecognition(in: image, level: .fast, forceCPU: true)
        }
    }

    private static func supportsNeuralEngine() -> Bool {
        let probe = VNRecognizeTextRequest()
        guard let stages = try? probe.supportedComputeStageDevices,
              let devices = stages[.main] else { return false }
        return devices.contains {
            if case .neuralEngine = $0 { return true }
            return false
        }
    }

    private static func performRecognition(
        in image: CGImage,
        level: VNRequestTextRecognitionLevel,
        forceCPU: Bool
    ) throws -> String {
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = level
        request.usesLanguageCorrection = true
        if forceCPU,
           let stages = try? request.supportedComputeStageDevices,
           let devices = stages[.main],
           let cpu = devices.first(where: {
               if case .cpu = $0 { return true }
               return false
           }) {
            request.setComputeDevice(cpu, for: .main)
        }

        let handler = VNImageRequestHandler(cgImage: image, options: [:])
        try handler.perform([request])

        let lines = (request.results ?? []).compactMap { observation in
            observation.topCandidates(1).first?.string
        }
        return lines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
