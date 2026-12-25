import AppKit

/// One drawn mark in top-left canvas coordinates: display points for screenshots
/// and source pixels for video. The renderer supplies the image scale so the
/// same `draw()` renders both the preview and the exported image.
struct Annotation: Identifiable {
    enum Shape {
        case stroke(points: [CGPoint])   // pen and marker
        case line(from: CGPoint, to: CGPoint)
        case arrow(from: CGPoint, to: CGPoint)
        case rectangle(CGRect)
        case ellipse(CGRect)
        case spotlight(CGRect)
        /// `origin` is the first glyph's top-left corner. Lines wrap at `wrapWidth`
        /// in typed units, the same container width the text box had.
        case text(String, origin: CGPoint, wrapWidth: CGFloat? = nil)
        case blur(CGRect)
        case pixelate(CGRect)
        case step(number: Int, center: CGPoint)
    }

    let id = UUID()
    var shape: Shape
    var color: NSColor
    var lineWidth: CGFloat
    var alpha: CGFloat = 1
    var fontSize: CGFloat = 18
    /// Video stores source pixels, while privacy strength is chosen in the
    /// displayed canvas. Keep the creation scale with the mark across resizing.
    var rasterScale: CGFloat = 1
    var stepScale: CGFloat = 1
    /// Line breaks do not scale in proportion to the font size, so text keeps
    /// the font size and wrap width it was typed at; this maps that layout into
    /// canvas units, such as video source pixels.
    var textScale: CGFloat = 1

    var effectiveRasterScale: CGFloat {
        rasterScale.isFinite && rasterScale > 0 ? rasterScale : 1
    }

    var effectiveStepScale: CGFloat {
        stepScale.isFinite && stepScale > 0 ? stepScale : 1
    }

    var effectiveTextScale: CGFloat {
        textScale.isFinite && textScale > 0 ? textScale : 1
    }

    static func nextStepNumber(in annotations: [Annotation]) -> Int {
        let numbers = annotations.compactMap { annotation -> Int? in
            if case .step(let number, _) = annotation.shape { return number }
            return nil
        }
        return (numbers.max() ?? 0) + 1
    }

    /// Stamp sizing is independent of the pen thickness and text font settings.
    static func stepBounds(number: Int, center: CGPoint, scale: CGFloat) -> CGRect {
        let diameter = max(32, 16 + CGFloat(String(number).count) * 12) * scale
        return CGRect(x: center.x - diameter / 2, y: center.y - diameter / 2,
                      width: diameter, height: diameter)
    }

    var rasterEffect: (effect: RasterEffect, rect: CGRect)? {
        switch shape {
        case .blur(let rect): (.blur, rect)
        case .pixelate(let rect): (.pixelate, rect)
        default: nil
        }
    }

    // MARK: - Drawing

    func draw() {
        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }

        let stroke = color.withAlphaComponent(color.alphaComponent * alpha)
        stroke.setStroke()
        stroke.setFill()

