import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Asistan (1.6). Windows karsiligi: Services/AssistantService.cs ve AssistantToolRunner.cs.
///
/// Kullanicinin sectigi saglayiciya kendi anahtariyla (Anahtar Zinciri) ya da bu Mac'teki bir modele (Ollama,
/// LM Studio) baglanir, yaniti akitarak gosterir, DockHub araclarini kullanici onayladiktan sonra calistirir ve son
/// sorunun degisikliklerini geri alabilir. Ayarlar > Asistan acik degilse hicbir sey disari gitmez.
@MainActor
public final class AssistantCenter: ObservableObject {
    public static let shared = AssistantCenter()

    private struct History: Codable { var messages: [AssistantMessage] = [] }

    @Published public private(set) var messages: [AssistantMessage] = []
    /// Su an akan yanit (tamamlaninca mesajlara eklenir).
    @Published public private(set) var streaming = ""
    @Published public private(set) var busy = false
    /// Son sorunun hatasi; bir sonraki soruya kadar sohbette gorunur.
    @Published public private(set) var error: String?
    /// Kullanicinin onayini bekleyen cagrilar; bekleyen yoksa bos.
    @Published public private(set) var pending: [AssistantToolCall] = []
    @Published public private(set) var canUndo = false

    /// Ayarlar penceresinin yazma yolu; AppDelegate baglar.
    public var store: SettingsStore?
    /// Ayarlar penceresini bir sayfada acar; AppDelegate baglar.
    public var openSettings: ((SettingsPage) -> Void)?

    private var running: Task<Void, Never>?
    private var decision: CheckedContinuation<Bool, Never>?
    private var lastUndo: [@MainActor () -> Void] = []

    private static var historyURL: URL { AppPaths.dataDir.appendingPathComponent("assistant-chat.json") }

    private init() {
        messages = JSONStore.load(History.self, from: Self.historyURL)?.messages ?? []
    }

    var config: AppConfig { store?.service.config ?? AppConfig() }

    public static func key(_ provider: AssistantProvider) -> String? { KeychainStore.get(AssistantWire.secretName(provider)) }

    /// Asistan neden henuz cevap veremez (kapali ya da anahtar yok); verebiliyorsa nil.
    func notReady() -> String? {
        let config = config
        if !config.assistantEnabled { return L.t("The assistant is off. Turn it on in Settings › Assistant.") }
        if AssistantWire.needsKey(config.assistantProvider), (Self.key(config.assistantProvider) ?? "").isEmpty {
            return L.t("Add your API key in Settings › Assistant.")
        }
        return nil
    }

    private func save() {
        do { try JSONStore.save(History(messages: messages), to: Self.historyURL) }
        catch { Log.error("Asistan sohbeti kaydedilemedi", error) }
    }

    // MARK: - Ag

    /// Hata yaniti duz sozlerle: yanlis anahtar ve bulunamayan model neyin duzeltilecegini soyler.
    static func explain(_ status: Int, _ message: String?, model: String) -> String {
        switch status {
        case 401, 403: return L.t("The provider didn't accept the API key.")
        case 404: return L.t("Model not found: {0}", message ?? model)
        case 429: return L.t("Too many requests or no credit left. Try again later.")
        case 500...: return L.t("The provider is having trouble ({0}). Try again later.", status)
        default: return message ?? L.t("The request failed ({0}).", status)
        }
    }

