import AppKit
import Combine
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Hizli baslatici: uygulamalar, DockHub ayar sayfalari, hesap, birim cevirme, web aramasi ve `?` ile asistan.
/// Windows karsiligi: Dock/LauncherWindow.cs ve Dock/LauncherSources.cs. Kisayolu "open-launcher" (varsayilan ⌥Space).
struct LauncherResult: Identifiable {
    enum Icon {
        case app(String)
        case symbol(String)
    }

    let id: String
    let title: String
    let subtitle: String
    let icon: Icon
    let score: Int
    /// true: calistiktan sonra baslatici acik kalir (asistana soru).
    var keepsOpen = false
    let run: @MainActor () -> Void
}

@MainActor
final class LauncherModel: ObservableObject {
    @Published var query = "" { didSet { if query != oldValue { refresh() } } }
    @Published private(set) var results: [LauncherResult] = []
    @Published var selection = 0
    /// Asistana sorulan son soru; yanit baslaticida, sorunun altinda gorunur.
    @Published private(set) var asked: String?
    /// Her acilista degisir; arama kutusu odagi yeniden alir.
    @Published private(set) var shownAt = Date()

    var openSettings: ((SettingsPage) -> Void)?
    var close: () -> Void = {}
    /// Gorunumun istedigi yukseklik; panel ust kenari yerinde kalarak buna uyar.
    var resize: (CGFloat) -> Void = { _ in }

    static let maxResults = 8

    func reset() {
        shownAt = Date()
        query = ""
        results = []
        selection = 0
        if !AssistantCenter.shared.busy { asked = nil }
    }

    func move(_ delta: Int) {
        guard !results.isEmpty else { return }
        selection = (selection + delta + results.count) % results.count
    }

    func runSelected() {
        guard results.indices.contains(selection) else { return }
        run(results[selection])
    }

    func run(_ result: LauncherResult) {
        result.run()
        if !result.keepsOpen { close() }
    }

    private func refresh() {
        let text = query.trimmingCharacters(in: .whitespaces)
        var list: [LauncherResult] = []
        if let question = LauncherAssistant.question(text) {
            list = assistantResults(question)
        } else if !text.isEmpty {
            list = calculation(text) + apps(text) + settingsPages(text) + scenes(text)
            list.sort { $0.score > $1.score }
            list = Array(list.prefix(Self.maxResults - 1))
            list.append(webSearch(text))
        }
        let previous = results.indices.contains(selection) ? results[selection].id : nil
        results = list
        selection = list.firstIndex { $0.id == previous } ?? 0
    }

    // MARK: Kaynaklar

    private func assistantResults(_ question: String) -> [LauncherResult] {
        let center = AssistantCenter.shared
        if let problem = center.notReady() {
            return [LauncherResult(id: "assistant-setup", title: L.t("Ask the assistant"), subtitle: problem, icon: .symbol("sparkles"),
                                   score: 1200) { [weak self] in self?.openSettings?(.assistant) }]
        }
        if question.isEmpty {
            return [LauncherResult(id: "assistant-empty", title: L.t("Ask the assistant"), subtitle: L.t("Type your question after the ?"),
                                   icon: .symbol("sparkles"), score: 1200, keepsOpen: true) {}]
        }
        return [LauncherResult(id: "assistant-ask", title: L.t("Ask: {0}", question), subtitle: L.t("The assistant answers here · Enter"),
                               icon: .symbol("sparkles"), score: 1200, keepsOpen: true) { [weak self] in self?.ask(question) }]
    }

    private func calculation(_ text: String) -> [LauncherResult] {
        let shown: String
        let symbol: String
        if let value = LauncherMath.evaluate(text) {
            shown = LauncherMath.format(value)
            symbol = "equal.circle"
        } else if let conversion = LauncherUnits.convert(text) {
            shown = LauncherUnits.format(conversion.value) + " " + conversion.to.symbol
            symbol = "arrow.left.arrow.right.circle"
        } else {
            return []
        }
        return [LauncherResult(id: "calc", title: shown, subtitle: L.t("Press Enter to copy the result"), icon: .symbol(symbol),
                               score: 1100) { Self.copy(shown) }]
    }

    private func apps(_ text: String) -> [LauncherResult] {
        AssistantMacTools.installedApps().compactMap { app -> LauncherResult? in
            let score = LauncherMatch.score(app.name, query: text)
            guard score > 0 else { return nil }
            let path = app.path
            return LauncherResult(id: "app:" + path, title: app.name, subtitle: L.t("App"), icon: .app(path), score: score * 10 + 5) {
                AppCatalog.activateOrLaunch(appAt: path)
            }
        }
    }

