import Foundation

/// C#'in JsonStringEnumConverter'i adlari oldugu gibi (PascalCase) yazar ve harf buyuklugune bakmadan okur.
enum PascalCase {
    static func decode<T: RawRepresentable & CaseIterable>(_ decoder: Decoder) throws -> T where T.RawValue == String {
        let text = try decoder.singleValueContainer().decode(String.self)
        guard let match = T.allCases.first(where: { $0.rawValue.caseInsensitiveCompare(text) == .orderedSame }) else {
            throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "Bilinmeyen deger \(text)"))
        }
        return match
    }
}

/// Sahnede olmayan pencerelere ne olur.
public enum SceneOthers: String, Codable, CaseIterable, Sendable {
    case leave = "Leave", minimize = "Minimize", close = "Close"

    public init(from decoder: Decoder) throws { self = try PascalCase.decode(decoder) }
}

/// Sahnedeki bir uygulamanin ekraninda gittigi yer.
public enum ScenePlace: String, Codable, CaseIterable, Sendable {
    /// Kaydedildigindeki yer (`SceneApp.x`... calisma alaninin paylari olarak).
    case saved = "Saved"
    case maximized = "Maximized"
    case leftHalf = "LeftHalf", rightHalf = "RightHalf"
    case leftThird = "LeftThird", middleThird = "MiddleThird", rightThird = "RightThird"
    case leftTwoThirds = "LeftTwoThirds", rightTwoThirds = "RightTwoThirds"
    case topLeft = "TopLeft", topRight = "TopRight", bottomLeft = "BottomLeft", bottomRight = "BottomRight"
    case center = "Center"

    public init(from decoder: Decoder) throws { self = try PascalCase.decode(decoder) }
}

/// Sahnenin bir uygulamasi: ne baslatilir ve penceresi nereye gider. Mac'in kaydettiginde yol `.app` paketidir.
public struct SceneApp: Codable, Equatable, Sendable {
    public var path = ""
    public var arguments: String?
    /// Ekranin adi (Mac: NSScreen.localizedName, Windows: aygit adi); yoksa ya da takili degilse ana ekran.
    public var display: String?
    public var place: ScenePlace = .saved
    /// `.saved` icin calisma alaninin paylari (0-1).
    public var x = 0.0, y = 0.0, width = 0.5, height = 1.0
    public var extras: [String: JSONValue] = [:]

    public init(path: String = "", place: ScenePlace = .saved, display: String? = nil) {
        self.path = path; self.place = place; self.display = display
    }

    public init(from decoder: Decoder) throws {
        var r = try JSONObjectReader(decoder)
        path = r("path", "")
        arguments = r.optional("arguments")
        display = r.optional("display")
        place = r("place", ScenePlace.saved)
        x = r("x", 0.0)
        y = r("y", 0.0)
        width = r("width", 0.5)
        height = r("height", 1.0)
        extras = r.extras()
    }

    public func encode(to encoder: Encoder) throws {
        var w = JSONObjectWriter(encoder)
        try w("path", path)
        try w.unlessNil("arguments", arguments)
        try w.unlessNil("display", display)
        try w("place", place)
        try w("x", x)
        try w("y", y)
        try w("width", width)
        try w("height", height)
        try w.extras(extras)
    }
}

/// Bir masaustu widget'inin sahnedeki yeri: ekran, konum, boyut ve yigini.
public struct SceneWidget: Codable, Equatable, Sendable {
    public var itemId = ""
    public var display: String?
    public var x = 0.0, y = 0.0
    public var size: String?
    public var stackId: String?
    public var stackFront = false
    public var extras: [String: JSONValue] = [:]

    public init(itemId: String, x: Double, y: Double) {
        self.itemId = itemId; self.x = x; self.y = y
    }

    public init(from decoder: Decoder) throws {
        var r = try JSONObjectReader(decoder)
        itemId = r("itemId", "")
        display = r.optional("display")
        x = r("x", 0.0)
        y = r("y", 0.0)
        size = r.optional("size")
        stackId = r.optional("stackId")
        stackFront = r("stackFront", false)
        extras = r.extras()
    }

