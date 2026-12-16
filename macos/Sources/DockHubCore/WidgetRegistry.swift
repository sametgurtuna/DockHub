import Foundation

public struct WidgetVariant: Sendable, Identifiable {
    public let id: String
    /// Ingilizce ad; ayni zamanda ceviri anahtari (Windows'la ayni).
    public let name: String
    public init(_ id: String, _ name: String) { self.id = id; self.name = name }

    /// Arayuz dilindeki ad.
    public var displayName: String { L.t(name) }
}

public struct WidgetDefinition: Sendable, Identifiable {
    public let id: String
    /// Ingilizce ad ve kategori; ayni zamanda ceviri anahtarlari.
    public let name: String
    public let category: String
    public let variants: [WidgetVariant]
    /// Mac'e geldigi surum (galerinin "Yeni" rafi icin); eski widget'larda nil.
    public let since: String?

    public init(id: String, name: String, category: String, variants: [WidgetVariant], since: String? = nil) {
        self.id = id
        self.name = name
        self.category = category
        self.variants = variants
        self.since = since
    }

    public var defaultVariant: String { variants.first?.id ?? "" }

    /// Arayuz dilindeki ad ve kategori.
    public var displayName: String { L.t(name) }
    public var displayCategory: String { L.t(category) }
}

/// Widget kayit defteri. Windows karsiligi: Widgets/WidgetRegistry.cs
/// Gorunum ureticisi burada DEGIL DockHubUI tarafinda; bu katman AppKit bilmez.
///
/// Kimlikler, varyant kimlikleri ve gorunen adlar (d-arayuz-dili) Windows v0.6.1 ile AYNI; config.json iki
/// platformda okunabilsin diye (MIMARI.md bolum 3). Ilk varyant varsayilandir,
/// sira da Windows'la ayni. Windows'ta olup bizde henuz cizilmeyen varyantlar
/// (clock/calendar, system/bars, status/icons, weather/hourly, ai-usage/numbers)
/// listeye konmadi; eksikler docs/WIDGET-SEMASI.md'de.
public enum WidgetRegistry {
    public static let all: [WidgetDefinition] = [
        // ---- Clocks
        WidgetDefinition(id: "clock", name: "Clock", category: "Clocks",
                         variants: [WidgetVariant("analog", "Analog"),
                                    WidgetVariant("digital", "Digital")]),
        WidgetDefinition(id: "world-clock", name: "World clock", category: "Clocks",
                         variants: [WidgetVariant("single", "Single city"),
                                    WidgetVariant("multi", "Multiple cities")]),
        WidgetDefinition(id: "stopwatch", name: "Stopwatch", category: "Clocks",
                         variants: [WidgetVariant("default", "Stopwatch")]),
        WidgetDefinition(id: "focus", name: "Focus timer", category: "Clocks",
                         variants: [WidgetVariant("default", "Focus timer")]),
        WidgetDefinition(id: "countdown", name: "Countdown", category: "Clocks",
                         variants: [WidgetVariant("default", "Countdown")]),
        WidgetDefinition(id: "alarm", name: "Alarm", category: "Clocks",
                         variants: [WidgetVariant("default", "Alarm")]),
        WidgetDefinition(id: "time-progress", name: "Time progress", category: "Clocks",
                         variants: [WidgetVariant("bar", "Bar"),
                                    WidgetVariant("ring", "Ring")]),
        // ---- Reminders
        WidgetDefinition(id: "hydration", name: "Hydration", category: "Reminders",
                         variants: [WidgetVariant("timer", "Timer"),
                                    WidgetVariant("progress", "Daily goal")]),
        WidgetDefinition(id: "reminders", name: "Reminders", category: "Reminders",
                         variants: [WidgetVariant("list", "List"),
                                    WidgetVariant("next", "Next"),
                                    WidgetVariant("count", "Count")]),
        WidgetDefinition(id: "github", name: "GitHub", category: "Productivity",
                         variants: [WidgetVariant("status", "Status")], since: "1.6.0"),
        WidgetDefinition(id: "home-assistant", name: "Home Assistant", category: "Productivity",
                         variants: [WidgetVariant("favorite", "Favorite")], since: "1.6.0"),
        // ---- Productivity (Windows 0.8-1.0)
        WidgetDefinition(id: "calendar", name: "Calendar", category: "Productivity",
                         variants: [WidgetVariant("next", "Next event"),
                                    WidgetVariant("compact", "Time until")]),
        WidgetDefinition(id: "clipboard", name: "Clipboard history", category: "Productivity",
                         variants: [WidgetVariant("latest", "Latest item"),
                                    WidgetVariant("icon", "Icon only")]),
        WidgetDefinition(id: "stack", name: "Folder stack", category: "Productivity",
                         variants: [WidgetVariant("stack", "Stack"),
                                    WidgetVariant("details", "Detailed")]),
        WidgetDefinition(id: "currency", name: "Exchange rates", category: "Productivity",
                         variants: [WidgetVariant("single", "Single pair"),
                                    WidgetVariant("list", "Several pairs")]),
        WidgetDefinition(id: "stocks", name: "Stocks", category: "Productivity",
                         variants: [WidgetVariant("single", "Single stock"),
                                    WidgetVariant("list", "Several stocks")]),
        WidgetDefinition(id: "todo", name: "To do", category: "Productivity",
                         variants: [WidgetVariant("list", "List"),
                                    WidgetVariant("count", "Count")]),
        WidgetDefinition(id: "screenshot", name: "Screenshot", category: "Productivity",
                         variants: [WidgetVariant("icon", "Icon only"),
                                    WidgetVariant("buttons", "Buttons")]),
        WidgetDefinition(id: "meetings", name: "Meetings", category: "Productivity",
                         variants: [WidgetVariant("ring", "Ring"),
                                    WidgetVariant("timeline", "Timeline")], since: "1.5.0"),
        WidgetDefinition(id: "habits", name: "Habits", category: "Productivity",
                         variants: [WidgetVariant("rings", "Rings"),
                                    WidgetVariant("list", "List")], since: "1.5.0"),
        // ---- Sticky notes
        WidgetDefinition(id: "notes", name: "Sticky note", category: "Sticky notes",
                         variants: [WidgetVariant("sticky", "Sticky note")]),
        // ---- Media
        WidgetDefinition(id: "media", name: "Now playing", category: "Media",
                         variants: [WidgetVariant("full", "Full"),
                                    WidgetVariant("compact", "Compact"),
                                    WidgetVariant("mini", "Mini")]),
        WidgetDefinition(id: "audio", name: "Audio device", category: "Media",
                         variants: [WidgetVariant("compact", "Compact"),
                                    WidgetVariant("slider", "Slider")]),
        // ---- System
        WidgetDefinition(id: "system", name: "CPU and memory", category: "System",
                         variants: [WidgetVariant("numbers", "Numbers"),
                                    WidgetVariant("rings", "Rings")]),
        WidgetDefinition(id: "network", name: "Network speed", category: "System",
                         variants: [WidgetVariant("numbers", "Numbers only"),
                                    WidgetVariant("chart", "Chart")]),
        WidgetDefinition(id: "status", name: "Status", category: "System",
                         variants: [WidgetVariant("rings", "Rings"),
                                    WidgetVariant("percent", "Percentage ring")]),
        WidgetDefinition(id: "recycle-bin", name: "Recycle bin", category: "System",
                         variants: [WidgetVariant("icon", "Icon only"),
                                    WidgetVariant("details", "Detailed")]),
        WidgetDefinition(id: "battery-devices", name: "Device batteries", category: "System",
                         variants: [WidgetVariant("single", "Single device"),
                                    WidgetVariant("multi", "Multiple devices")]),
        WidgetDefinition(id: "ping", name: "Ping", category: "System",
                         variants: [WidgetVariant("number", "Number"),
                                    WidgetVariant("chart", "Chart")]),
        // ---- 1.5: Windows 1.4.2 sistem widget'lari
        WidgetDefinition(id: "disk", name: "Disk space", category: "System",
                         variants: [WidgetVariant("ring", "Ring"),
                                    WidgetVariant("bar", "Bar"),
                                    WidgetVariant("all", "All drives")], since: "1.5.0"),
        WidgetDefinition(id: "temperatures", name: "Temperatures", category: "System",
                         variants: [WidgetVariant("number", "Number"),
                                    WidgetVariant("chart", "Chart")], since: "1.5.0"),
        WidgetDefinition(id: "uptime", name: "Uptime", category: "System",
                         variants: [WidgetVariant("text", "Text"),
                                    WidgetVariant("details", "Detailed")], since: "1.5.0"),
        WidgetDefinition(id: "health", name: "System health", category: "System",
                         variants: [WidgetVariant("ring", "Ring"),
                                    WidgetVariant("icon", "Icon only")], since: "1.6.0"),
        WidgetDefinition(id: "network-info", name: "Wi-Fi and IP", category: "System",
                         variants: [WidgetVariant("signal", "Signal"),
                                    WidgetVariant("details", "Detailed")], since: "1.5.0"),
        WidgetDefinition(id: "speed-test", name: "Internet speed", category: "System",
                         variants: [WidgetVariant("number", "Number"),
                                    WidgetVariant("details", "Detailed")], since: "1.5.0"),
        // ---- Weather
        WidgetDefinition(id: "weather", name: "Weather", category: "Weather",
                         variants: [WidgetVariant("current", "Current"),
                                    WidgetVariant("conditions", "Conditions")]),
        // ---- Info (Windows 1.4.3)
        WidgetDefinition(id: "news", name: "News", category: "Info",
                         variants: [WidgetVariant("ticker", "Headlines"),
                                    WidgetVariant("icon", "Icon only")], since: "1.5.0"),
        WidgetDefinition(id: "air-quality", name: "Air quality", category: "Info",
                         variants: [WidgetVariant("ring", "Ring"),
                                    WidgetVariant("details", "Detailed")], since: "1.5.0"),
        WidgetDefinition(id: "sky", name: "Moon and sun", category: "Info",
                         variants: [WidgetVariant("moon", "Moon"),
                                    WidgetVariant("sun", "Sun"),
                                    WidgetVariant("both", "Moon and sun")], since: "1.5.0"),
        WidgetDefinition(id: "crypto", name: "Crypto", category: "Info",
                         variants: [WidgetVariant("single", "Single coin"),
                                    WidgetVariant("list", "Several coins")], since: "1.5.0"),
        WidgetDefinition(id: "holidays", name: "Holidays", category: "Info",
                         variants: [WidgetVariant("next", "Next day"),
                                    WidgetVariant("compact", "Days only")], since: "1.5.0"),
        WidgetDefinition(id: "prayer", name: "Prayer times", category: "Info",
                         variants: [WidgetVariant("next", "Next time"),
                                    WidgetVariant("countdown", "Countdown")], since: "1.6.0"),
        // ---- Fun (Windows 1.4.3)
        WidgetDefinition(id: "event-countdown", name: "Event countdown", category: "Fun",
                         variants: [WidgetVariant("next", "Next event"),
                                    WidgetVariant("ring", "Ring")], since: "1.5.0"),
        WidgetDefinition(id: "pet", name: "Pet", category: "Fun",
                         variants: [WidgetVariant("pet", "Pet"),
                                    WidgetVariant("named", "With its name")], since: "1.5.0"),
        WidgetDefinition(id: "chance", name: "Dice and wheel", category: "Fun",
                         variants: [WidgetVariant("dice", "Dice"),
                                    WidgetVariant("text", "Last result")], since: "1.5.0"),
        WidgetDefinition(id: "sports", name: "Scores", category: "Fun",
                         variants: [WidgetVariant("score", "Score"),
                                    WidgetVariant("compact", "Compact")], since: "1.5.0"),
        WidgetDefinition(id: "drawing", name: "Drawing board", category: "Fun",
                         variants: [WidgetVariant("thumb", "Drawing")], since: "1.5.0"),
        // ---- AI
        WidgetDefinition(id: "ai-usage", name: "AI usage", category: "AI",
                         variants: [WidgetVariant("rings", "Rings"),
                                    WidgetVariant("bars", "Bars")]),
        WidgetDefinition(id: "assistant", name: "Assistant", category: "AI",
                         variants: [WidgetVariant("status", "Status"),
                                    WidgetVariant("icon", "Icon only")], since: "1.6.0"),
        // ---- macOS'a ozgu: Windows kayit defterinde karsiliklari yok.
        // "battery" Windows'ta Durum widget'inin bir halkasi; burada ayri widget.
        WidgetDefinition(id: "battery", name: "Battery", category: "System",
                         variants: [WidgetVariant("percent", "Percentage"),
                                    WidgetVariant("icon", "Icon only")]),
        WidgetDefinition(id: "shortcut", name: "Shortcut", category: "Extras",
                         variants: [WidgetVariant("single", "Shortcut")]),
        WidgetDefinition(id: "airdrop", name: "AirDrop", category: "Extras",
                         variants: [WidgetVariant("full", "Full"),
                                    WidgetVariant("icon", "Icon only")]),
    ]