    private func settingsPages(_ text: String) -> [LauncherResult] {
        SettingsPage.allCases.compactMap { page -> LauncherResult? in
            let score = LauncherMatch.score(page.title, keywords: page.subtitle, query: text)
            guard score > 0 else { return nil }
            return LauncherResult(id: "settings:" + page.rawValue, title: page.title, subtitle: L.t("DockHub settings"),
                                  icon: .symbol(page.symbol), score: score * 10) { [weak self] in self?.openSettings?(page) }
        }
    }

    /// Masaustu sahneleri ("sahne" ya da "scene" hepsini listeler) ve bu masaustunu sahne olarak kaydetmek (1.7).
    private func scenes(_ text: String) -> [LauncherResult] {
        var list: [LauncherResult] = []
        for scene in SceneRunner.shared.scenes {
            let score = LauncherMatch.score(scene.name, keywords: "scene sahne szene escena", query: text)
            guard score > 0 else { continue }
            let id = scene.id
            list.append(LauncherResult(id: "scene:" + id, title: L.t("Open the {0} scene", scene.name),
                                       subtitle: L.t("Scene · {0} apps", String(scene.apps.count)),
                                       icon: .symbol("macwindow.on.rectangle"), score: score * 10 + 6) {
                if let current = SceneRunner.shared.find(id) { SceneRunner.shared.open(current) }
            })
        }
        let title = L.t("Save this desktop as a scene")
        let score = LauncherMatch.score(title, keywords: "scene sahne kaydet save desktop masaüstü szene escena", query: text)
        if score > 0 {
            list.append(LauncherResult(id: "scene-save", title: title, subtitle: L.t("DockHub command"),
                                       icon: .symbol("square.and.arrow.down"), score: score * 10) {
                guard Accessibility.isTrusted else { SceneRunner.askForPermission(); return }
                let runner = SceneRunner.shared
                let scene = runner.capture(name: L.t("Scene {0}", String(runner.scenes.count + 1)))
                guard !scene.apps.isEmpty else { return }
                runner.save(scene)
                NotchCenter.shared.show(NotchAlert(symbol: "macwindow.on.rectangle", title: L.t("Scene saved"),
                                                   detail: L.t("{0} with {1} apps. Rename it, change places or give it a shortcut in Settings › Windows and scenes.",
                                                               scene.name, String(scene.apps.count))))
            })
        }
        return list
    }

    private func webSearch(_ text: String) -> LauncherResult {
        LauncherResult(id: "web", title: L.t("Search the web for “{0}”", text), subtitle: "Google", icon: .symbol("magnifyingglass"), score: 0) {
            var parts = URLComponents(string: "https://www.google.com/search")!
            parts.queryItems = [URLQueryItem(name: "q", value: text)]
            if let url = parts.url { NSWorkspace.shared.open(url) }
        }
    }

    // MARK: Asistan

    private func ask(_ question: String) {
        asked = question
        query = ""
        AssistantCenter.shared.ask(question)
    }

    /// Baslatici asistan calisirken kapandiysa: onay ve yanit centikte gorunur.
    func closedWhileAsking() {
        guard asked != nil else { return }
        let center = AssistantCenter.shared
        if !center.pending.isEmpty { LauncherNotch.confirm() } else if center.busy { LauncherNotch.answerWhenDone() }
    }

    static func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }
}

/// Baslatici kapaliyken asistanin onay istegi ve yaniti, centikte.
@MainActor
enum LauncherNotch {
    private static var watcher: AnyCancellable?

    /// Bekleyen degisiklik: centikte "Allow"; uyari kapanana kadar izin verilmezse degisiklik yapilmaz.
    static func confirm() {
        let center = AssistantCenter.shared
        let lines = center.pending.map(AssistantTools.describe).joined(separator: "\n")
        let duration: TimeInterval = 30
        NotchCenter.shared.show(NotchAlert(symbol: "sparkles", title: L.t("The assistant wants to:"), detail: lines, duration: duration,
                                           actionTitle: L.t("Allow"), action: { center.decide(true) }))
        let waiting = center.pending
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(duration + 1))
            if !center.pending.isEmpty && center.pending == waiting { center.decide(false) }
        }
        answerWhenDone()
    }

    /// Asistan bitince son yanitini (ya da hatayi) centikte gosterir; "Copy" panoya alir.
    static func answerWhenDone() {
        let center = AssistantCenter.shared
        watcher = center.$busy.combineLatest(center.$pending)
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { busy, pending in
                MainActor.assumeIsolated {
                    if !pending.isEmpty {
                        LauncherNotch.watcher = nil
                        LauncherNotch.confirm()
                        return
                    }
                    guard !busy else { return }
                    LauncherNotch.watcher = nil
                    let answer = center.error ?? center.messages.last { $0.role == .assistant && !$0.text.isEmpty }?.text ?? ""
                    guard !answer.isEmpty else { return }
                    let shown = answer.count > 280 ? String(answer.prefix(280)) + "…" : answer
                    NotchCenter.shared.show(NotchAlert(symbol: "sparkles", title: L.t("Assistant"), detail: shown, duration: 20,
                                                       actionTitle: L.t("Copy"), action: { LauncherModel.copy(answer) }))
                }
            }
    }
}