    public func encode(to encoder: Encoder) throws {
        var w = JSONObjectWriter(encoder)
        try w("itemId", itemId)
        try w.unlessNil("display", display)
        try w("x", x)
        try w("y", y)
        try w.unlessNil("size", size)
        try w.unlessNil("stackId", stackId)
        try w.unlessFalse("stackFront", stackFront)
        try w.extras(extras)
    }
}

/// Tek seferde acilan bir masaustu: eksik uygulamalar baslatilir, pencereler yerine konur. Windows karsiligi: Core/Scene.cs.
public struct DesktopScene: Codable, Equatable, Sendable, Identifiable {
    public var id = DesktopScene.newId()
    public var name = ""
    public var apps: [SceneApp] = []
    public var others: SceneOthers = .leave
    /// Kaydedildigindeki masaustu widget'lari; eski sahnelerde nil (oldugu gibi kalir).
    public var widgets: [SceneWidget]?
    /// Sahneyi acan kisayol (HotkeyGesture metni); nil yok.
    public var hotkey: String?
    public var extras: [String: JSONValue] = [:]

    public init(name: String, apps: [SceneApp] = [], others: SceneOthers = .leave) {
        self.name = name; self.apps = apps; self.others = others
    }

    /// C#: Guid.NewGuid().ToString("N")[..8].
    public static func newId() -> String {
        String(UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased().prefix(8))
    }

    public init(from decoder: Decoder) throws {
        var r = try JSONObjectReader(decoder)
        id = r("id", DesktopScene.newId())
        name = r("name", "")
        apps = r("apps", [])
        others = r("others", SceneOthers.leave)
        widgets = r.optional("widgets")
        hotkey = r.optional("hotkey")
        extras = r.extras()
    }

    public func encode(to encoder: Encoder) throws {
        var w = JSONObjectWriter(encoder)
        try w("id", id)
        try w("name", name)
        try w("apps", apps)
        try w("others", others)
        try w.unlessNil("widgets", widgets)
        try w.unlessNil("hotkey", hotkey)
        try w.extras(extras)
    }
}

/// Sahne hesaplari: yerlerden dikdortgenlere ve geri, acik pencerelerin hangi uygulamaya ait oldugu.
/// Windows karsiligi: Core/Scene.cs SceneMath (ayni testler).
public enum SceneMath {
    /// Sahnenin baslattigi bir uygulamanin penceresini en cok bekledigi sure.
    public static let launchWait: TimeInterval = 20

    /// Bir uygulamanin calisma alanindaki yeri (buyutulmus icin nil: pencere buyutulur).
    public static func resolve(_ app: SceneApp, _ work: WindowBox) -> WindowBox? {
        let third = work.width / 3
        switch app.place {
        case .maximized: return nil
        case .leftHalf: return WindowLayout.target(.left, work)
        case .rightHalf: return WindowLayout.target(.right, work)
        case .leftThird: return WindowLayout.zones(.thirds, work)[0]
        case .middleThird: return WindowLayout.zones(.thirds, work)[1]
        case .rightThird: return WindowLayout.zones(.thirds, work)[2]
        case .leftTwoThirds: return WindowBox(work.x, work.y, work.width - third, work.height)
        case .rightTwoThirds: return WindowBox(work.x + third, work.y, work.width - third, work.height)
        case .topLeft: return WindowLayout.target(.topLeft, work)
        case .topRight: return WindowLayout.target(.topRight, work)
        case .bottomLeft: return WindowLayout.target(.bottomLeft, work)
        case .bottomRight: return WindowLayout.target(.bottomRight, work)
        case .center: return WindowLayout.target(.center, work)
        case .saved: break
        }
        let w = min(max(app.width, 0.05), 1), h = min(max(app.height, 0.05), 1)
        let x = min(max(app.x, 0), 1 - w), y = min(max(app.y, 0), 1 - h)
        return WindowBox(work.x + WindowLayout.round(x * Double(work.width)), work.y + WindowLayout.round(y * Double(work.height)),
                         WindowLayout.round(w * Double(work.width)), WindowLayout.round(h * Double(work.height)))
    }

