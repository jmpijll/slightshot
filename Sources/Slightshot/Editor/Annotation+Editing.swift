import AppKit

extension Annotation {
    /// Tight visual bounds used for selection outlines and hit-testing.
    var selectionBounds: CGRect {
        switch shape {
        case .stroke(let points):
            guard var box = points.first.map({ CGRect(origin: $0, size: .zero) }) else { return .zero }
            for point in points { box = box.union(CGRect(origin: point, size: .zero)) }
            let pad = max(lineWidth / 2, 4)
            return box.insetBy(dx: -pad, dy: -pad)
        case .line(let a, let b), .arrow(let a, let b):
            let pad = max(lineWidth / 2, 6)
            return CGRect(corner: a, corner: b).insetBy(dx: -pad, dy: -pad)
        case .rectangle(let rect), .ellipse(let rect), .spotlight(let rect),
             .blur(let rect), .pixelate(let rect):
            return rect
        case .text(let string, let origin, let wrapWidth):
            let size = TextLayout(Self.attributedString(string, color: .white, size: fontSize),
                                  wrapWidth: wrapWidth).size
            return CGRect(x: origin.x, y: origin.y,
                          width: max(12, size.width * effectiveTextScale),
                          height: max(12, size.height * effectiveTextScale))
        case .step(let number, let center):
            return Self.stepBounds(number: number, center: center, scale: effectiveStepScale)
        }
    }

    var isResizable: Bool {
        switch shape {
        case .rectangle, .ellipse, .spotlight, .blur, .pixelate: true
        default: false
        }
    }

    func hitTest(_ point: CGPoint, tolerance: CGFloat = 8) -> Bool {
        let tol = max(tolerance, lineWidth / 2 + 4)
        switch shape {
        case .stroke(let points):
            guard let first = points.first else { return false }
            if points.count == 1 { return first.distance(to: point) <= tol }
            return zip(points, points.dropFirst()).contains { Self.distance(from: point, toSegment: ($0, $1)) <= tol }
        case .line(let a, let b), .arrow(let a, let b):
            return Self.distance(from: point, toSegment: (a, b)) <= tol
        case .rectangle(let rect):
            return hitTestRectStroke(point, rect: rect, tolerance: tol)
        case .ellipse(let rect):
            return hitTestEllipseStroke(point, rect: rect, tolerance: tol)
        case .spotlight(let rect), .blur(let rect), .pixelate(let rect):
            return rect.insetBy(dx: -4, dy: -4).contains(point)
        case .text:
            return selectionBounds.insetBy(dx: -4, dy: -4).contains(point)
        case .step(let number, let center):
            let bounds = Self.stepBounds(number: number, center: center, scale: effectiveStepScale)
            return center.distance(to: point) <= bounds.width / 2 + 4
        }
    }

    mutating func translate(by delta: CGSize) {
        let dx = delta.width, dy = delta.height
        switch shape {
        case .stroke(let points):
            shape = .stroke(points: points.map { CGPoint(x: $0.x + dx, y: $0.y + dy) })
        case .line(let a, let b):
            shape = .line(from: CGPoint(x: a.x + dx, y: a.y + dy), to: CGPoint(x: b.x + dx, y: b.y + dy))
        case .arrow(let a, let b):
            shape = .arrow(from: CGPoint(x: a.x + dx, y: a.y + dy), to: CGPoint(x: b.x + dx, y: b.y + dy))
        case .rectangle(let rect):
            shape = .rectangle(rect.offsetBy(dx: dx, dy: dy))
        case .ellipse(let rect):
            shape = .ellipse(rect.offsetBy(dx: dx, dy: dy))
        case .spotlight(let rect):
            shape = .spotlight(rect.offsetBy(dx: dx, dy: dy))
        case .blur(let rect):
            shape = .blur(rect.offsetBy(dx: dx, dy: dy))
        case .pixelate(let rect):
            shape = .pixelate(rect.offsetBy(dx: dx, dy: dy))
        case .text(let string, let origin, let wrapWidth):
            shape = .text(string, origin: CGPoint(x: origin.x + dx, y: origin.y + dy), wrapWidth: wrapWidth)
        case .step(let number, let center):
            shape = .step(number: number, center: CGPoint(x: center.x + dx, y: center.y + dy))
        }
    }

    mutating func resize(handle: SelectionHandle, to point: CGPoint, within bounds: CGRect) {
        switch shape {
        case .rectangle(let rect):
            shape = .rectangle(handle.resized(rect, to: point).clamped(to: bounds))
        case .ellipse(let rect):
            shape = .ellipse(handle.resized(rect, to: point).clamped(to: bounds))
        case .spotlight(let rect):
            shape = .spotlight(handle.resized(rect, to: point).clamped(to: bounds))
        case .blur(let rect):
            shape = .blur(handle.resized(rect, to: point).clamped(to: bounds))
        case .pixelate(let rect):
            shape = .pixelate(handle.resized(rect, to: point).clamped(to: bounds))
        default:
            break
        }
    }

    private func hitTestRectStroke(_ point: CGPoint, rect: CGRect, tolerance: CGFloat) -> Bool {
        let outer = rect.insetBy(dx: -tolerance, dy: -tolerance)
        guard outer.contains(point) else { return false }
        let inner = rect.insetBy(dx: tolerance, dy: tolerance)
        return inner.isNull || inner.isEmpty || !inner.contains(point)
    }

    private func hitTestEllipseStroke(_ point: CGPoint, rect: CGRect, tolerance: CGFloat) -> Bool {
        guard rect.insetBy(dx: -tolerance, dy: -tolerance).contains(point) else { return false }
        let rx = max(1, rect.width / 2), ry = max(1, rect.height / 2)
        if rx <= tolerance || ry <= tolerance { return true }
        let dx = point.x - rect.midX, dy = point.y - rect.midY
        let outerNorm = (dx * dx) / ((rx + tolerance) * (rx + tolerance))
            + (dy * dy) / ((ry + tolerance) * (ry + tolerance))
        let innerRx = max(1, rx - tolerance), innerRy = max(1, ry - tolerance)
        let innerNorm = (dx * dx) / (innerRx * innerRx) + (dy * dy) / (innerRy * innerRy)
        return outerNorm <= 1 && innerNorm >= 1
    }

    private static func distance(from point: CGPoint, toSegment segment: (CGPoint, CGPoint)) -> CGFloat {
        let (a, b) = segment
        let dx = b.x - a.x, dy = b.y - a.y
        let lengthSquared = dx * dx + dy * dy
        guard lengthSquared > 0 else { return point.distance(to: a) }
        let t = min(1, max(0, ((point.x - a.x) * dx + (point.y - a.y) * dy) / lengthSquared))
        return point.distance(to: CGPoint(x: a.x + t * dx, y: a.y + t * dy))
    }
}
