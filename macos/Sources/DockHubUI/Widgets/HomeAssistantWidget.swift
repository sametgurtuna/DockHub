import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Home Assistant'a uzun omurlu erisim jetonuyla konusur. Jeton Anahtar Zinciri'nde ("homeassistant"), adres widget
/// ayarlarinda (url). Windows karsiligi: Widgets/Dev/HomeAssistantWidget.cs (HomeAssistantClient).
enum HomeAssistantClient {
    static let secretName = "homeassistant"

    struct Failure: Error { let status: Int }

    static var token: String? { KeychainStore.get(secretName) }

    static func setToken(_ token: String?) {
        KeychainStore.set(token?.trimmingCharacters(in: .whitespacesAndNewlines), for: secretName)
        NotificationCenter.default.post(name: .homeAssistantTokenChanged, object: nil)
    }

    static func send(_ method: String, _ url: String, body: Data? = nil) async throws -> Data {
        guard let address = URL(string: url) else { throw Failure(status: 0) }
        var request = URLRequest(url: address, timeoutInterval: 10)
        request.httpMethod = method
        if let token { request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
        if let body {
            request.httpBody = body
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        }
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw Failure(status: status) }
        return data
    }

    static func all(_ base: String) async throws -> [HaEntity] {
        HomeAssistantData.parseStates(try await send("GET", HomeAssistantData.statesURL(base)))
    }

    /// Az varlik varsa tek tek, coksa tum durumlar bir kerede. Bulunamayanlar atlanir.
    static func states(_ base: String, ids: [String]) async throws -> [HaEntity] {
        if ids.isEmpty { return [] }
        if ids.count > 12 {
            let wanted = Set(ids)
            return try await all(base).filter { wanted.contains($0.id) }
        }
        var result: [HaEntity] = []
        for id in ids {
            do {
                if let e = HomeAssistantData.parseState(try await send("GET", HomeAssistantData.stateURL(base, id))) { result.append(e) }
            } catch let failure as Failure where failure.status == 404 {
                continue
            }
        }
        return result
    }

    static func tap(_ base: String, _ entity: HaEntity) async throws {
        let call = HomeAssistantData.tapService(entity)
        _ = try await send("POST", HomeAssistantData.serviceURL(base, call.domain, call.service), body: HomeAssistantData.serviceBody(entity.id))
    }

    static func problem(_ error: Error) -> String {
        switch (error as? Failure)?.status {
        case 401, 403: L.t("Home Assistant didn't accept the token.")
        default: L.t("Couldn't reach Home Assistant.")
        }
    }
}

extension Notification.Name {
    static let homeAssistantTokenChanged = Notification.Name("DockHubHomeAssistantTokenChanged")
}

func haStateText(_ e: HaEntity) -> String {
    if HomeAssistantData.group(e.id) == .scene { return e.domain == "scene" ? L.t("Scene") : L.t("Run") }
    if e.domain == "binary_sensor" {
        let on = e.state == "on"
        switch e.deviceClass {
        case "door", "window", "garage_door", "opening": return on ? L.t("Opened") : L.t("Closed")
        case "motion", "occupancy", "presence": return on ? L.t("Detected") : L.t("No motion")
        default: return on ? L.t("On") : L.t("Off")
        }
    }
    switch e.state {
    case "on": return L.t("On")
    case "off": return L.t("Off")
    case "open", "opening": return L.t("Opened")
    case "closed", "closing": return L.t("Closed")
    case "locked": return L.t("Locked")
    case "unlocked": return L.t("Unlocked")
    case "playing": return L.t("Playing")
    case "paused": return L.t("Paused")
    case "idle", "standby": return L.t("Idle")
    case "home": return L.t("At home")
    case "not_home": return L.t("Away")
    case "heat": return L.t("Heating")
    case "cool": return L.t("Cooling")
    case "cleaning": return L.t("Cleaning")
    case "docked": return L.t("Docked")
    case "unavailable": return L.t("Unavailable")
    case "unknown", "": return L.t("Unknown")
    default: return HomeAssistantData.valueText(e, locale: Locale.current)
    }
}

