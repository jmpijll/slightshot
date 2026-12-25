import AppKit

/// The annotation tools in toolbar order.
nonisolated enum Tool: String, CaseIterable, Identifiable, Sendable {
    case select, pen, line, arrow, rectangle, ellipse, spotlight, marker, text, blur, pixelate, step

    var id: String { rawValue }

    var icon: ProductIcon {
        switch self {
        case .select: .select
        case .pen: .pen
        case .line: .line
        case .arrow: .arrow
        case .rectangle: .rectangle
        case .ellipse: .ellipse
        case .spotlight: .spotlight
        case .marker: .marker
        case .text: .text
        case .blur: .blur
        case .pixelate: .pixelate
        case .step: .step
        }
    }

    var title: String {
        switch self {
        case .select: "Select"
        case .pen: "Pen"
        case .line: "Line"
        case .arrow: "Arrow"
        case .rectangle: "Rectangle"
        case .ellipse: "Ellipse"
        case .spotlight: "Spotlight"
        case .marker: "Marker"
        case .text: "Text"
        case .blur: "Blur"
        case .pixelate: "Pixelate"
        case .step: "Numbered steps"
        }
    }

    var shortcutKey: String {
        switch self {
        case .select: "V"
        case .pen: "P"
        case .line: "L"
        case .arrow: "A"
        case .rectangle: "R"
        case .ellipse: "O"
        case .spotlight: "H"
        case .marker: "M"
        case .text: "T"
        case .blur: "B"
        case .pixelate: "X"
        case .step: "N"
        }
    }

    var tooltip: String { "\(title)  \(shortcutKey)" }

    static func from(shortcutKey key: String) -> Tool? {
        switch key.lowercased() {
        case "v", "0": .select
        case "p", "1": .pen
        case "l", "2": .line
        case "a", "3": .arrow
        case "r", "4": .rectangle
        case "o", "5": .ellipse
        case "h", "6": .spotlight
        case "m", "7": .marker
        case "t", "8": .text
        case "b", "9": .blur
        case "x": .pixelate
        case "n": .step
        default: nil
        }
    }

    /// Marker strokes are translucent and much fatter, like a real highlighter.
    var widthMultiplier: CGFloat { self == .marker ? 6 : 1 }
    var strokeAlpha: CGFloat { self == .marker ? 0.35 : 1 }
    var usesColorAndWidth: Bool {
        self != .select && self != .blur && self != .pixelate && self != .spotlight
    }
}
