import Foundation

/// /api/states'in verdigi bir Home Assistant varligi.
public struct HaEntity: Sendable, Equatable, Identifiable {
    public let id: String
    public let name: String
    public let state: String
    public let unit: String
    public let deviceClass: String

    public init(id: String, name: String, state: String, unit: String = "", deviceClass: String = "") {
        self.id = id
        self.name = name
        self.state = state
        self.unit = unit
        self.deviceClass = deviceClass
    }

    public var domain: String { HomeAssistantData.domain(id) }
}

public enum HaGroup: Sendable { case control, scene, sensor, other }

/// Home Assistant widget'inin REST okumasi. Windows karsiligi: Core/HomeAssistantData.cs.
public enum HomeAssistantData {
    static let controlDomains: Set = ["light", "switch", "fan", "input_boolean", "automation", "cover", "lock", "media_player", "climate", "humidifier", "siren", "vacuum"]
    static let sceneDomains: Set = ["scene", "script", "button", "input_button"]
    static let sensorDomains: Set = ["sensor", "binary_sensor", "weather", "person", "device_tracker", "sun", "zone"]
    public static let switchDomains: Set = ["light", "switch", "fan", "input_boolean", "automation", "siren", "humidifier"]

    public static func domain(_ entityId: String) -> String {
        guard let dot = entityId.firstIndex(of: "."), dot != entityId.startIndex else { return "" }
        return String(entityId[..<dot])
    }

    public static func group(_ entityId: String) -> HaGroup {
        let d = domain(entityId)
        if controlDomains.contains(d) { return .control }
        if sceneDomains.contains(d) { return .scene }
        if sensorDomains.contains(d) { return .sensor }
        return .other
    }

    public static func canTap(_ entityId: String) -> Bool { [.control, .scene].contains(group(entityId)) }

    public static func normalizeURL(_ url: String?) -> String {
        var text = (url ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return "" }
        if !text.contains("://") { text = "http://" + text }
        guard let c = URLComponents(string: text), let scheme = c.scheme?.lowercased(), scheme == "http" || scheme == "https",
              let host = c.host, !host.isEmpty else { return "" }
        var path = c.path
        while path.hasSuffix("/") { path.removeLast() }
        if path.lowercased().hasSuffix("/api") { path.removeLast(4) }
        let port = c.port.map { ":\($0)" } ?? ""
        return "\(scheme)://\(host)\(port)\(path)"
    }

    public static func statesURL(_ base: String) -> String { base + "/api/states" }

    public static func stateURL(_ base: String, _ entityId: String) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return base + "/api/states/" + (entityId.addingPercentEncoding(withAllowedCharacters: allowed) ?? entityId)
    }

    public static func serviceURL(_ base: String, _ domain: String, _ service: String) -> String { "\(base)/api/services/\(domain)/\(service)" }

    public static func tapService(_ e: HaEntity) -> (domain: String, service: String) {
        switch e.domain {
        case "scene", "script": (e.domain, "turn_on")
        case "button", "input_button": (e.domain, "press")
        case "lock": ("lock", e.state == "locked" ? "unlock" : "lock")
        case "cover": ("cover", "toggle")
        case "media_player": ("media_player", "media_play_pause")
        case "vacuum": ("vacuum", e.state == "cleaning" ? "return_to_base" : "start")
        case "climate", "humidifier": (e.domain, e.state == "off" ? "turn_on" : "turn_off")
        default: (e.domain, "toggle")
        }
    }

    public static func serviceBody(_ entityId: String) -> Data {
        (try? JSONSerialization.data(withJSONObject: ["entity_id": entityId])) ?? Data()
    }

    public static func isActive(_ e: HaEntity) -> Bool {
        ["on", "open", "opening", "unlocked", "playing", "home", "heat", "cool", "heat_cool", "auto", "dry", "fan_only", "cleaning"].contains(e.state)
    }

    public static func isUnavailable(_ e: HaEntity) -> Bool { ["unavailable", "unknown", ""].contains(e.state) }

    private static func parse(_ o: [String: Any]) -> HaEntity {
        let id = o["entity_id"] as? String ?? ""
        let attributes = o["attributes"] as? [String: Any] ?? [:]
        let name = attributes["friendly_name"] as? String ?? ""
        return HaEntity(id: id, name: name.isEmpty ? id : name, state: o["state"] as? String ?? "",
                        unit: attributes["unit_of_measurement"] as? String ?? "", deviceClass: attributes["device_class"] as? String ?? "")
    }

    public static func parseStates(_ data: Data) -> [HaEntity] {
        guard let list = (try? JSONSerialization.jsonObject(with: data)) as? [[String: Any]] else { return [] }
        return list.map(parse).filter { !$0.id.isEmpty }
            .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    public static func parseState(_ data: Data) -> HaEntity? {
        guard let o = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
        let e = parse(o)
        return e.id.isEmpty ? nil : e
    }

    /// Sayilar birimiyle (en cok bir ondalik); denetimlerin ham sozcukleri cagiranin cevirmesine kalir.
    public static func valueText(_ e: HaEntity, locale: Locale) -> String {
        if let number = Double(e.state), !number.isNaN {
            let f = NumberFormatter()
            f.locale = locale
            f.numberStyle = .decimal
            f.usesGroupingSeparator = false
            let whole = abs(number - number.rounded()) < 0.05
            f.minimumFractionDigits = whole ? 0 : 1
            f.maximumFractionDigits = whole ? 0 : 1
            let text = f.string(from: NSNumber(value: whole ? number.rounded() : number)) ?? e.state
            return e.unit.isEmpty ? text : e.unit == "%" ? text + "%" : "\(text) \(e.unit)"
        }
        if e.deviceClass == "timestamp", let date = ISO8601DateFormatter().date(from: e.state) {
            let f = DateFormatter()
            f.locale = locale
            f.dateStyle = .short
            f.timeStyle = .short
            return f.string(from: date)
        }
        return e.unit.isEmpty ? e.state : "\(e.state) \(e.unit)"
    }

    public static func choosable(_ all: [HaEntity], filter: String) -> [HaEntity] {
        let f = filter.trimmingCharacters(in: .whitespaces)
        return all.filter { group($0.id) != .other || ["number", "select", "input_number"].contains($0.domain) }
            .filter { !["zone", "sun"].contains($0.domain) }
            .filter { f.isEmpty || $0.name.localizedCaseInsensitiveContains(f) || $0.id.localizedCaseInsensitiveContains(f) }
    }
}