    public static func find(_ id: String?) -> WidgetDefinition? {
        guard let id else { return nil }
        if let def = all.first(where: { $0.id == id }) {
            return def
        }
        if id.hasPrefix("web.") {
            return WebWidgetCatalog.shared.find(id)
        }
        return nil
    }

    // ---------------- Eski macOS kimliklerinin tasinmasi

    /// Windows'la esitlemeden once macOS'un yazdigi widget kimlikleri.
    static let legacyWidgetIds: [String: String] = [
        "sticky-note": "notes",
        "now-playing": "media",
        "trash": "recycle-bin",
        "device-battery": "battery-devices",
    ]

    /// Eski varyant adlari; anahtar YENI widget kimligi. Yalniz o widget'ta
    /// Windows'ta bulunmayan eski adlar eslenir, boylece Windows'un yazdigi
    /// bir config asla degismez (ornegin world-clock/single Windows'ta da var).
    static let legacyVariants: [String: [String: String]] = [
        "stopwatch": ["single": "default"],
        "focus": ["single": "default"],
        "countdown": ["single": "default"],
        "alarm": ["single": "default"],
        "notes": ["single": "sticky"],
        "hydration": ["goal": "progress"],
        "network": ["graph": "chart"],
        "weather": ["condition": "conditions"],
    ]

