import Foundation

/// Masaustu widget'inin boyutu. natural: dock'taki gibi (1.5 oncesi ayarlar).
/// Windows karsiligi: Core/DesktopCells.cs (ayni testler DesktopLayoutTests.swift).
public enum DesktopSize: String, CaseIterable, Sendable {
    case natural, small, medium, large
}

/// Hucre izgarasinda masaustu boyutlari, macOS widget'lari gibi: kucuk 2x2, orta 4x2, buyuk 4x4 hucre.
/// Her boyut 16 noktalik izgaranin katidir; boyutlu widget'lar birbiriyle hizalanir.
public enum DesktopCells {
    public static let cell: Double = 72
    public static let gap: Double = DesktopLayout.grid
    /// Dock boyutundaki bir widget'in kucuk ya da orta karti doldurmak icin en cok buyutulmesi.
    public static let maxScale: Double = 2.2

    /// Buyuk boyutta panelini gosteren widget'lar (Windows'ta `HasLargeView`).
    public static let largeWidgets: Set<String> = ["calendar", "pet", "sports", "drawing", "stocks", "crypto", "news", "sky",
                                                   "weather", "habits", "meetings", "todo"]

    public static func size(of size: DesktopSize) -> (width: Double, height: Double) {
        switch size {
        case .small: (span(2), span(2))
        case .medium: (span(4), span(2))
        case .large: (span(4), span(4))
        case .natural: (.nan, .nan)
        }
    }

    private static func span(_ cells: Int) -> Double { Double(cells) * cell + Double(cells - 1) * gap }

    /// Kose surukleme bu genislik ve yukseklige geldiginde en yakin boyut; buyuk yalnizca sunuluyorsa.
    public static func nearest(width: Double, height: Double, largeOffered: Bool) -> DesktopSize {
        let sizes: [DesktopSize] = largeOffered ? [.small, .medium, .large] : [.small, .medium]
        return sizes.min { a, b in distance(a, width, height) < distance(b, width, height) } ?? .small
    }

    private static func distance(_ size: DesktopSize, _ width: Double, _ height: Double) -> Double {
        let (w, h) = self.size(of: size)
        return (w - width) * (w - width) + (h - height) * (h - height)
    }

    public static func parse(_ value: String?) -> DesktopSize {
        switch value?.lowercased() {
        case "small": .small
        case "medium": .medium
        case "large": .large
        default: .natural
        }
    }

    public static func format(_ size: DesktopSize) -> String? { size == .natural ? nil : size.rawValue }

    /// Bu boyuttaki icerigi alana sigdiran olcek: sigdigi kadar buyuk, en cok `maxScale`, alandan buyukse kucultulur.
    public static func fit(contentWidth: Double, contentHeight: Double, areaWidth: Double, areaHeight: Double,
                           maxScale: Double = maxScale) -> Double {
        guard contentWidth > 0, contentHeight > 0, areaWidth > 0, areaHeight > 0 else { return 1 }
        return min(maxScale, min(areaWidth / contentWidth, areaHeight / contentHeight))
    }
}

/// Bir dikdortgen: sol ust kose ve boyut (ekranin calisma alaninin sol ust kosesine gore, y asagi).
public struct DesktopRect: Equatable, Sendable {
    public var x, y, width, height: Double
    public init(_ x: Double, _ y: Double, _ width: Double, _ height: Double) {
        self.x = x; self.y = y; self.width = width; self.height = height
    }
}

/// Bir kartin hizalandigi yer (`DesktopLayout.align`): yeni kose ve cizilecek kilavuz cizgileri.
public struct DesktopAlignment: Equatable, Sendable {
    public var x, y: Double
    public var guideX, guideY: Double?
}

/// Widget'larin masaustunde nereye gittigi: her yere (1.5.1'den beri izgara yok), yaklasinca digerleriyle hizali,
/// hicbir zaman baska bir widget'in ya da simgenin ustunde degil; yenisi icin ilk bos yer.
/// Windows karsiligi: Core/DesktopLayout.cs.
public enum DesktopLayout {
    /// Bos yer aramanin adimi ve kartlar arasindaki bosluk.
    public static let grid: Double = 16
    /// Bir kenarin digeriyle hizalanmasi icin ne kadar yaklasmasi gerektigi.
    public static let snapDistance: Double = 6
    /// Calisma alaninin kenarlarinda bos birakilan pay.
    public static let margin: Double = 24