        switch shape {
        case .stroke(let points):
            guard points.count > 1 else {
                // A single tap still leaves a dot.
                if let p = points.first {
                    let r = lineWidth / 2
                    NSBezierPath(ovalIn: CGRect(x: p.x - r, y: p.y - r, width: lineWidth, height: lineWidth)).fill()
                }
                return
            }
            let path = Self.smoothPath(through: points)
            path.lineWidth = lineWidth
            path.lineCapStyle = .round
            path.lineJoinStyle = .round
            path.stroke()

        case .line(let a, let b):
            let path = NSBezierPath()
            path.move(to: a)
            path.line(to: b)
            path.lineWidth = lineWidth
            path.lineCapStyle = .round
            path.stroke()

        case .arrow(let a, let b):
            drawArrow(from: a, to: b)

        case .rectangle(let rect):
            let inset = Self.safeInset(rect, by: lineWidth / 2)
            let path = NSBezierPath(rect: inset)
            path.lineWidth = lineWidth
            path.lineJoinStyle = .miter
            path.stroke()

        case .ellipse(let rect):
            let inset = Self.safeInset(rect, by: lineWidth / 2)
            let path = NSBezierPath(ovalIn: inset)
            path.lineWidth = lineWidth
            path.stroke()

        case .spotlight(let rect):
            drawSpotlight(rect)

        case .text(let string, let origin, let wrapWidth):
            guard !string.isEmpty else { return }
            let transform = NSAffineTransform()
            transform.translateX(by: origin.x, yBy: origin.y)
            transform.scale(by: effectiveTextScale)
            transform.concat()
            TextLayout(Self.attributedString(string, color: stroke, size: fontSize), wrapWidth: wrapWidth)
                .draw(at: .zero)
        case .step(let number, let center):
            drawStep(number: number, center: center, fill: stroke)
        case .blur, .pixelate:
            break // Raster effects are composited by Renderer, in annotation order.
        }
    }

    private static func safeInset(_ rect: CGRect, by amount: CGFloat) -> CGRect {
        let dx = min(amount, rect.width / 2)
        let dy = min(amount, rect.height / 2)
        return rect.insetBy(dx: dx, dy: dy)
    }

    private func drawSpotlight(_ rect: CGRect) {
        let outer = CGRect(x: -50_000, y: -50_000, width: 100_000, height: 100_000)
        let veil = NSBezierPath(rect: outer)
        let radius = min(4, rect.width / 4, rect.height / 4)
        let focus = NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
        veil.append(focus)
        veil.windingRule = .evenOdd
        NSColor.black.withAlphaComponent(0.55).setFill()
        veil.fill()
        NSColor.white.withAlphaComponent(0.85).setStroke()
        focus.lineWidth = 1.5
        focus.stroke()
    }

    private func drawStep(number: Int, center: CGPoint, fill: NSColor) {
        let scale = effectiveStepScale
        let bounds = Self.stepBounds(number: number, center: center, scale: scale)
        let circle = NSBezierPath(ovalIn: bounds.insetBy(dx: 0.75 * scale, dy: 0.75 * scale))
        fill.setFill()
        circle.fill()
        NSColor.white.setStroke()
        circle.lineWidth = 1.5 * scale
        circle.stroke()
        let rgb = fill.usingColorSpace(.sRGB) ?? .black
        let brightness = 0.2126 * rgb.redComponent + 0.7152 * rgb.greenComponent + 0.0722 * rgb.blueComponent
        let text = NSAttributedString(string: String(number), attributes: [
            .font: NSFont.monospacedDigitSystemFont(ofSize: 18 * scale, weight: .semibold),
            .foregroundColor: brightness > 0.6 ? NSColor.black : NSColor.white,
        ])
        let size = text.size()
        text.draw(at: CGPoint(x: center.x - size.width / 2, y: center.y - size.height / 2))
    }

    private func drawArrow(from a: CGPoint, to b: CGPoint) {
        let length = a.distance(to: b)
        guard length > 0.5 else { return }

        // Head scales with stroke weight but is capped so short arrows stay sane.
        let headLength = min(max(lineWidth * 4.5, 10), length)
        let headWidth = headLength * 0.62
        let angle = atan2(b.y - a.y, b.x - a.x)
        let base = CGPoint(x: b.x - cos(angle) * headLength, y: b.y - sin(angle) * headLength)
        let normal = CGPoint(x: -sin(angle), y: cos(angle))

        let shaft = NSBezierPath()
        shaft.move(to: a)
        // Stop the shaft inside the head so the tip stays crisp.
        shaft.line(to: CGPoint(x: b.x - cos(angle) * headLength * 0.75,
                               y: b.y - sin(angle) * headLength * 0.75))
        shaft.lineWidth = lineWidth
        shaft.lineCapStyle = .round
        shaft.stroke()

        let head = NSBezierPath()
        head.move(to: b)
        head.line(to: CGPoint(x: base.x + normal.x * headWidth / 2, y: base.y + normal.y * headWidth / 2))
        head.line(to: CGPoint(x: base.x - normal.x * headWidth / 2, y: base.y - normal.y * headWidth / 2))
        head.close()
        head.fill()
    }

    /// Catmull-Rom smoothing so freehand strokes don't look like polylines.
    private static func smoothPath(through points: [CGPoint]) -> NSBezierPath {
        let path = NSBezierPath()
        guard let first = points.first else { return path }
        path.move(to: first)
        guard points.count > 2 else {
            for p in points.dropFirst() { path.line(to: p) }
            return path
        }
        for i in 0..<(points.count - 1) {
            let p0 = points[max(i - 1, 0)]
            let p1 = points[i]
            let p2 = points[i + 1]
            let p3 = points[min(i + 2, points.count - 1)]
            let c1 = CGPoint(x: p1.x + (p2.x - p0.x) / 6, y: p1.y + (p2.y - p0.y) / 6)
            let c2 = CGPoint(x: p2.x - (p3.x - p1.x) / 6, y: p2.y - (p3.y - p1.y) / 6)
            path.curve(to: p2, controlPoint1: c1, controlPoint2: c2)
        }
        return path
    }

    static func attributedString(_ string: String, color: NSColor, size: CGFloat) -> NSAttributedString {
        let shadow = NSShadow()
        shadow.shadowColor = NSColor.black.withAlphaComponent(0.55)
        shadow.shadowBlurRadius = 2
        shadow.shadowOffset = CGSize(width: 0, height: -1)
        return NSAttributedString(string: string, attributes: [
            .font: NSFont.systemFont(ofSize: size, weight: .semibold),
            .foregroundColor: color,
            .shadow: shadow,
        ])
    }

    /// TextEntryView and committed text share this container setup, so a note
    /// wraps and sits exactly where it was typed.
    static func textContainer(wrapWidth: CGFloat?) -> NSTextContainer {
        let container = NSTextContainer(size: NSSize(width: wrapWidth ?? .greatestFiniteMagnitude,
                                                     height: .greatestFiniteMagnitude))
        container.lineFragmentPadding = 0
        return container
    }

    /// Bounding box including stroke weight, used for dirty-rect invalidation.
    var dirtyBounds: CGRect {
        let pad = max(lineWidth * 5, 12)
        switch shape {
        case .stroke(let points):
            guard var box = points.first.map({ CGRect(origin: $0, size: .zero) }) else { return .zero }
            for p in points { box = box.union(CGRect(origin: p, size: .zero)) }
            return box.insetBy(dx: -pad, dy: -pad)
        case .line(let a, let b), .arrow(let a, let b):
            return CGRect(corner: a, corner: b).insetBy(dx: -pad, dy: -pad)
        case .rectangle(let r), .ellipse(let r), .blur(let r), .pixelate(let r):
            return r.insetBy(dx: -pad, dy: -pad)
        case .spotlight:
            return CGRect(x: -50_000, y: -50_000, width: 100_000, height: 100_000)
        case .text(let s, let origin, let wrapWidth):
            let size = TextLayout(Self.attributedString(s, color: .white, size: fontSize), wrapWidth: wrapWidth).size
            return CGRect(x: origin.x, y: origin.y, width: size.width * effectiveTextScale,
                          height: size.height * effectiveTextScale).insetBy(dx: -pad, dy: -pad)
        case .step(let number, let center):
            return Self.stepBounds(number: number, center: center, scale: effectiveStepScale)
                .insetBy(dx: -2 * effectiveStepScale, dy: -2 * effectiveStepScale)
        }
    }
}

/// The TextKit 1 stack TextEntryView uses, so committed text breaks lines the same way.
struct TextLayout {
    private let storage: NSTextStorage
    private let manager = NSLayoutManager()
    private let container: NSTextContainer

    init(_ string: NSAttributedString, wrapWidth: CGFloat?) {
        storage = NSTextStorage(attributedString: string)
        container = Annotation.textContainer(wrapWidth: wrapWidth)
        storage.addLayoutManager(manager)
        manager.addTextContainer(container)
        manager.ensureLayout(for: container)
    }

    var size: CGSize { manager.usedRect(for: container).size }

    /// Expects a flipped context, as the canvas, the renderer and the text box use.
    func draw(at origin: CGPoint) {
        manager.drawGlyphs(forGlyphRange: manager.glyphRange(for: container), at: origin)
    }
}