    /// Oge listesindeki eski macOS kimliklerini Windows kimliklerine tasir,
    /// klasor icindekiler dahil. Degisiklik yoksa `changed` false doner;
    /// ikinci cagri hicbir seyi degistirmez.
    public static func migrateLegacyIds(_ items: [DockItem]) -> (items: [DockItem], changed: Bool) {
        var changed = false
        let out = items.map { item -> DockItem in
            var it = item
            if it.kind == .widget, let w = it.widget {
                if let yeni = legacyWidgetIds[w] { it.widget = yeni; changed = true }
                if let v = it.variant, let yeni = legacyVariants[it.widget ?? ""]?[v] {
                    it.variant = yeni; changed = true
                }
            }
            if let children = it.children {
                let sonuc = migrateLegacyIds(children)
                if sonuc.changed { it.children = sonuc.items; changed = true }
            }
            return it
        }
        return (out, changed)
    }
}

/// Widget ornegi basina ayarlar DockItem.settings icinde durur; her kopya
/// kendi ayarini tasir. Windows'ta da ayni yer kullaniliyor (JsonObject).
public extension DockItem {
    func setting(_ key: String) -> JSONValue? {
        guard case .object(let dict)? = settings else { return nil }
        return dict[key]
    }
    func boolSetting(_ key: String, default def: Bool) -> Bool {
        if case .bool(let v)? = setting(key) { return v }
        return def
    }
    func numberSetting(_ key: String, default def: Double) -> Double {
        if case .number(let v)? = setting(key) { return v }
        return def
    }
    func stringSetting(_ key: String, default def: String) -> String {
        if case .string(let v)? = setting(key) { return v }
        return def
    }
    /// Kayitli varyant; yoksa defterdeki ilk varyant.
    var effectiveVariant: String {
        variant ?? WidgetRegistry.find(widget)?.defaultVariant ?? ""
    }
}