/// Klavye odagi alabilen kenarliksiz panel.
private final class LauncherPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

@MainActor
public final class LauncherController: NSObject, NSWindowDelegate {
    public static let shared = LauncherController()

    let model = LauncherModel()
    private var panel: NSPanel?
    /// Gorunumun en son istedigi yukseklik.
    private var height = LauncherView.fieldHeight

    public var openSettings: ((SettingsPage) -> Void)? {
        get { model.openSettings }
        set { model.openSettings = newValue }
    }

    private override init() {
        super.init()
        model.close = { [weak self] in self?.hide() }
        model.resize = { [weak self] height in
            self?.height = height
            self?.fit(height)
        }
    }

    public var isVisible: Bool { panel?.isVisible ?? false }

    public func toggle() {
        isVisible ? hide() : show()
    }

    public func show() {
        let panel = self.panel ?? makePanel()
        model.reset()
        let screen = NSScreen.screens.first { NSMouseInRect(NSEvent.mouseLocation, $0.frame, false) } ?? NSScreen.main
        if let visible = screen?.visibleFrame {
            panel.setFrame(NSRect(x: visible.midX - 320, y: visible.maxY - visible.height * 0.2 - height, width: 640, height: height),
                           display: false)
        }
        // Kenarliksiz, etkinlestirmeyen panel: ondeki uygulama etkin kalir, yazilanlar baslaticiya gelir.
        panel.makeKeyAndOrderFront(nil)
    }

    public func hide() {
        guard let panel, panel.isVisible else { return }
        panel.orderOut(nil)
        model.closedWhileAsking()
    }

    /// Ust kenar sabit, yukseklik icerige gore.
    private func fit(_ height: CGFloat) {
        guard let panel else { return }
        var frame = panel.frame
        guard abs(frame.height - height) > 0.5 else { return }
        frame.origin.y = frame.maxY - height
        frame.size.height = height
        panel.setFrame(frame, display: true)
    }

    public func windowDidResignKey(_ notification: Notification) {
        hide()
    }

    private func makePanel() -> NSPanel {
        let panel = LauncherPanel(contentRect: NSRect(x: 0, y: 0, width: 640, height: 420),
                                  styleMask: [.borderless, .nonactivatingPanel, .fullSizeContentView], backing: .buffered, defer: true)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.isMovableByWindowBackground = false
        panel.hidesOnDeactivate = false
        panel.delegate = self
        let host = NSHostingView(rootView: LauncherView(model: model, center: AssistantCenter.shared))
        host.autoresizingMask = [.width, .height]
        panel.contentView = host
        self.panel = panel
        return panel
    }
}

// MARK: - Gorunum

struct LauncherView: View {
    @ObservedObject var model: LauncherModel
    @ObservedObject var center: AssistantCenter
    @FocusState private var focused: Bool