    public static func snap(_ value: Double) -> Double { (value / grid).rounded() * grid }

    /// Kartin sol ust kosesi, kart (sigdigi kadar) alanin icinde kalacak sekilde.
    public static func clamp(x: Double, y: Double, width: Double, height: Double, areaWidth: Double, areaHeight: Double) -> (x: Double, y: Double) {
        (max(0, min(x, areaWidth - width)), max(0, min(y, areaHeight - height)))
    }

    /// Bu boyuttaki bir widget icin ilk bos yer: sag ust koseden sutun sutun asagi, macOS'taki gibi; her sutun widget
    /// kadar genis. Hic bos yer yoksa sag ust kose.
    public static func firstFree(width: Double, height: Double, areaWidth: Double, areaHeight: Double,
                                 taken: [DesktopRect]) -> (x: Double, y: Double) {
        var x = snap(areaWidth - margin - width)
        while x >= margin - 0.01 {
            var y = margin
            while y + height <= areaHeight - margin + 0.01 {
                let free = taken.allSatisfy { t in
                    x + width + grid / 2 <= t.x || t.x + t.width + grid / 2 <= x || y + height + grid / 2 <= t.y || t.y + t.height + grid / 2 <= y
                }
                if free { return (x, y) }
                y += grid
            }
            x -= snap(width + grid)
        }
        return (max(0, snap(areaWidth - margin - width)), margin)
    }

    /// Birakilan yere en yakin bos yer: yolda bir sey yoksa birakilan yerin kendisi, yoksa en yakin bos izgara noktasi;
    /// bos yer hic yoksa birakilan yer.
    public static func nearestFree(x: Double, y: Double, width: Double, height: Double, areaWidth: Double, areaHeight: Double,
                                   taken: [DesktopRect]) -> (x: Double, y: Double) {
        func free(_ cx: Double, _ cy: Double) -> Bool {
            taken.allSatisfy { t in cx + width <= t.x || t.x + t.width <= cx || cy + height <= t.y || t.y + t.height <= cy }
        }
        if free(x, y) { return (x, y) }
        var best: (x: Double, y: Double)?
        var bestDistance = Double.greatestFiniteMagnitude
        var cy: Double = 0
        while cy + height <= areaHeight + 0.01 {
            var cx: Double = 0
            while cx + width <= areaWidth + 0.01 {
                let d = (cx - x) * (cx - x) + (cy - y) * (cy - y)
                if d < bestDistance, free(cx, cy) {
                    best = (cx, cy)
                    bestDistance = d
                }
                cx += grid
            }
            cy += grid
        }
        return best ?? (x, y)
    }

    /// Suruklenen karti digerleriyle ve alanin ortasiyla hizalar: `snapDistance` icine gelen bir kenar (ya da orta)
    /// digerinin kenarina (ya da ortasina) gider.
    public static func align(x: Double, y: Double, width: Double, height: Double, areaWidth: Double, areaHeight: Double,
                             others: [DesktopRect]) -> DesktopAlignment {
        var xs = [areaWidth / 2]
        var ys = [areaHeight / 2]
        for o in others {
            xs += [o.x, o.x + o.width, o.x + o.width / 2]
            ys += [o.y, o.y + o.height, o.y + o.height / 2]
        }
        let (nx, gx) = closest(x, width, xs)
        let (ny, gy) = closest(y, height, ys)
        return DesktopAlignment(x: nx, y: ny, guideX: gx, guideY: gy)
    }

    private static func closest(_ start: Double, _ size: Double, _ lines: [Double]) -> (Double, Double?) {
        var best = snapDistance + 0.001
        var result: (Double, Double?) = (start, nil)
        for line in lines {
            for offset in [0, size, size / 2] {
                let distance = abs(start + offset - line)
                if distance >= best { continue }
                best = distance
                result = (line - offset, line)
            }
        }
        return result
    }

