import Foundation

// Asistanin araclari, istemleri ve zamanlamasi. Windows karsiligi: Core/AssistantLogic.cs (ayni adlar, ayni semalar).

public enum AssistantTools {
    public static let setDockPosition = "set_dock_position"
    public static let setAutoHide = "set_auto_hide"
    public static let setDarkMode = "set_dark_mode"
    public static let setVolume = "set_volume"
    public static let setMute = "set_mute"
    public static let focus = "focus"
    public static let openApp = "open_app"
    public static let pinApp = "pin_app"
    public static let unpinApp = "unpin_app"
    public static let openScene = "open_scene"
    public static let switchProfile = "switch_profile"
    public static let addReminder = "add_reminder"
    public static let listReminders = "list_reminders"

    /// Yalnizca okuyan ya da acan araclar sormadan calisir.
    public static func needsConfirmation(_ name: String) -> Bool { name != listReminders && name != openApp }

    private static let bool = #"{"type":"boolean"}"#

    public static let all: [AssistantToolSpec] = [
        AssistantToolSpec(setDockPosition, "Moves the dock to an edge of the screen.",
                          #"{"type":"object","properties":{"edge":{"type":"string","enum":["Bottom","Left","Right","Top"]}},"required":["edge"],"additionalProperties":false}"#),
        AssistantToolSpec(setAutoHide, "Turns the dock's auto-hide on or off.",
                          #"{"type":"object","properties":{"on":\#(bool)},"required":["on"],"additionalProperties":false}"#),
        AssistantToolSpec(setDarkMode, "Switches the system between dark and light mode.",
                          #"{"type":"object","properties":{"dark":\#(bool)},"required":["dark"],"additionalProperties":false}"#),
        AssistantToolSpec(setVolume, "Sets the speaker volume, 0 to 100.",
                          #"{"type":"object","properties":{"percent":{"type":"integer","minimum":0,"maximum":100}},"required":["percent"],"additionalProperties":false}"#),
        AssistantToolSpec(setMute, "Mutes or unmutes the sound.",
                          #"{"type":"object","properties":{"on":\#(bool)},"required":["on"],"additionalProperties":false}"#),
        AssistantToolSpec(focus, "Starts focus mode (notifications held) for some minutes; -1 until turned off, 0 ends it.",
                          #"{"type":"object","properties":{"minutes":{"type":"integer","minimum":-1,"maximum":600}},"required":["minutes"],"additionalProperties":false}"#),
        AssistantToolSpec(openApp, "Opens an installed app by its name.",
                          #"{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"#),
        AssistantToolSpec(pinApp, "Pins an installed app to the dock.",
                          #"{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"#),
        AssistantToolSpec(unpinApp, "Removes a pinned app from the dock.",
                          #"{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"#),
        AssistantToolSpec(openScene, "Opens one of the user's saved scenes (a set of apps and window places). Use a name from the context.",
                          #"{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"#),
        AssistantToolSpec(switchProfile, "Switches to one of the user's dock profiles. Use a name from the context.",
                          #"{"type":"object","properties":{"name":{"type":"string"}},"required":["name"],"additionalProperties":false}"#),
        AssistantToolSpec(addReminder, "Adds a reminder that pops up at a local date and time (yyyy-MM-ddTHH:mm).",
                          #"{"type":"object","properties":{"text":{"type":"string"},"at":{"type":"string","description":"Local time, yyyy-MM-ddTHH:mm"}},"required":["text","at"],"additionalProperties":false}"#),
        AssistantToolSpec(listReminders, "Lists the upcoming reminders.",
                          #"{"type":"object","properties":{},"additionalProperties":false}"#),
    ]

    public static func supported(_ names: [String]) -> [AssistantToolSpec] {
        let set = Set(names)
        return all.filter { set.contains($0.name) }
    }

    public static func args(_ call: AssistantToolCall) -> [String: Any] { AssistantWire.object(call.arguments) }

    public static func string(_ args: [String: Any], _ name: String) -> String? {
        guard let s = args[name] as? String else { return nil }
        let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
        return t.isEmpty ? nil : t
    }

    public static func boolean(_ args: [String: Any], _ name: String) -> Bool? {
        if let n = args[name] as? NSNumber, CFGetTypeID(n) == CFBooleanGetTypeID() { return n.boolValue }
        if let b = args[name] as? Bool { return b }
        if let s = args[name] as? String { return s.lowercased() == "true" ? true : s.lowercased() == "false" ? false : nil }
        return nil
    }

    public static func integer(_ args: [String: Any], _ name: String) -> Int? {
        if let s = args[name] as? String { return Int(s.trimmingCharacters(in: .whitespaces)) }
        if let n = args[name] as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() { return Int(n.doubleValue.rounded()) }
        return nil
    }

    /// Modelin yazdigi hatirlatici zamani ("2026-12-17T09:00"; saniyeli ya da bolgeli de olur), yerel saat.
    public static func parseTime(_ text: String?) -> Date? {
        guard let text = text?.trimmingCharacters(in: .whitespaces), !text.isEmpty else { return nil }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = .current
        for format in ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"] {
            formatter.dateFormat = format
            if let date = formatter.date(from: text) { return date }
        }
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime]
        if let date = iso.date(from: text) { return date }
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return iso.date(from: text)
    }

    public static func edge(_ text: String?) -> DockEdge? {
        guard let text else { return nil }
        return DockEdge.allCases.first { $0.rawValue.caseInsensitiveCompare(text) == .orderedSame }
    }

    /// Modelin yazdigina en uyan ad: ayni ad, sonra onunla baslayan, sonra onu iceren (en kisasi), en son onun
    /// icinde gecen (en uzunu).
    public static func bestMatch(_ names: [String], _ query: String?) -> String? {
        guard let q = query?.trimmingCharacters(in: .whitespaces), !q.isEmpty else { return nil }
        var seen = Set<String>()
        let list = names.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty && seen.insert($0).inserted }
        let lower = q.lowercased()
        if let same = list.first(where: { $0.lowercased() == lower }) { return same }
        if let starts = list.filter({ $0.lowercased().hasPrefix(lower) }).min(by: { $0.count < $1.count }) { return starts }
        if let contains = list.filter({ $0.lowercased().contains(lower) }).min(by: { $0.count < $1.count }) { return contains }
        return list.filter { $0.count >= 3 && lower.contains($0.lowercased()) }.max(by: { $0.count < $1.count })
    }

    private static func edgeName(_ edge: DockEdge) -> String {
        switch edge {
        case .left: L.t("left")
        case .right: L.t("right")
        case .top: L.t("top")
        case .bottom: L.t("bottom")
        }
    }

    /// Cagrinin ne yapacagi, onay karti icin.
    public static func describe(_ call: AssistantToolCall) -> String {
        let a = args(call)
        let name = string(a, "name") ?? ""
        switch call.name {
        case setDockPosition:
            if let e = edge(string(a, "edge")) { return L.t("Move the dock to the {0}", edgeName(e)) }
            return L.t("Move the dock")
        case setAutoHide: return boolean(a, "on") == false ? L.t("Turn auto-hide off") : L.t("Turn auto-hide on")
        case setDarkMode: return boolean(a, "dark") == false ? L.t("Switch to light mode") : L.t("Switch to dark mode")
        case setVolume: return L.t("Set the volume to {0}%", min(max(integer(a, "percent") ?? 0, 0), 100))
        case setMute: return boolean(a, "on") == false ? L.t("Unmute the sound") : L.t("Mute the sound")
        case focus:
            let minutes = integer(a, "minutes") ?? -1
            if minutes == 0 { return L.t("End focus") }
            return minutes < 0 ? L.t("Start focus until you end it") : L.t("Start focus for {0} min", minutes)
        case openApp: return L.t("Open {0}", name)
        case pinApp: return L.t("Pin {0} to the dock", name)
        case unpinApp: return L.t("Remove {0} from the dock", name)
        case openScene: return L.t("Open the scene {0}", name)
        case switchProfile: return L.t("Switch to the profile {0}", name)
        case addReminder:
            let text = string(a, "text") ?? ""
            if let at = parseTime(string(a, "at")) {
                return L.t("Remind you \"{0}\" at {1}", text, DateFormatter.localizedString(from: at, dateStyle: .short, timeStyle: .short))
            }
            return L.t("Remind you \"{0}\"", text)
        case listReminders: return L.t("Read your reminders")
        default: return call.name
        }
    }
}

public enum AssistantLogic {
    /// "8:5" -> "08:05"; okunamayan 08:00 olur.
    public static func normalizeTime(_ text: String?) -> String {
        let parts = (text ?? "").trimmingCharacters(in: .whitespaces).split(separator: ":")
        if parts.count == 2, let h = Int(parts[0]), let m = Int(parts[1]), (0..<24).contains(h), (0..<60).contains(m) {
            return String(format: "%02d:%02d", h, m)
        }
        return "08:00"
    }

    /// Gunun saati, gece yarisindan dakika.
    public static func minutes(_ time: String) -> Int {
        let parts = normalizeTime(time).split(separator: ":").compactMap { Int($0) }
        return parts[0] * 60 + parts[1]
    }

    /// Ozet, bugunun saati geldiyse ve bugun gosterilmediyse zamani gelmistir; o saatte kapali olan Mac ayni gun
    /// sonradan acilinca gosterir, baska gun degil.
    public static func summaryDue(now: Date, time: String, lastShown: Date?, calendar: Calendar = .current) -> Bool {
        if let lastShown, calendar.isDate(lastShown, inSameDayAs: now) { return false }
        let c = calendar.dateComponents([.hour, .minute], from: now)
        return (c.hour ?? 0) * 60 + (c.minute ?? 0) >= minutes(time)
    }

    public static func languageName(_ code: String) -> String {
        switch code {
        case "tr": "Turkish"
        case "de": "German"
        case "es": "Spanish"
        default: "English"
        }
    }

    /// Aracin modele dondurdugu zaman: "2026-12-17T09:00" (yerel).
    public static func invariantTime(_ date: Date) -> String { invariant(date, "yyyy-MM-dd'T'HH:mm") }

    private static func invariant(_ date: Date, _ format: String) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = .current
        f.dateFormat = format
        return f.string(from: date)
    }

    /// Asistanin talimatlari: kim oldugu, ne yapabilecegi ve gereken bilgiler. Kisa tutulur: her mesajla gider.
    public static func systemPrompt(now: Date, languageCode: String, platform: String, profiles: [String], scenes: [String], pinnedApps: [String]) -> String {
        var text = "You are DockHub's assistant, built into a dock app on \(platform). "
        text += "Answer briefly and plainly, in \(languageName(languageCode)) unless the user writes in another language. "
        text += "You can change DockHub and the computer only with the tools you are given; DockHub asks the user before a change and can undo it. "
        text += "If no tool fits, say so in one sentence instead of guessing. Do not use long dashes.\n"
        text += "Now: \(invariant(now, "yyyy-MM-dd HH:mm, EEEE")) (local time).\n"
        appendList(&text, "Dock profiles", profiles)
        appendList(&text, "Saved scenes", scenes)
        appendList(&text, "Apps pinned to the dock", pinnedApps)
        return text
    }

    private static func appendList(_ text: inout String, _ title: String, _ names: [String]) {
        let list = names.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.prefix(40)
        if !list.isEmpty { text += "\(title): \(list.joined(separator: ", ")).\n" }
    }

    /// Gunluk ozetin yazilacagi bilgiler, duz satirlar halinde.
    public static func summaryRequest(now: Date, languageCode: String, events: [String], todos: [String], weather: String?,
                                      reminders: [String], headlines: [String]) -> String {
        var text = "Write my morning summary for \(invariant(now, "EEEE, d MMMM")) in \(languageName(languageCode)): "
        text += "at most four short sentences, friendly, no lists, no greeting longer than two words. "
        text += "Mention only what is below; if a part is empty, leave it out.\n"
        section(&text, "Calendar today", events)
        section(&text, "To-dos", todos)
        if let weather, !weather.trimmingCharacters(in: .whitespaces).isEmpty { text += "Weather: \(weather)\n" }
        section(&text, "Reminders today", reminders)
        section(&text, "Headlines", headlines)
        return text
    }

    private static func section(_ text: inout String, _ title: String, _ lines: [String]) {
        let list = lines.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.prefix(12)
        if list.isEmpty { return }
        text += "\(title):\n"
        for line in list { text += "- \(line)\n" }
    }

    public static func title(_ firstQuestion: String, maxLength: Int = 40) -> String {
        let text = firstQuestion.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        if text.count <= maxLength { return text }
        return String(text.prefix(maxLength - 1)).trimmingCharacters(in: .whitespaces) + "…"
    }

    public static let maxToolRounds = 6
    public static let maxHistory = 30

    /// Gonderilecek mesajlar: son `max` tanesi, bir kullanici sorusuyla baslayarak.
    public static func window(_ history: [AssistantMessage], max: Int = maxHistory) -> [AssistantMessage] {
        if history.count <= max { return history }
        var start = history.count - max
        while start < history.count && history[start].role != .user { start += 1 }
        return start >= history.count ? Array(history.suffix(1)) : Array(history[start...])
    }
}