    /// Bir yaniti akitir; her parca `onEvent`e gider. Iptal edilirse CancellationError atar.
    static func stream(_ config: AppConfig, system: String, messages: [AssistantMessage], tools: [AssistantToolSpec],
                       onEvent: (AssistantEvent) -> Void) async throws {
        let provider = config.assistantProvider
        if AssistantCli.isCli(provider) {
            try await AssistantCliRunner.stream(provider, chosen: config.assistantAddress, model: config.assistantModel,
                                                system: system, messages: messages, tools: tools, onEvent: onEvent)
            return
        }
        let spec = AssistantWire.chat(provider, address: config.assistantAddress, key: key(provider), model: config.assistantModel,
                                      system: system, messages: messages, tools: tools)
        guard let url = URL(string: spec.url) else {
            onEvent(.failed(L.t("Couldn't connect: {0}", spec.url)))
            return
        }
        var request = URLRequest(url: url, timeoutInterval: 180)
        request.httpMethod = "POST"
        request.httpBody = Data(spec.body.utf8)
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        for (name, value) in spec.headers { request.setValue(value, forHTTPHeaderField: name) }

        let bytes: URLSession.AsyncBytes
        let response: URLResponse
        do {
            (bytes, response) = try await URLSession.shared.bytes(for: request)
        } catch let error as URLError where error.code == .cancelled {
            throw CancellationError()
        } catch {
            onEvent(.failed(AssistantWire.isLocal(provider, config.assistantAddress)
                ? L.t("Couldn't reach {0}. Is it running?", AssistantWire.address(provider, config.assistantAddress))
                : L.t("Couldn't connect: {0}", error.localizedDescription)))
            return
        }
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if !(200..<300).contains(status) {
            var body = Data()
            for try await byte in bytes {
                body.append(byte)
                if body.count > 65_536 { break }
            }
            let model = config.assistantModel.isEmpty ? AssistantWire.defaultModel(provider) : config.assistantModel
            onEvent(.failed(explain(status, AssistantWire.errorMessage(String(decoding: body, as: UTF8.self)), model: model)))
            return
        }
        let parser = AssistantWire.parser(provider)
        do {
            for try await line in bytes.lines {
                try Task.checkCancellation()
                for event in parser.feed(line) { onEvent(event) }
                if parser.isDone { break }
            }
        } catch let error as URLError where error.code == .cancelled {
            throw CancellationError()
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            onEvent(.failed(L.t("Couldn't connect: {0}", error.localizedDescription)))
            return
        }
        for event in parser.finish() { onEvent(event) }
    }

    /// Saglayicinin sundugu modeller (ayarlardaki liste icin).
    static func models(_ provider: AssistantProvider, address: String, key: String?) async throws -> [String] {
        let spec = AssistantWire.models(provider, address: address, key: key)
        guard let url = URL(string: spec.url) else { return [] }
        var request = URLRequest(url: url, timeoutInterval: 10)
        for (name, value) in spec.headers { request.setValue(value, forHTTPHeaderField: name) }
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        let body = String(decoding: data, as: UTF8.self)
        if !(200..<300).contains(status) {
            throw NSError(domain: "DockHub", code: status,
                          userInfo: [NSLocalizedDescriptionKey: explain(status, AssistantWire.errorMessage(body), model: "")])
        }
        return AssistantWire.parseModels(provider, body)
    }

    /// Tek kelimelik bir yanit ister; calistiysa nil, yoksa ne ters gitti.
    func test() async -> String? {
        let config = config
        var text = ""
        var failure: String?
        do {
            try await Self.stream(config, system: "Reply with the single word: ready", messages: [.user("Are you there?")], tools: []) { event in
                switch event {
                case .text(let delta): text += delta
                case .failed(let message): failure = message
                default: break
                }
            }
        } catch {
            return L.t("No answer in time.")
        }
        if let failure { return failure }
        return text.isEmpty ? L.t("The model answered with nothing.") : nil
    }

    /// Araclarsiz, duz metin tek yanit (gunluk ozet). Basarisizsa nil.
    func complete(system: String, prompt: String) async -> String? {
        var text = ""
        var failed = false
        do {
            try await Self.stream(config, system: system, messages: [.user(prompt)], tools: []) { event in
                switch event {
                case .text(let delta): text += delta
                case .failed(let message):
                    Log.info("Asistan: \(message)")
                    failed = true
                default: break
                }
            }
        } catch {
            return nil
        }
        let result = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return failed || result.isEmpty ? nil : result
    }

    // MARK: - Sohbet

    /// Soruyu gonderir ve model arac cagirdikca devam eder: okuyan araclar hemen calisir, degisiklikler kullanicinin
    /// onayini (`decide`) bekler. `AssistantLogic.maxToolRounds` turdan sonra durur.
    public func ask(_ question: String) {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !busy, !question.isEmpty else { return }
        error = notReady()
        if error != nil { return }
        busy = true
        canUndo = false
        lastUndo.removeAll()
        messages.append(.user(question))
        running = Task { await self.converse() }
    }

