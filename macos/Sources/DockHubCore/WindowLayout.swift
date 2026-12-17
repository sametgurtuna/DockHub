import Foundation

/// Ekranda bir dikdortgen (Mac'te nokta, sol ust kokenli: y asagi). Windows karsiligi: Core/WindowLayout.cs Box.
public struct WindowBox: Equatable, Sendable {
    public var x, y, width, height: Int

    public init(_ x: Int, _ y: Int, _ width: Int, _ height: Int) {
        self.x = x; self.y = y; self.width = width; self.height = height
    }

    public var right: Int { x + width }
    public var bottom: Int { y + height }
    public var isEmpty: Bool { width <= 0 || height <= 0 }
    public func contains(_ px: Int, _ py: Int) -> Bool { px >= x && px < right && py >= y && py < bottom }

    public static func fromEdges(_ left: Int, _ top: Int, _ right: Int, _ bottom: Int) -> WindowBox {
        WindowBox(left, top, right - left, bottom - top)
    }

    /// Asagi yukari ayni yer (uygulamalar kendi boyutlarini yuvarlar).
    public func near(_ other: WindowBox, tolerance: Int = 12) -> Bool {
        abs(x - other.x) <= tolerance && abs(y - other.y) <= tolerance &&
            abs(right - other.right) <= tolerance && abs(bottom - other.bottom) <= tolerance
    }
}

/// Bir pencere kisayolunun ondeki pencereye yaptigi.
public enum SnapAction: String, CaseIterable, Sendable {
    case left, right, maximize, center, topLeft, topRight, bottomLeft, bottomRight, toggleMaximize, nextDisplay, previousDisplay
}

/// Ekranin esit parcalari (sahnelerdeki ucte birler icin).
public enum ZoneLayout: Sendable {
    case halves, thirds, quarters, wide
}

/// Pencerelerin gittigi yerler: kisayol hedefleri. Saf aritmetik. Windows karsiligi: Core/WindowLayout.cs.
public enum WindowLayout {
    /// Sol ve sag tekrar basildikca: yarim, ucte bir, ucte iki.
    public static let sideSteps: [Double] = [1 / 2.0, 1 / 3.0, 2 / 3.0]

    /// Ortalanan pencerenin calisma alanindan payi.
    public static let centerWidth = 0.6, centerHeight = 0.75

    /// C#'in (int)Math.Round'u: yarimlar cifte yuvarlanir.
    static func round(_ value: Double) -> Int { Int(value.rounded(.toNearestOrEven)) }

    /// `action`in calisma alanindaki yeri. `step` ayni yan kisayolun arka arkaya kacinci basilisi (0 ilki).
    public static func target(_ action: SnapAction, _ work: WindowBox, step: Int = 0) -> WindowBox {
        let halfW = work.width / 2, halfH = work.height / 2
        switch action {
        case .left, .right:
            let width = round(Double(work.width) * sideSteps[abs(step) % sideSteps.count])
            let x = action == .left ? work.x : work.right - width
            return WindowBox(x, work.y, width, work.height)
        case .topLeft: return WindowBox(work.x, work.y, halfW, halfH)
        case .topRight: return WindowBox(work.right - (work.width - halfW), work.y, work.width - halfW, halfH)
        case .bottomLeft: return WindowBox(work.x, work.y + halfH, halfW, work.height - halfH)
        case .bottomRight: return WindowBox(work.x + halfW, work.y + halfH, work.width - halfW, work.height - halfH)
        case .center:
            let w = round(Double(work.width) * centerWidth), h = round(Double(work.height) * centerHeight)
            return WindowBox(work.x + (work.width - w) / 2, work.y + (work.height - h) / 2, w, h)
        default:
            return work
        }
    }

    /// Baska bir ekranda ayni yer: konum ve boyut calisma alanindaki paylarini korur.
    public static func moveToWork(_ window: WindowBox, from: WindowBox, to: WindowBox) -> WindowBox {
        if from.isEmpty || to.isEmpty { return window }
        let sx = Double(to.width) / Double(from.width), sy = Double(to.height) / Double(from.height)
        let w = min(to.width, round(Double(window.width) * sx))
        let h = min(to.height, round(Double(window.height) * sy))
        var x = to.x + round(Double(window.x - from.x) * sx)
        var y = to.y + round(Double(window.y - from.y) * sy)
        x = min(max(x, to.x), to.right - w)
        y = min(max(y, to.y), to.bottom - h)
        return WindowBox(x, y, w, h)
    }

    /// Bir duzenin parcalari, soldan saga ve yukaridan asagi.
    public static func zones(_ layout: ZoneLayout, _ work: WindowBox) -> [WindowBox] {
        switch layout {
        case .thirds: return columns(work, [1, 1, 1])
        case .quarters: return [target(.topLeft, work), target(.topRight, work), target(.bottomLeft, work), target(.bottomRight, work)]
        case .wide: return columns(work, [1, 2, 1])
        case .halves: return columns(work, [1, 1])
        }
    }

    private static func columns(_ work: WindowBox, _ weights: [Int]) -> [WindowBox] {
        let total = weights.reduce(0, +)
        var boxes: [WindowBox] = []
        var x = work.x, used = 0
        for (i, weight) in weights.enumerated() {
            used += weight
            let right = i == weights.count - 1 ? work.right : work.x + round(Double(work.width) * Double(used) / Double(total))
            boxes.append(.fromEdges(x, work.y, right, work.bottom))
            x = right
        }
        return boxes
    }
}
