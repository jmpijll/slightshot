import AppKit
import CoreImage.CIFilterBuiltins
import Darwin

nonisolated enum RasterEffect: Sendable {
    case blur, pixelate
}

/// Processes only the requested pixels. Reusing the Core Image context avoids
/// rebuilding its GPU resources for every pointer update.
nonisolated enum RasterEffects {
    private static let sRGB = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
    private static let imageContext = CIContext(options: [.workingColorSpace: sRGB,
                                                         .cacheIntermediates: false])

    /// Call on a worker before interaction, so Core Image's context and first
    /// blur pipeline are prepared without making the initial pointer drag wait.
    static func prewarmBlur(scale: CGFloat) {
        guard scale.isFinite, scale > 0, Float(8 * scale).isFinite,
              let context = CGContext(data: nil, width: 32, height: 32, bitsPerComponent: 8,
                bytesPerRow: 32 * 4, space: sRGB,
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = context.data else { return }
        let bytes = data.bindMemory(to: UInt8.self, capacity: 32 * 32 * 4)
        for y in 0..<32 {
            for x in 0..<32 {
                let offset = (y * 32 + x) * 4
                let shade: UInt8 = (x / 4 + y / 4).isMultiple(of: 2) ? 25 : 230
                bytes[offset] = shade
                bytes[offset + 1] = shade
                bytes[offset + 2] = shade
                bytes[offset + 3] = 255
            }
        }
        guard let image = context.makeImage() else { return }
        _ = render(.blur, image: image, pixels: CGRect(x: 8, y: 8, width: 16, height: 16), scale: scale)
    }

    static func render(_ effect: RasterEffect, image: CGImage, pixels: CGRect, scale: CGFloat) -> CGImage? {
        let space = Renderer.outputColorSpace(for: image)
        switch effect {
        case .blur:
            let bounds = CGRect(x: 0, y: 0, width: image.width, height: image.height)
            let sampleRect = pixels.insetBy(dx: -24 * scale, dy: -24 * scale).integral.intersection(bounds)
            guard let sample = image.cropping(to: sampleRect) else { return nil }
            let filter = CIFilter.gaussianBlur()
            filter.inputImage = CIImage(cgImage: sample).clampedToExtent()
            filter.radius = Float(8 * scale)
            let outputRect = CGRect(x: pixels.minX - sampleRect.minX,
                                    y: sampleRect.maxY - pixels.maxY,
                                    width: pixels.width, height: pixels.height)
            guard let output = filter.outputImage else { return nil }
            return imageContext.createCGImage(output, from: outputRect, format: .RGBA8, colorSpace: space)
        case .pixelate:
            guard let crop = image.cropping(to: pixels) else { return nil }
            return pixelate(crop, blockSize: max(1, Int((12 * scale).rounded())), colorSpace: space)
        }
    }

    /// Vectorized SIMD block average + `memset_pattern4` row fill. Preserves exact
    /// averages for both full and partial edge blocks with no interpolated edges.
    private static func pixelate(_ image: CGImage, blockSize: Int, colorSpace: CGColorSpace) -> CGImage? {
        let width = image.width, height = image.height
        guard width > 0, height > 0,
              let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: width * 4, space: colorSpace,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let rawData = context.data else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        let bytes = rawData.bindMemory(to: UInt8.self, capacity: width * height * 4)
        let rowBytes = width * 4

        for top in stride(from: 0, to: height, by: blockSize) {
            let bottom = min(top + blockSize, height)
            for left in stride(from: 0, to: width, by: blockSize) {
                let right = min(left + blockSize, width)
                let blockWidth = right - left
                let count = UInt32((bottom - top) * blockWidth)
                var sum = SIMD4<UInt32>.zero

                for y in top..<bottom {
                    var offset = y * rowBytes + left * 4
                    for _ in 0..<blockWidth {
                        sum &+= SIMD4<UInt32>(UInt32(bytes[offset]), UInt32(bytes[offset + 1]),
                                              UInt32(bytes[offset + 2]), UInt32(bytes[offset + 3]))
                        offset += 4
                    }
                }

                let half = count / 2
                let red = UInt32((sum[0] + half) / count)
                let green = UInt32((sum[1] + half) / count)
                let blue = UInt32((sum[2] + half) / count)
                let alpha = UInt32((sum[3] + half) / count)
                var pattern: UInt32 = (red | (green << 8) | (blue << 16) | (alpha << 24)).littleEndian
                let fillBytes = blockWidth * 4
                withUnsafePointer(to: &pattern) { patternPtr in
                    for y in top..<bottom {
                        memset_pattern4(bytes.advanced(by: y * rowBytes + left * 4), patternPtr, fillBytes)
                    }
                }
            }
        }
        return context.makeImage()
    }
}