    private func converse() async {
        let tools = AssistantTools.supported(AssistantMacTools.supported)
        do {
            for _ in 0..<AssistantLogic.maxToolRounds {
                try Task.checkCancellation()
                var calls: [AssistantToolCall] = []
                var raw: String?
                var failure: String?
                streaming = ""
                try await Self.stream(config, system: AssistantMacTools.systemPrompt(config), messages: AssistantLogic.window(messages),
                                      tools: tools) { event in
                    switch event {
                    case .text(let delta): streaming += delta
                    case .toolCall(let call): calls.append(call)
                    case .done(_, let r): raw = r
                    case .failed(let message): failure = message
                    }
                }
                if let failure {
                    error = failure
                    break
                }
                messages.append(AssistantMessage(role: .assistant, text: streaming.trimmingCharacters(in: .whitespacesAndNewlines),
                                                 toolCalls: calls, raw: raw))
                streaming = ""
                if calls.isEmpty { break }

                var allowed = true
                let asking = calls.filter { AssistantTools.needsConfirmation($0.name) }
                if !asking.isEmpty {
                    pending = asking
                    allowed = await withTaskCancellationHandler {
                        await withCheckedContinuation { continuation in self.decision = continuation }
                    } onCancel: {
                        Task { @MainActor in AssistantCenter.shared.decide(false) }
                    }
                    pending = []
                }
                for call in calls {
                    if !allowed && AssistantTools.needsConfirmation(call.name) {
                        messages.append(.toolResult(call, "The user declined this change.", error: true))
                        continue
                    }
                    let outcome = await AssistantMacTools.run(call, center: self)
                    if let undo = outcome.undo { lastUndo.append(undo) }
                    messages.append(.toolResult(call, outcome.result, error: outcome.error))
                }
                if !allowed { break }
            }
        } catch {
            self.error = L.t("Stopped.")
        }
        let rest = streaming.trimmingCharacters(in: .whitespacesAndNewlines)
        if !rest.isEmpty { messages.append(AssistantMessage(role: .assistant, text: rest)) }
        streaming = ""
        pending = []
        decision = nil
        running = nil
        busy = false
        canUndo = !lastUndo.isEmpty
        save()
    }

    /// Kullanicinin bekleyen cagrilara cevabi.
    public func decide(_ allow: Bool) {
        let continuation = decision
        decision = nil
        continuation?.resume(returning: allow)
    }

    public func stop() {
        running?.cancel()
        decide(false)
    }

    /// Son sorunun degisikliklerini, en yenisinden baslayarak geri alir.
    public func undoLast() {
        for undo in lastUndo.reversed() { undo() }
        lastUndo.removeAll()
        canUndo = false
        messages.append(AssistantMessage(role: .assistant, text: L.t("Undone.")))
        save()
    }

    /// Sohbeti siler (diskten de).
    public func clear() {
        if busy { stop() }
        messages = []
        lastUndo.removeAll()
        canUndo = false
        error = nil
        save()
    }
}

// MARK: - Araclar

/// Asistanin Mac'te kullanabildigi araclar. Windows'taki karanlik mod, odak ve sahne araclari Mac'te henuz yok;
/// model onlari hic gormez.
@MainActor
enum AssistantMacTools {
    static let supported = [
        AssistantTools.setDockPosition, AssistantTools.setAutoHide, AssistantTools.setDarkMode, AssistantTools.setVolume, AssistantTools.setMute,
        AssistantTools.openApp, AssistantTools.pinApp, AssistantTools.unpinApp, AssistantTools.switchProfile,
        AssistantTools.openScene, AssistantTools.addReminder, AssistantTools.listReminders,
    ]

    struct Outcome {
        let result: String
        var error = false
        var undo: (@MainActor () -> Void)?
    }

    static func systemPrompt(_ config: AppConfig) -> String {
        let pinned = config.items.filter { $0.kind == .app }.compactMap { item -> String? in
            guard let path = item.path else { return item.name }
            return item.name ?? AppCatalog.displayName(forAppAt: path)
        }
        return AssistantLogic.systemPrompt(now: Date(), languageCode: L.code, platform: "macOS",
                                           profiles: config.profiles.map(\.name), scenes: (config.scenes ?? []).map(\.name),
                                           pinnedApps: pinned)
    }

    // ---- Uygulamalar

    private static var appCache: (at: Date, apps: [(name: String, path: String)])?