    /// Klavyeyle bir adim: 1 nokta, Shift ile 10; alanin icinde kalir.
    public static func nudge(x: Double, y: Double, dx: Int, dy: Int, large: Bool, width: Double, height: Double,
                             areaWidth: Double, areaHeight: Double) -> (x: Double, y: Double) {
        let step: Double = large ? 10 : 1
        return clamp(x: x + Double(dx) * step, y: y + Double(dy) * step, width: width, height: height,
                     areaWidth: areaWidth, areaHeight: areaHeight)
    }
}

/// Masaustu yiginlari: ayni karta birakilan widget'lar orada sirayla gorunur. Akilli yigin o an onemli olani one
/// getirir (sabah takvim, takip edilen mac surerken skorlar, aksam ay). Kurallar basit ve yereldir.
/// Windows karsiligi: Core/StackRules.cs.
public enum StackRules {
    /// Elle cevirmek bu kadar sure gecerli; sonra akilli yigin yeniden doner.
    public static let manualHold: TimeInterval = 3600
    /// Bir widget'in ondekinin yerini almasi icin ondan bu kadar onemli olmasi gerekir (gidip gelmesin).
    public static let margin = 10

    /// Bir widget'in yalnizca gunun saatine gore onemi (0-100).
    public static func timeScore(_ widget: String, _ now: Date, calendar: Calendar = .current) -> Int {
        let hour = calendar.component(.hour, from: now)
        let weekday = calendar.component(.weekday, from: now)
        let weekend = weekday == 1 || weekday == 7
        switch widget {
        case "calendar", "meetings": return !weekend && (7..<11).contains(hour) ? 45 : !weekend && (11..<18).contains(hour) ? 25 : 5
        case "weather": return (6..<9).contains(hour) ? 40 : (17..<19).contains(hour) ? 25 : 15
        case "news": return (7..<10).contains(hour) ? 35 : (12..<14).contains(hour) ? 25 : 10
        case "todo", "habits": return (9..<12).contains(hour) ? 30 : (20..<23).contains(hour) ? 30 : 10
        case "sky": return hour >= 19 || hour < 1 ? 45 : 5
        case "sports": return weekend && (14..<23).contains(hour) ? 30 : (19..<23).contains(hour) ? 25 : 5
        case "crypto", "stocks": return !weekend && (9..<18).contains(hour) ? 25 : 10
        case "pet": return hour >= 22 || hour < 7 ? 20 : 10
        case "clock", "world-clock": return 15
        default: return 10
        }
    }

    /// Akilli yiginin gosterdigi kart: en onemlisi; ondeki ondan `margin` icindeyse ya da yigin `manualHold`'dan kisa
    /// sure once elle cevrildiyse ondeki kalir.
    public static func pickFront(_ scores: [Int], current: Int, now: Date, turnedByHand: Date?) -> Int {
        guard !scores.isEmpty else { return 0 }
        let current = min(max(current, 0), scores.count - 1)
        if let at = turnedByHand, now.timeIntervalSince(at) < manualHold { return current }
        var best = current
        for i in scores.indices where scores[i] > scores[best] { best = i }
        return scores[best] >= scores[current] + margin ? best : current
    }

    /// Tekerlek ya da kaydirma icin sonraki kart, basa sararak.
    public static func turn(_ current: Int, count: Int, direction: Int) -> Int {
        guard count > 0 else { return 0 }
        let step = direction > 0 ? 1 : direction < 0 ? -1 : 0
        return ((current + step) % count + count) % count
    }
}

/// Masaustu yiginlari ve yuzey degisiklikleri, config'in oge listesi uzerinde. Windows karsiligi: Dock/DesktopStacks.cs
/// (Join, Leave, SetSmart) ve WidgetDisplays.Move. Yalniz en ustteki ogeler (klasorlerin icindekiler degil).
public enum DesktopStacks {
    public static func members(_ items: [DockItem], _ stackId: String?) -> [DockItem] {
        guard let stackId else { return [] }
        return items.filter { $0.isOnDesktop && $0.stackId == stackId }
    }

    /// Bir kartta gorunen widget'lar: yigin basina bir kart (ondeki one), tek widget kendi kartinda.
    /// Kartin kimligi yiginin kimligi ya da widget'inki.
    public static func cards(_ items: [DockItem]) -> [(id: String, members: [DockItem])] {
        var out: [(id: String, members: [DockItem])] = []
        var seen = Set<String>()
        for item in items where item.isOnDesktop {
            if let stack = item.stackId {
                guard seen.insert(stack).inserted else { continue }
                let members = self.members(items, stack)
                out.append((stack, members))
            } else {
                out.append((item.id, [item]))
            }
        }
        return out
    }