    /// Bir pencerenin yerini kaydeder: adli bir yerse o ad, degilse paylar.
    public static func capture(_ app: inout SceneApp, frame: WindowBox, work: WindowBox, maximized: Bool) {
        if maximized {
            app.place = .maximized
            return
        }
        for place in ScenePlace.allCases where place != .saved && place != .maximized {
            app.place = place
            if let box = resolve(app, work), box.near(frame, tolerance: 16) { return }
        }
        app.place = .saved
        if work.isEmpty { return }
        func share(_ value: Int, _ total: Int) -> Double { (Double(value) / Double(total) * 10000).rounded(.toNearestOrEven) / 10000 }
        app.x = share(frame.x - work.x, work.width)
        app.y = share(frame.y - work.y, work.height)
        app.width = share(frame.width, work.width)
        app.height = share(frame.height, work.height)
    }

    /// Ayni program: ayni dosya, harf buyuklugu, egik cizgiler ve sondaki ayrac ne olursa olsun.
    public static func samePath(_ a: String?, _ b: String?) -> Bool {
        func norm(_ s: String) -> String {
            var t = s.replacingOccurrences(of: "/", with: "\\").trimmingCharacters(in: .whitespaces)
            while t.count > 1, t.hasSuffix("\\") { t.removeLast() }
            return t.lowercased()
        }
        guard let a, let b, !a.isEmpty, !b.isEmpty else { return false }
        return norm(a) == norm(b)
    }

    /// Her uygulamaya programinin onceki uygulamalarca alinmamis ilk penceresini verir. Sonuc her uygulama icin
    /// pencerenin sirasi, baslatilmasi gerekiyorsa -1.
    public static func assign(_ apps: [SceneApp], _ windowPaths: [String?]) -> [Int] {
        var taken = [Bool](repeating: false, count: windowPaths.count)
        var result = [Int](repeating: -1, count: apps.count)
        for i in apps.indices {
            for w in windowPaths.indices where !taken[w] && samePath(apps[i].path, windowPaths[w]) {
                taken[w] = true
                result[i] = w
                break
            }
        }
        return result
    }

    /// Baslaticida yazilanla eslesen sahneler ("scene" ya da "sahne" icin hepsi).
    public static func find(_ scenes: [DesktopScene], _ query: String) -> [DesktopScene] {
        var q = query.trimmingCharacters(in: .whitespaces)
        for keyword in ["scene", "sahne", "szene", "escena"] where q.lowercased().hasPrefix(keyword) {
            q = String(q.dropFirst(keyword.count)).trimmingCharacters(in: CharacterSet(charactersIn: " :"))
            break
        }
        return scenes.filter { q.isEmpty || $0.name.localizedCaseInsensitiveContains(q) }
    }

    /// Yeri olan masaustu widget'lari, bir sahne icin.
    public static func captureWidgets(_ items: [DockItem]) -> [SceneWidget] {
        items.compactMap { item in
            guard item.isOnDesktop, let x = item.desktopX, let y = item.desktopY else { return nil }
            var w = SceneWidget(itemId: item.id, x: x, y: y)
            w.display = item.display
            w.size = item.desktopSize
            w.stackId = item.stackId
            w.stackFront = item.stackFront
            return w
        }
    }

    /// Masaustu widget'larini sahnedeki yerlerine koyar; silinenler atlanir, sonradan eklenenler yerinde kalir.
    /// Bir sey degistiyse true.
    @discardableResult
    public static func applyWidgets(_ widgets: [SceneWidget], _ items: inout [DockItem]) -> Bool {
        var changed = false
        for w in widgets {
            guard let k = items.firstIndex(where: { $0.kind == .widget && $0.id == w.itemId }) else { continue }
            var item = items[k]
            item.surface = DockItem.desktopSurface
            item.display = w.display
            item.desktopX = w.x
            item.desktopY = w.y
            item.desktopSize = w.size
            item.stackId = w.stackId
            item.stackFront = w.stackFront
            if item != items[k] {
                items[k] = item
                changed = true
            }
        }
        return changed
    }
}