    /// Kurulu uygulamalar (Uygulamalar klasorleri), 10 dakika onbellekte.
    static func installedApps() -> [(name: String, path: String)] {
        if let cache = appCache, Date().timeIntervalSince(cache.at) < 600 { return cache.apps }
        let fm = FileManager.default
        let roots = ["/Applications", "/Applications/Utilities", "/System/Applications", "/System/Applications/Utilities",
                     NSHomeDirectory() + "/Applications"]
        var apps: [(name: String, path: String)] = []
        var seen = Set<String>()
        for root in roots {
            guard let names = try? fm.contentsOfDirectory(atPath: root) else { continue }
            for name in names where name.hasSuffix(".app") {
                let path = root + "/" + name
                let display = AppCatalog.displayName(forAppAt: path)
                if seen.insert(display.lowercased()).inserted { apps.append((display, path)) }
            }
        }
        appCache = (Date(), apps)
        return apps
    }

    private static func findApp(_ query: String?) -> (name: String, path: String)? {
        let apps = installedApps()
        guard let name = AssistantTools.bestMatch(apps.map(\.name), query) else { return nil }
        return apps.first { $0.name == name }
    }

    // ---- Hatirlaticilar

    private struct SavedReminder: Codable { var id: String; var text: String; var at: Date }
    private static var remindersURL: URL { AppPaths.dataDir.appendingPathComponent("assistant-reminders.json") }

    private static func savedReminders() -> [SavedReminder] {
        (JSONStore.load([SavedReminder].self, from: remindersURL) ?? []).filter { $0.at > Date() }
    }

    private static func saveReminders(_ list: [SavedReminder]) {
        try? JSONStore.save(list, to: remindersURL)
    }

    /// Bugunun hatirlaticilari: Hatirlatici widget'larindaki gunluk saatler ve asistanin kurdugu tek seferlikler.
    static func remindersToday(_ config: AppConfig) -> [String] {
        var lines: [String] = []
        for item in config.items where item.widget == "reminders" {
            guard case .array(let list)? = item.setting("reminders") else { continue }
            for value in list {
                guard case .object(let o) = value, case .string(let text)? = o["text"], case .string(let time)? = o["time"] else { continue }
                lines.append("\(time) \(text)")
            }
        }
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm"
        for saved in savedReminders() where Calendar.current.isDateInToday(saved.at) {
            lines.append("\(formatter.string(from: saved.at)) \(saved.text)")
        }
        return lines.sorted()
    }

    // ---- Calistirma