func haSymbol(_ e: HaEntity?) -> String {
    guard let e else { return "house" }
    switch e.domain {
    case "light": return HomeAssistantData.isActive(e) ? "lightbulb.fill" : "lightbulb"
    case "lock": return e.state == "locked" ? "lock.fill" : "lock.open"
    case "media_player": return "play.circle"
    case "scene", "script", "button", "input_button": return "play.rectangle"
    case "sensor", "binary_sensor", "weather": return "gauge.medium"
    case "person", "device_tracker": return "person"
    case "cover": return "blinds.vertical.open"
    case "fan": return "fan"
    case "climate": return "thermometer.medium"
    default: return "power"
    }
}

@MainActor
final class HomeAssistantFeed: ObservableObject {
    @Published private(set) var entities: [String: HaEntity] = [:]
    @Published private(set) var all: [HaEntity] = []
    @Published private(set) var error: String?
    @Published private(set) var loading = false
    private(set) var base = ""
    private var ids: [String] = []
    private var timer: Timer?
    private var observer: NSObjectProtocol?

    var connected: Bool { !base.isEmpty && !(HomeAssistantClient.token ?? "").isEmpty }

    func start(base: String, ids: [String]) {
        self.base = base
        self.ids = ids
        if timer == nil {
            timer = Timer.scheduledTimer(withTimeInterval: 30, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.load() }
            }
            observer = NotificationCenter.default.addObserver(forName: .homeAssistantTokenChanged, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.load() }
            }
        }
        load()
    }

    func load() {
        guard !loading else { return }
        guard connected else {
            entities = [:]
            error = nil
            return
        }
        loading = true
        let base = base, ids = ids
        Task { @MainActor in
            do {
                let states = try await HomeAssistantClient.states(base, ids: ids)
                entities = Dictionary(states.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
                error = nil
            } catch {
                self.error = HomeAssistantClient.problem(error)
                Log.error("Home Assistant okunamadi", error)
            }
            loading = false
        }
    }

    /// Ayarlardaki secici icin tum varliklar.
    func loadAll() {
        guard connected else { return }
        let base = base
        Task { @MainActor in
            do {
                all = try await HomeAssistantClient.all(base)
                error = nil
            } catch {
                self.error = HomeAssistantClient.problem(error)
            }
        }
    }

    func tap(_ entity: HaEntity) {
        let base = base
        Task { @MainActor in
            do {
                try await HomeAssistantClient.tap(base, entity)
                try? await Task.sleep(for: .milliseconds(600))
            } catch {
                self.error = HomeAssistantClient.problem(error)
            }
            load()
        }
    }
}

/// Home Assistant (1.6): dock'ta bir favori varlik (simgesine dokununca acilip kapanir), panelde secilen denetimler,
/// sahneler ve sensorler.
struct HomeAssistantWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var feed = HomeAssistantFeed()
    @State private var open = false

    private var base: String { HomeAssistantData.normalizeURL(item.stringSetting("url", default: "")) }
    private var favoriteId: String { item.stringSetting("favorite", default: "") }
    private var ids: [String] { haEntityList(item) }
    private var favorite: HaEntity? { favoriteId.isEmpty ? nil : feed.entities[favoriteId] }

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: haSymbol(favorite))
                .font(.system(size: style.iconSize * 0.42))
                .foregroundStyle(favorite.map { HomeAssistantData.isActive($0) ? Color.yellow : Color.secondary } ?? .blue)
                .frame(width: style.itemHeight * 0.55, height: style.itemHeight * 0.55)
                .background(Circle().fill(.quaternary))
                .contentShape(Circle())
                .onTapGesture {
                    if let favorite, HomeAssistantData.canTap(favorite.id) { feed.tap(favorite) } else { open = true }
                }
                .help(favorite.map { HomeAssistantData.canTap($0.id) ? L.t("Click the icon to toggle {0}", $0.name) : $0.name } ?? "")
            TileText(value: favorite?.name ?? "Home Assistant", detail: caption, style: style, width: style.itemHeight * 2.2)
                .contentShape(Rectangle())
                .onTapGesture { open = true }
        }
        .onAppear { feed.start(base: base, ids: wanted) }
        .onChange(of: item.settings) { _, _ in feed.start(base: base, ids: wanted) }
        .showcaseOpens($open).dockPopover(isPresented: $open) { HomeAssistantPanel(item: item, model: model, feed: feed) }
    }

    private var wanted: [String] {
        var list = ids
        if !favoriteId.isEmpty && !list.contains(favoriteId) { list.insert(favoriteId, at: 0) }
        return list
    }

    private var caption: String {
        if !feed.connected { return L.t("Connect in the widget settings") }
        if let error = feed.error { return error }
        if let favorite { return haStateText(favorite) }
        return favoriteId.isEmpty ? L.t("{0} entities", feed.entities.count) : L.t("Entity not found")
    }
}