    /// `item`'i `target`'in kartina birakir: bundan sonra karti paylasirlar, yeni gelen onde.
    public static func join(_ items: inout [DockItem], item itemId: String, target targetId: String) {
        guard let t = items.firstIndex(where: { $0.id == targetId }), let i = items.firstIndex(where: { $0.id == itemId }), t != i else { return }
        let id = items[t].stackId ?? DockItem.newId()
        items[t].stackId = id
        let smart = members(items, id).contains { $0.stackSmart }
        for k in items.indices where items[k].stackId == id { items[k].stackFront = false }
        items[i].stackId = id
        items[i].stackFront = true
        items[i].stackSmart = smart
        items[i].surface = DockItem.desktopSurface
        items[i].display = items[t].display
        items[i].desktopX = items[t].desktopX
        items[i].desktopY = items[t].desktopY
        items[i].desktopSize = items[t].desktopSize ?? DesktopCells.format(.medium)
        if items[t].desktopSize == nil { items[t].desktopSize = items[i].desktopSize }
    }

    /// Widget'i yigindan cikarir (ilk bos yere gider); tek kisilik yigin yigin degildir.
    public static func leave(_ items: inout [DockItem], _ itemId: String) {
        guard let i = items.firstIndex(where: { $0.id == itemId }) else { return }
        let id = items[i].stackId
        items[i].stackId = nil
        items[i].stackFront = false
        items[i].stackSmart = false
        items[i].desktopX = nil
        items[i].desktopY = nil
        let rest = items.indices.filter { id != nil && items[$0].isOnDesktop && items[$0].stackId == id }
        if rest.count == 1 {
            items[rest[0]].stackId = nil
            items[rest[0]].stackFront = false
            items[rest[0]].stackSmart = false
        } else if rest.count > 1, !rest.contains(where: { items[$0].stackFront }) {
            items[rest[0]].stackFront = true
        }
    }

    public static func setSmart(_ items: inout [DockItem], _ stackId: String, _ smart: Bool) {
        for k in items.indices where items[k].isOnDesktop && items[k].stackId == stackId { items[k].stackSmart = smart }
    }

    /// Yigindaki ondeki widget'i secer (elle cevirme ya da akilli yigin).
    public static func setFront(_ items: inout [DockItem], _ stackId: String, _ frontId: String) {
        for k in items.indices where items[k].isOnDesktop && items[k].stackId == stackId { items[k].stackFront = items[k].id == frontId }
    }

    /// Widget'i masaustune tasir (yeri ilk acilista bulunur); yeni boyutu yoksa orta.
    public static func toDesktop(_ items: inout [DockItem], _ itemId: String, display: String?) {
        guard let i = items.firstIndex(where: { $0.id == itemId }), items[i].kind == .widget else { return }
        items[i].surface = DockItem.desktopSurface
        items[i].display = display
        items[i].desktopX = nil
        items[i].desktopY = nil
        items[i].pinnedEnd = false
        if items[i].desktopSize == nil { items[i].desktopSize = DesktopCells.format(.medium) }
    }

    /// Widget'i menu cubuguna tasir (1.7; Windows'ta ust cubuk). Yigindaysa once yigindan cikar.
    public static func toMenuBar(_ items: inout [DockItem], _ itemId: String) {
        guard let i = items.firstIndex(where: { $0.id == itemId }), items[i].kind == .widget else { return }
        if items[i].stackId != nil { leave(&items, itemId) }
        items[i].surface = DockItem.barSurface
        items[i].display = nil
        items[i].desktopX = nil
        items[i].desktopY = nil
        items[i].pinnedEnd = false
    }

    /// Widget'i dock'a geri getirir; yigindaysa once yigindan cikar. Boyutu bir dahaki masaustu icin kalir.
    public static func toDock(_ items: inout [DockItem], _ itemId: String) {
        guard let i = items.firstIndex(where: { $0.id == itemId }) else { return }
        if items[i].stackId != nil { leave(&items, itemId) }
        items[i].surface = nil
        items[i].display = nil
        items[i].desktopX = nil
        items[i].desktopY = nil
    }
}