    static func run(_ call: AssistantToolCall, center: AssistantCenter) async -> Outcome {
        guard let store = center.store else { return Outcome(result: "DockHub isn't ready.", error: true) }
        let a = AssistantTools.args(call)
        let config = store.service.config
        switch call.name {
        case AssistantTools.setDockPosition:
            guard let edge = AssistantTools.edge(AssistantTools.string(a, "edge")) else { return Outcome(result: "Unknown edge.", error: true) }
            let old = config.edge
            store.update { $0.edge = edge }
            return Outcome(result: "The dock is now at the \(edge.rawValue.lowercased()).", undo: { store.update { $0.edge = old } })

        case AssistantTools.setAutoHide:
            let on = AssistantTools.boolean(a, "on") ?? true
            let old = config.autoHide
            store.update { $0.autoHide = on }
            return Outcome(result: on ? "Auto-hide is on." : "Auto-hide is off.", undo: { store.update { $0.autoHide = old } })

        case AssistantTools.setDarkMode:
            let dark = AssistantTools.boolean(a, "dark") ?? true
            let old = SystemControls.isDark
            guard SystemControls.setDark(dark) else {
                return Outcome(result: "macOS didn't let DockHub change the appearance (Automation permission for System Events).", error: true)
            }
            return Outcome(result: dark ? "Dark mode is on." : "Light mode is on.", undo: { SystemControls.setDark(old) })

        case AssistantTools.setVolume:
            guard let device = AudioDevices.defaultOutputID() else { return Outcome(result: "No speaker found.", error: true) }
            let percent = min(max(AssistantTools.integer(a, "percent") ?? 50, 0), 100)
            let old = AudioDevices.volume(of: device)
            AudioDevices.setVolume(Float(percent) / 100, of: device)
            return Outcome(result: "The volume is \(percent)%.", undo: { if let old { AudioDevices.setVolume(old, of: device) } })

        case AssistantTools.setMute:
            guard let device = AudioDevices.defaultOutputID() else { return Outcome(result: "No speaker found.", error: true) }
            let on = AssistantTools.boolean(a, "on") ?? true
            let old = AudioDevices.isMuted(device)
            AudioDevices.setMuted(on, of: device)
            return Outcome(result: on ? "Muted." : "Unmuted.", undo: { if let old { AudioDevices.setMuted(old, of: device) } })

        case AssistantTools.openApp:
            guard let app = findApp(AssistantTools.string(a, "name")) else { return Outcome(result: "No installed app with that name.", error: true) }
            AppCatalog.activateOrLaunch(appAt: app.path)
            return Outcome(result: "Opened \(app.name).")

        case AssistantTools.pinApp:
            guard let app = findApp(AssistantTools.string(a, "name")) else { return Outcome(result: "No installed app with that name.", error: true) }
            if config.items.contains(where: { $0.path == app.path }) { return Outcome(result: "\(app.name) is already on the dock.") }
            let item = DockItem.app(app.path)
            store.update { $0.items.append(item) }
            return Outcome(result: "Pinned \(app.name).", undo: { store.update { $0.items.removeAll { $0.id == item.id } } })

        case AssistantTools.unpinApp:
            let pinned = config.items.filter { $0.kind == .app && $0.path != nil }
            let names = pinned.map { $0.name ?? AppCatalog.displayName(forAppAt: $0.path!) }
            guard let name = AssistantTools.bestMatch(names, AssistantTools.string(a, "name")),
                  let index = names.firstIndex(of: name) else { return Outcome(result: "That app isn't on the dock.", error: true) }
            let item = pinned[index]
            guard let position = config.items.firstIndex(where: { $0.id == item.id }) else { return Outcome(result: "That app isn't on the dock.", error: true) }
            store.update { $0.items.removeAll { $0.id == item.id } }
            return Outcome(result: "Removed \(name) from the dock.", undo: {
                store.update { c in c.items.insert(item, at: min(position, c.items.count)) }
            })

        case AssistantTools.openScene:
            let scenes = config.scenes ?? []
            guard let name = AssistantTools.bestMatch(scenes.map(\.name), AssistantTools.string(a, "name")),
                  let scene = scenes.first(where: { $0.name == name }) else {
                return Outcome(result: "No scene with that name.", error: true)
            }
            guard Accessibility.isTrusted else {
                SceneRunner.askForPermission()
                return Outcome(result: "DockHub needs the Accessibility permission to place windows; the user was asked for it.", error: true)
            }
            SceneRunner.shared.open(scene)
            return Outcome(result: "Opened the scene \(name).")

        case AssistantTools.switchProfile:
            guard let name = AssistantTools.bestMatch(config.profiles.map(\.name), AssistantTools.string(a, "name")),
                  let profile = config.profiles.first(where: { $0.name == name }) else {
                return Outcome(result: "No profile with that name.", error: true)
            }
            let old = config.activeProfileId
            store.switchProfile(profile.id)
            return Outcome(result: "Switched to \(name).", undo: { if let old { store.switchProfile(old) } })

        case AssistantTools.addReminder:
            guard let text = AssistantTools.string(a, "text") else { return Outcome(result: "The reminder needs a text.", error: true) }
            guard let at = AssistantTools.parseTime(AssistantTools.string(a, "at")), at > Date() else {
                return Outcome(result: "The time is missing or already past.", error: true)
            }
            let saved = SavedReminder(id: "assistant-" + DockItem.newId(), text: text, at: at)
            Notifier.gonder(baslik: L.t("Reminder"), metin: text, after: at.timeIntervalSinceNow, kalici: true, id: saved.id)
            saveReminders(savedReminders() + [saved])
            return Outcome(result: "Reminder set for \(AssistantLogic.invariantTime(at)).", undo: {
                Notifier.iptal(id: saved.id)
                saveReminders(savedReminders().filter { $0.id != saved.id })
            })

        case AssistantTools.listReminders:
            var lines = savedReminders().sorted { $0.at < $1.at }.map { "\(AssistantLogic.invariantTime($0.at)) \($0.text)" }
            for item in config.items where item.widget == "reminders" {
                guard case .array(let list)? = item.setting("reminders") else { continue }
                for value in list {
                    guard case .object(let o) = value, case .string(let text)? = o["text"], case .string(let time)? = o["time"] else { continue }
                    lines.append("every day \(time) \(text)")
                }
            }
            return Outcome(result: lines.isEmpty ? "No reminders." : lines.joined(separator: "\n"))

        default:
            return Outcome(result: "This tool isn't available on the Mac.", error: true)
        }
    }
}