func haEntityList(_ item: DockItem) -> [String] {
    item.stringSetting("entities", default: "").split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
}

private struct HomeAssistantPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    @ObservedObject var feed: HomeAssistantFeed
    @State private var settings = false
    @State private var url = ""
    @State private var token = ""
    @State private var saved: String?
    @State private var filter = ""

    private var ids: [String] { haEntityList(item) }

    var body: some View {
        WidgetPanel(title: "Home Assistant", symbol: "house", width: .standard) {
            Button { settings.toggle() } label: { Image(systemName: "gearshape") }.help(L.t("Settings"))
            Button { feed.load() } label: { Image(systemName: "arrow.clockwise") }.help(L.t("Refresh"))
        } content: {
            if settings || !feed.connected {
                settingsView
            } else if ids.isEmpty {
                PanelEmptyState(symbol: "checklist", title: L.t("Choose what to show"),
                                message: L.t("Pick lights, switches, scenes and sensors in the widget settings."),
                                actionTitle: L.t("Choose entities"), action: { settings = true })
            } else {
                content
            }
        }
        .onAppear { url = item.stringSetting("url", default: "") }
    }

    @ViewBuilder private var content: some View {
        let shown = ids.compactMap { feed.entities[$0] }
        if let error = feed.error { Text(error).font(.caption).foregroundStyle(.red) }
        let controls = shown.filter { HomeAssistantData.group($0.id) == .control }
        if !controls.isEmpty {
            Text(L.t("Controls")).font(.callout.weight(.semibold))
            ForEach(controls) { e in
                HStack(spacing: 10) {
                    Image(systemName: haSymbol(e)).foregroundStyle(HomeAssistantData.isActive(e) ? .yellow : .secondary).frame(width: 18)
                    Text(e.name).font(.callout).lineLimit(1)
                    Spacer()
                    if HomeAssistantData.switchDomains.contains(e.domain) && !HomeAssistantData.isUnavailable(e) {
                        Toggle("", isOn: Binding(get: { e.state == "on" }, set: { _ in feed.tap(e) }))
                            .toggleStyle(.switch).controlSize(.small).labelsHidden()
                    } else {
                        Button(haStateText(e)) { feed.tap(e) }.controlSize(.small).disabled(HomeAssistantData.isUnavailable(e))
                    }
                }
            }
        }
        let scenes = shown.filter { HomeAssistantData.group($0.id) == .scene }
        if !scenes.isEmpty {
            Text(L.t("Scenes")).font(.callout.weight(.semibold)).padding(.top, 4)
            ChipFlow(spacing: 6) { ForEach(scenes) { e in Button(e.name) { feed.tap(e) }.controlSize(.small) } }
        }
        let sensors = shown.filter { [.sensor, .other].contains(HomeAssistantData.group($0.id)) }
        if !sensors.isEmpty {
            Text(L.t("Sensors")).font(.callout.weight(.semibold)).padding(.top, 4)
            ForEach(sensors) { e in
                HStack {
                    Text(e.name).foregroundStyle(.secondary).lineLimit(1)
                    Spacer()
                    Text(haStateText(e)).monospacedDigit()
                }
                .font(.callout)
            }
        }
        let missing = ids.count - shown.count
        if missing > 0 && feed.error == nil && !feed.loading {
            Text(L.t("{0} entities weren't found in Home Assistant.", missing)).font(.caption).foregroundStyle(.secondary)
        }
        HStack {
            Button(L.t("Open Home Assistant")) {
                if let address = URL(string: feed.base) { NSWorkspace.shared.open(address) }
            }
            Spacer()
            Button(L.t("Choose entities")) { settings = true }
        }
        .controlSize(.small)
    }

    @ViewBuilder private var settingsView: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L.t("Address")).font(.callout.weight(.semibold))
            TextField("http://homeassistant.local:8123", text: $url)
                .onSubmit { saveURL() }
            Text(L.t("Long-lived access token")).font(.callout.weight(.semibold))
            SecureField("", text: $token, prompt: Text(HomeAssistantClient.token == nil ? "" : "••••••••"))
                .onSubmit { saveToken() }
            RowNote(L.t("Make one in Home Assistant under your profile › Security. Kept in your Mac's keychain, never in DockHub's settings file."))
            HStack {
                if HomeAssistantClient.token != nil {
                    Button(L.t("Remove")) {
                        HomeAssistantClient.setToken(nil)
                        saved = L.t("Token removed.")
                    }
                }
                Spacer()
                Button(L.t("Save")) {
                    saveURL()
                    saveToken()
                }
            }
            if let saved { Text(saved).font(.caption).foregroundStyle(.secondary) }
            if feed.connected {
                Divider()
                HStack {
                    Text(L.t("In the panel")).font(.callout.weight(.semibold))
                    Spacer()
                    Button(L.t("Load entities")) { feed.loadAll() }.controlSize(.small)
                }
                TextField(L.t("Search"), text: $filter)
                let chosen = Set(ids)
                ScrollView {
                    VStack(alignment: .leading, spacing: 2) {
                        ForEach(HomeAssistantData.choosable(feed.all, filter: filter)
                            .sorted { chosen.contains($0.id) && !chosen.contains($1.id) }.prefix(150)) { e in
                            Toggle(isOn: Binding(get: { chosen.contains(e.id) }, set: { choose(e.id, $0) })) {
                                VStack(alignment: .leading, spacing: 0) {
                                    Text(e.name).font(.callout)
                                    Text(verbatim: e.id).font(.caption2).foregroundStyle(.secondary)
                                }
                            }
                        }
                    }
                }
                .frame(maxHeight: 200)
                Picker(L.t("On the dock"), selection: Binding(
                    get: { item.stringSetting("favorite", default: "") },
                    set: { model.setSetting(item.id, "favorite", .string($0)) })) {
                    Text(L.t("None")).tag("")
                    ForEach(favoriteChoices, id: \.self) { id in
                        Text(feed.all.first { $0.id == id }?.name ?? feed.entities[id]?.name ?? id).tag(id)
                    }
                }
                RowNote(L.t("A click on its icon toggles it."))
            }
        }
        .onAppear { if feed.connected && feed.all.isEmpty { feed.loadAll() } }
    }

    private var favoriteChoices: [String] {
        var list = ids.filter(HomeAssistantData.canTap)
        let current = item.stringSetting("favorite", default: "")
        if !current.isEmpty && !list.contains(current) { list.insert(current, at: 0) }
        return list
    }

    private func choose(_ id: String, _ on: Bool) {
        var list = ids
        if on && !list.contains(id) { list.append(id) }
        if !on { list.removeAll { $0 == id } }
        model.setSetting(item.id, "entities", .string(list.joined(separator: ",")))
    }

    private func saveURL() {
        model.setSetting(item.id, "url", .string(url.trimmingCharacters(in: .whitespacesAndNewlines)))
    }

    private func saveToken() {
        let value = token.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        HomeAssistantClient.setToken(value)
        token = ""
        saved = L.t("A token is saved.")
    }
}