    var body: some View {
        VStack(spacing: 0) {
            field
            if model.asked != nil || !model.results.isEmpty { Divider().opacity(0.5) }
            if model.asked != nil && model.query.isEmpty { answer } else { list }
            Spacer(minLength: 0)
        }
        .frame(width: 640, height: panelHeight, alignment: .top)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(.regularMaterial)
                .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).strokeBorder(Color.primary.opacity(0.12)))
        )
        .clipShape(RoundedRectangle(cornerRadius: 18, style: .continuous))
        .onAppear {
            focused = true
            model.resize(panelHeight)
        }
        .onChange(of: panelHeight) { _, height in model.resize(height) }
        .onReceive(model.$shownAt) { _ in focused = true }
    }

    static let fieldHeight: CGFloat = 60

    /// Icerige gore yukseklik: arama kutusu, sonuclar (satir 46 + aralik 2, cevrede 6) ya da asistanin yaniti.
    private var panelHeight: CGFloat {
        if model.asked != nil && model.query.isEmpty { return 420 }
        let count = CGFloat(model.results.count)
        return Self.fieldHeight + (count == 0 ? 0 : 1 + 12 + count * 46 + (count - 1) * 2)
    }

    private var field: some View {
        HStack(spacing: 12) {
            Image(systemName: model.query.hasPrefix("?") ? "sparkles" : "magnifyingglass")
                .font(.system(size: 20, weight: .medium))
                .foregroundStyle(.secondary)
            TextField(L.t("Search apps and settings, calculate, or type ? to ask"), text: $model.query)
                .textFieldStyle(.plain)
                .font(.system(size: 22))
                .focused($focused)
                .onSubmit { model.runSelected() }
                .onKeyPress(.upArrow) { model.move(-1); return .handled }
                .onKeyPress(.downArrow) { model.move(1); return .handled }
                .onKeyPress(.escape) {
                    if model.query.isEmpty { model.close() } else { model.query = "" }
                    return .handled
                }
        }
        .padding(.horizontal, 18)
        .frame(height: Self.fieldHeight)
    }

    private var list: some View {
        VStack(spacing: 2) {
            ForEach(Array(model.results.enumerated()), id: \.element.id) { index, result in
                row(result, selected: index == model.selection)
                    .contentShape(Rectangle())
                    .onTapGesture { model.run(result) }
                    .onHover { if $0 { model.selection = index } }
            }
        }
        .padding(6)
    }

    private func row(_ result: LauncherResult, selected: Bool) -> some View {
        HStack(spacing: 12) {
            icon(result.icon)
                .frame(width: 32, height: 32)
            VStack(alignment: .leading, spacing: 1) {
                Text(result.title).font(.system(size: 14, weight: .medium)).lineLimit(1)
                Text(result.subtitle).font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(1)
            }
            Spacer()
            if selected {
                Image(systemName: "return").font(.system(size: 11, weight: .semibold)).foregroundStyle(.secondary)
            }
        }
        .padding(.horizontal, 10)
        .frame(height: 46)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(selected ? Color.accentColor.opacity(0.22) : .clear))
    }

    @ViewBuilder private func icon(_ icon: LauncherResult.Icon) -> some View {
        switch icon {
        case .app(let path):
            if let image = AppCatalog.icon(forAppAt: path) {
                Image(nsImage: image).resizable().interpolation(.high)
            } else {
                Image(systemName: "app").font(.system(size: 20))
            }
        case .symbol(let name):
            Image(systemName: name)
                .font(.system(size: 17, weight: .medium))
                .foregroundStyle(Color.accentColor)
                .frame(width: 32, height: 32)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.accentColor.opacity(0.14)))
        }
    }

    // MARK: Asistanin yaniti

    private var answer: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    if let asked = model.asked {
                        Text(asked).font(.system(size: 13, weight: .semibold)).foregroundStyle(.secondary)
                    }
                    Text(reply).font(.system(size: 14)).textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    if !center.pending.isEmpty { confirm }
                    controls.id("end")
                }
                .padding(18)
            }
            .onChange(of: reply) { proxy.scrollTo("end", anchor: .bottom) }
        }
    }

    /// Bu sorunun yaniti: akan metin, hata ya da son asistan mesaji.
    private var reply: String {
        if let error = center.error { return error }
        if !center.streaming.isEmpty { return center.streaming }
        if center.busy && center.pending.isEmpty { return L.t("Thinking…") }
        return center.messages.last { $0.role == .assistant && !$0.text.isEmpty }?.text ?? ""
    }

    private var confirm: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(L.t("DockHub will:")).font(.callout.weight(.semibold))
            ForEach(Array(center.pending.enumerated()), id: \.offset) { _, call in
                Label(AssistantTools.describe(call), systemImage: "checkmark.circle").font(.callout)
            }
            Text(L.t("You can undo it afterwards.")).font(.caption).foregroundStyle(.secondary)
            HStack {
                Spacer()
                Button(L.t("Cancel")) { center.decide(false) }
                Button(L.t("Do it")) { center.decide(true) }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 10).strokeBorder(Color.accentColor.opacity(0.5)))
    }

    private var controls: some View {
        HStack(spacing: 8) {
            if center.busy {
                Button(L.t("Stop")) { center.stop() }
            } else {
                Button(L.t("Copy")) { LauncherModel.copy(reply) }.disabled(reply.isEmpty)
                if center.canUndo { Button(L.t("Undo")) { center.undoLast() } }
            }
            Spacer()
            Text(L.t("Type ? and another question")).font(.caption).foregroundStyle(.secondary)
        }
    }
}
