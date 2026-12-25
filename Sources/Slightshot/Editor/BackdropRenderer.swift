import CoreGraphics
import Foundation

/// Renders a polished presentation backdrop behind a screenshot: proportional
/// padding, rounded corners, soft drop shadow, and a subtle gradient canvas.
nonisolated enum BackdropRenderer {
    static func apply(to image: CGImage, scale: CGFloat = 1) -> CGImage? {
        let effectiveScale = scale.isFinite && scale > 0 ? scale : 1
        let width = CGFloat(image.width)
        let height = CGFloat(image.height)
        guard width >= 1, height >= 1 else { return nil }

        let minLogicalSide = min(width, height) / effectiveScale
        let padding = max(24, min(64, (minLogicalSide * 0.08).rounded())) * effectiveScale
        let cornerRadius = min(12 * effectiveScale, min(width, height) / 4)
        let totalWidth = Int((width + padding * 2).rounded())
        let totalHeight = Int((height + padding * 2).rounded())
        let space = Renderer.outputColorSpace(for: image)

        guard let context = CGContext(
            data: nil, width: totalWidth, height: totalHeight,
            bitsPerComponent: 8, bytesPerRow: 0, space: space,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else { return nil }

        let canvasRect = CGRect(x: 0, y: 0, width: totalWidth, height: totalHeight)
        drawGradient(in: context, rect: canvasRect, space: space)

        let imageRect = CGRect(x: padding, y: padding, width: width, height: height)
        let clipPath = CGPath(roundedRect: imageRect, cornerWidth: cornerRadius,
                              cornerHeight: cornerRadius, transform: nil)

        // Drop shadow under the rounded screenshot card.
        context.saveGState()
        context.setShadow(offset: CGSize(width: 0, height: -8 * effectiveScale),
                          blur: 24 * effectiveScale,
                          color: CGColor(gray: 0, alpha: 0.38))
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.addPath(clipPath)
        context.fillPath()
        context.restoreGState()

        // Clipped screenshot.
        context.saveGState()
        context.addPath(clipPath)
        context.clip()
        context.interpolationQuality = .high
        context.draw(image, in: imageRect)
        context.restoreGState()

        // Crisp 1px inner highlight ring so dark screenshots stay separated from the gradient.
        context.saveGState()
        context.addPath(clipPath)
        context.setStrokeColor(CGColor(gray: 1, alpha: 0.22))
        context.setLineWidth(effectiveScale)
        context.strokePath()
        context.restoreGState()

        return context.makeImage()
    }

    private static func drawGradient(in context: CGContext, rect: CGRect, space: CGColorSpace) {
        let colors = [
            CGColor(srgbRed: 0.24, green: 0.30, blue: 0.68, alpha: 1),
            CGColor(srgbRed: 0.45, green: 0.29, blue: 0.69, alpha: 1),
            CGColor(srgbRed: 0.16, green: 0.56, blue: 0.66, alpha: 1),
        ] as CFArray
        let locations: [CGFloat] = [0, 0.52, 1]
        if let gradient = CGGradient(colorsSpace: space, colors: colors, locations: locations) {
            context.drawLinearGradient(
                gradient,
                start: CGPoint(x: rect.minX, y: rect.maxY),
                end: CGPoint(x: rect.maxX, y: rect.minY),
                options: [.drawsBeforeStartLocation, .drawsAfterEndLocation]
            )
        }
    }
}
