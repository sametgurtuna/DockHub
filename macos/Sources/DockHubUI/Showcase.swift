import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

// Vitrin: CI'daki gercek bir Mac'te (GitHub macOS sunucusu) uygulamayi acip dock'un, centigin, her widget'in
// her duzeninin, panellerin ve ayarlarin ekran goruntulerini ceker. Mac'i olmayanlar Mac'te nasil gorundugunu
// boyle gorur. Kullanim: DockHub --showcase <klasor> [--lang Turkish]
//
// Goruntuler /usr/sbin/screencapture ile alinir: uygulama bash'ten dogrudan calistirildiginda ekran kaydi izni
// sunucudaki bash'inkidir. Olmazsa pencere kendi kendini cizer (cacheDisplay), malzemeler o zaman duz gorunebilir.

extension EnvironmentValues {
    /// Vitrinde widget'in paneli kendiliginden acilir.
    @Entry var showcasePanel = false
}

private struct ShowcaseOpener: ViewModifier {
    @Environment(\.showcasePanel) private var on
    @Binding var open: Bool

    func body(content: Content) -> some View {
        content.task {
            guard on else { return }
            try? await Task.sleep(for: .milliseconds(700))
            open = true
        }
    }
}

extension View {
    /// Vitrin istediginde paneli acar; normal kullanimda hicbir sey yapmaz.
    func showcaseOpens(_ open: Binding<Bool>) -> some View { modifier(ShowcaseOpener(open: open)) }
}

@MainActor
public enum Showcase {
    private static var dir = URL(fileURLWithPath: "/tmp")
    private static var count = 0
    private static var log: [String] = []
    private static var model: DockModel?

    public static func run(dir path: String, store: SettingsStore, model: DockModel, settings: () -> SettingsWindowController?) async {
        dir = URL(fileURLWithPath: path, isDirectory: true)
        self.model = model
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        // Ne olursa olsun bir sure sonra kapanir; CI asili kalmasin.
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(9 * 60))
            note("zaman asimi")
            finish()
        }
        note("dil: \(L.code), ekran: \(NSScreen.main.map { "\(Int($0.frame.width))x\(Int($0.frame.height))" } ?? "-")")

        try? await Task.sleep(for: .seconds(3))
        await dock(store: store, model: model)
        await notch()
        for dark in [false, true] {
            setAppearance(dark: dark)
            for category in WidgetCatalog.categoryOrder { await wall(category, dark: dark) }
        }
        setAppearance(dark: true)
        await panels(dark: true)
        setAppearance(dark: false)
        await panels(dark: false)
        await desktop(store: store, model: model)
        await menuBar(store: store, model: model)
        sampleScene(store)
        if let controller = settings() {
            for dark in [false, true] {
                setAppearance(dark: dark)
                for page in [SettingsPage.gallery, .general, .windows, .about] { await settingsPage(controller, page, dark: dark) }
            }
            controller.window?.orderOut(nil)
        }
        finish()
    }

    private static func finish() {
        note("\(count) goruntu")
        try? log.joined(separator: "\n").appending("\n").write(to: dir.appendingPathComponent("showcase.log"), atomically: true, encoding: .utf8)
        NSApp.terminate(nil)
    }

    private static func note(_ text: String) {
        print("vitrin: \(text)")
        log.append(text)
    }

    private static func setAppearance(dark: Bool) {
        NSApp.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
    }

    // MARK: - Dock ve centik

    /// 1.5 widget'lariyla dolu bir dock (ikinci calistirmada yeniden eklenmez).
    private static func dock(store: SettingsStore, model: DockModel) async {
        let wanted: [(String, String?)] = [("clock", "digital"), ("weather", nil), ("sky", "moon"), ("crypto", "single"),
                                           ("sports", "score"), ("habits", "rings"), ("pet", "pet"), ("disk", "ring")]
        let present = Set(model.items.compactMap(\.widget))
        for (id, variant) in wanted where !present.contains(id) {
            let itemId = store.addWidget(id, variant: variant)
            if id == "weather" { setPlace(store, itemId, weather: true) }
            if id == "sky" { setPlace(store, itemId, weather: false) }
        }
        try? await Task.sleep(for: .seconds(7))
        for dark in [false, true] {
            setAppearance(dark: dark)
            try? await Task.sleep(for: .seconds(2))
            guard let screen = NSScreen.main else { return }
            let band = NSRect(x: screen.frame.minX, y: screen.frame.minY, width: screen.frame.width, height: 190)
            capture(region: band, name: "01-dock-\(dark ? "dark" : "light")")
        }
        // Dikey dock (1.5.1): sola alinir, sol serit cekilir, sonra yerine doner.
        store.update { $0.edge = .left }
        try? await Task.sleep(for: .seconds(4))
        if let screen = NSScreen.main {
            capture(region: NSRect(x: screen.frame.minX, y: screen.frame.minY, width: 160, height: screen.frame.height), name: "01-dock-left-dark")
        }
        store.update { $0.edge = .bottom }
        try? await Task.sleep(for: .seconds(4))
    }

    private static func setPlace(_ store: SettingsStore, _ itemId: String, weather: Bool) {
        store.update { config in
            guard let index = config.items.firstIndex(where: { $0.id == itemId }) else { return }
            config.items[index].settings = weather ? weatherSettings : placeSettings
        }
    }

    private static func notch() async {
        guard let screen = NSScreen.main else { return }
        let top = NSRect(x: screen.frame.midX - 420, y: screen.frame.maxY - 200, width: 840, height: 200)
        setAppearance(dark: false)
        NotchCenter.shared.show(NotchAlert(symbol: "soccerball", title: L.t("Goal for {0}!", "Galatasaray"),
                                           detail: "Galatasaray 2 - 1 Fenerbahçe", tint: .green, confetti: true, duration: 4))
        try? await Task.sleep(for: .seconds(1.2))
        capture(region: top, name: "02-notch-goal")
        try? await Task.sleep(for: .seconds(4))
        NotchCenter.shared.show(NotchAlert(symbol: "bitcoinsign.circle.fill", title: L.t("{0} is above {1}", "BTC", "$100,000"),
                                           detail: L.t("Now {0}", "$100,420"),
                                           tint: .orange, duration: 3))
        try? await Task.sleep(for: .seconds(1))
        capture(region: top, name: "02-notch-price")
        try? await Task.sleep(for: .seconds(3.5))
        NotchCenter.shared.setMeeting(NotchMeeting(title: "Design review", start: Date().addingTimeInterval(4 * 60),
                                                   joinURL: URL(string: "https://meet.google.com/abc-defg-hij")))
        try? await Task.sleep(for: .seconds(1.5))
        capture(region: top, name: "02-notch-meeting")
        NotchCenter.shared.setMeeting(nil)
        NotchCenter.shared.liveEnabled = true
        NotchCenter.shared.setTimer(startedAt: Date().addingTimeInterval(-95))
        try? await Task.sleep(for: .seconds(2.5))
        capture(region: top, name: "02-notch-timer")
        NotchCenter.shared.setTimer(startedAt: nil)
        NotchCenter.shared.liveEnabled = false
        try? await Task.sleep(for: .seconds(0.8))
    }

    // MARK: - Widget duvarlari

    private static let placeSettings: JSONValue = .object([
        "fromWeather": .bool(false),
        "place": .object(["cityName": .string("Istanbul"), "latitude": .number(41.01), "longitude": .number(28.97)]),
    ])
    private static let weatherSettings: JSONValue = .object([
        "latitude": .number(41.01), "longitude": .number(28.97), "place": .string("Istanbul"),
    ])

    /// Ornek ayarlar: yer isteyenlere Istanbul, ulkesi olana Turkiye.
    static func sampleItem(_ id: String, variant: String) -> DockItem {
        var item = DockItem.widget(id, variant: variant)
        switch id {
        case "weather": item.settings = weatherSettings
        case "air-quality", "sky": item.settings = placeSettings
        case "holidays": item.settings = .object(["country": .string("TR")])
        case "crypto": item.settings = .object(["coins": .string("BTC, ETH, SOL")])
        default: break
        }
        return item
    }

    private static func definitions(_ category: String) -> [WidgetDefinition] {
        WidgetRegistry.all.filter { $0.category == category && !$0.id.hasPrefix("web.") }
    }

    private static func wall(_ category: String, dark: Bool) async {
        let defs = definitions(category)
        guard !defs.isEmpty, let screen = NSScreen.main, let model else { return }
        let style = DockStyle(height: 64)
        let tiles = defs.flatMap { def in def.variants.map { (def, $0) } }
        let view = WallView(title: L.t(category), tiles: tiles.map { def, variant in
            WallTile(name: def.displayName, variant: def.variants.count > 1 ? variant.displayName : nil,
                     item: sampleItem(def.id, variant: variant.id))
        }, style: style, model: model)
        let width = min(1280, screen.visibleFrame.width - 40)
        let window = makeWindow(view.frame(width: width), size: NSSize(width: width, height: 200))
        let fitting = window.contentView?.fittingSize ?? NSSize(width: width, height: 600)
        let height = min(max(fitting.height, 200), screen.visibleFrame.height - 40)
        window.setFrame(NSRect(x: screen.visibleFrame.midX - width / 2, y: screen.visibleFrame.maxY - height - 20, width: width, height: height),
                        display: true)
        window.orderFrontRegardless()
        // Agdan gelen veriler (hava, haberler, kripto...) yuklensin; ikinci gecis onbellekten.
        try? await Task.sleep(for: .seconds(dark ? 2.5 : 5))
        let slug = category.lowercased().replacingOccurrences(of: " ", with: "-")
        capture(window: window, name: "03-\(slug)-\(dark ? "dark" : "light")")
        window.orderOut(nil)
    }

    // MARK: - Paneller

    private static func panels(dark: Bool) async {
        guard let screen = NSScreen.main, let model else { return }
        let style = DockStyle(height: 64)
        for category in WidgetCatalog.categoryOrder {
            for def in definitions(category) {
                let item = sampleItem(def.id, variant: def.defaultVariant)
                let view = WidgetHost(item: item, style: style, model: model)
                    .environment(\.showcasePanel, true)
                    .padding(12)
                    .frame(minWidth: 120, minHeight: 64)
                    .background(RoundedRectangle(cornerRadius: 18).fill(.regularMaterial))
                let window = makeWindow(view, size: NSSize(width: 320, height: 90))
                let size = window.contentView?.fittingSize ?? NSSize(width: 320, height: 90)
                window.setFrame(NSRect(x: screen.visibleFrame.midX - size.width / 2, y: screen.visibleFrame.minY + 30,
                                       width: size.width, height: size.height), display: true)
                window.orderFrontRegardless()
                try? await Task.sleep(for: .seconds(2.6))
                let popovers = NSApp.windows.filter { $0 !== window && $0.isVisible && String(describing: type(of: $0)).contains("Popover") }
                guard let popover = popovers.first else {
                    window.orderOut(nil)
                    continue
                }
                let region = window.frame.union(popover.frame).insetBy(dx: -16, dy: -16)
                capture(region: region, name: "04-panel-\(def.id)-\(dark ? "dark" : "light")")
                popovers.forEach { $0.orderOut(nil) }
                window.orderOut(nil)
                try? await Task.sleep(for: .milliseconds(300))
            }
        }
    }

    // MARK: - Masaustu ve menu cubugu (1.7)

    /// Masaustune uc widget karti; duzenleme modu da cekilir. Kartlar masaustu katmaninda durur, cekim icin
    /// kisayoldaki gibi pencerelerin ustune getirilir.
    private static func desktop(store: SettingsStore, model: DockModel) async {
        let wanted = ["clock", "weather", "habits"]
        for id in wanted where !model.items.contains(where: { $0.widget == id && $0.isOnDesktop }) {
            let itemId = store.addWidget(id, variant: nil, desktop: true)
            if id == "weather" { setPlace(store, itemId, weather: true) }
        }
        try? await Task.sleep(for: .seconds(6))
        guard let screen = NSScreen.main else { return }
        let desktops = DesktopWidgets.shared
        if !desktops.isRaised { desktops.toggleRaised() }
        for dark in [false, true] {
            setAppearance(dark: dark)
            try? await Task.sleep(for: .seconds(2))
            capture(region: screen.visibleFrame, name: "06-desktop-\(dark ? "dark" : "light")")
        }
        desktops.setEditing(true)
        try? await Task.sleep(for: .seconds(1.5))
        capture(region: screen.visibleFrame, name: "06-desktop-edit-dark")
        desktops.setEditing(false)
        if desktops.isRaised { desktops.toggleRaised() }
        setAppearance(dark: false)
        try? await Task.sleep(for: .seconds(1))
    }

    /// Menu cubugunda iki widget ve kontrol merkezi.
    private static func menuBar(store: SettingsStore, model: DockModel) async {
        let wanted: [(String, String?)] = [("crypto", "single"), ("weather", nil)]
        for (id, variant) in wanted where !model.items.contains(where: { $0.widget == id && $0.isOnMenuBar }) {
            let itemId = store.addWidget(id, variant: variant)
            if id == "weather" { setPlace(store, itemId, weather: true) }
            store.update { DesktopStacks.toMenuBar(&$0.items, itemId) }
        }
        try? await Task.sleep(for: .seconds(6))
        guard let screen = NSScreen.main else { return }
        let barHeight = max(screen.frame.maxY - screen.visibleFrame.maxY, 24)
        let bar = NSRect(x: screen.frame.maxX - 900, y: screen.frame.maxY - barHeight, width: 900, height: barHeight)
        for dark in [false, true] {
            setAppearance(dark: dark)
            try? await Task.sleep(for: .seconds(2))
            capture(region: bar, name: "07-menubar-\(dark ? "dark" : "light")")
            MenuBarWidgets.shared.toggleControlCenter()
            try? await Task.sleep(for: .seconds(2))
            let popovers = NSApp.windows.filter { $0.isVisible && String(describing: type(of: $0)).contains("Popover") }
            if let popover = popovers.first {
                let above = NSRect(x: popover.frame.minX, y: bar.minY, width: popover.frame.width, height: bar.height)
                capture(region: popover.frame.union(above).insetBy(dx: -16, dy: -16),
                        name: "07-control-center-\(dark ? "dark" : "light")")
            } else {
                note("kontrol merkezi acilmadi")
            }
            MenuBarWidgets.shared.toggleControlCenter()
            try? await Task.sleep(for: .seconds(0.8))
        }
        setAppearance(dark: false)
    }

    /// "Pencereler ve sahneler" sayfasi bos gorunmesin: ornek bir sahne.
    private static func sampleScene(_ store: SettingsStore) {
        guard store.config.scenes == nil else { return }
        var scene = DesktopScene(name: L.t("Work"), apps: [
            SceneApp(path: "/Applications/Safari.app", place: .leftTwoThirds),
            SceneApp(path: "/System/Applications/Utilities/Terminal.app", place: .rightThird),
        ], others: .minimize)
        scene.hotkey = "Ctrl+Alt+1"
        store.update { $0.scenes = [scene] }
    }

    // MARK: - Ayarlar

    private static func settingsPage(_ controller: SettingsWindowController, _ page: SettingsPage, dark: Bool) async {
        controller.show(page)
        try? await Task.sleep(for: .seconds(page == .gallery ? 2 : 1))
        guard let window = controller.window else { return }
        capture(window: window, name: "05-settings-\(page.rawValue)-\(dark ? "dark" : "light")")
    }

    // MARK: - Pencere ve cekim

    private static func makeWindow<V: View>(_ view: V, size: NSSize) -> NSWindow {
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = true
        window.level = .floating
        window.isReleasedWhenClosed = false
        window.contentView = NSHostingView(rootView: view)
        return window
    }

    private static func capture(window: NSWindow, name: String) {
        let url = dir.appendingPathComponent(name + ".png")
        if screencapture(["-x", "-o", "-l", String(window.windowNumber), url.path], url) { return }
        // Yedek: pencere kendini cizer.
        guard let view = window.contentView?.superview ?? window.contentView,
              let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { note("\(name): cekilemedi"); return }
        view.cacheDisplay(in: view.bounds, to: rep)
        if let png = rep.representation(using: .png, properties: [:]), (try? png.write(to: url)) != nil {
            count += 1
            note("\(name): cacheDisplay")
        }
    }

    /// Ekran koordinatlarinda (sol alt koken) bir bolge.
    private static func capture(region: NSRect, name: String) {
        guard let main = NSScreen.screens.first else { return }
        let r = region.intersection(main.frame)
        let top = main.frame.maxY - r.maxY
        let url = dir.appendingPathComponent(name + ".png")
        if !screencapture(["-x", "-R", "\(Int(r.minX)),\(Int(top)),\(Int(r.width)),\(Int(r.height))", url.path], url) {
            note("\(name): cekilemedi")
        }
    }

    private static func screencapture(_ arguments: [String], _ url: URL) -> Bool {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        process.arguments = arguments
        do {
            try process.run()
            process.waitUntilExit()
        } catch { return false }
        let size = (try? FileManager.default.attributesOfItem(atPath: url.path)[.size] as? Int) ?? 0
        guard process.terminationStatus == 0, size > 0 else { return false }
        count += 1
        note(url.lastPathComponent)
        return true
    }
}

private struct WallTile: Identifiable {
    let id = UUID()
    let name: String
    let variant: String?
    let item: DockItem
}

/// Bir kategorinin butun widget'lari, her duzeni dock gibi bir kapsulde, altinda adi.
private struct WallView: View {
    let title: String
    let tiles: [WallTile]
    let style: DockStyle
    @ObservedObject var model: DockModel

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(title).font(.title2.weight(.semibold))
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 260), spacing: 18, alignment: .top)], alignment: .leading, spacing: 18) {
                ForEach(tiles) { tile in
                    VStack(spacing: 6) {
                        WidgetHost(item: tile.item, style: style, model: model)
                            .padding(.horizontal, 12)
                            .frame(minWidth: 90, minHeight: style.height)
                            .background(RoundedRectangle(cornerRadius: style.cornerRadius).fill(.regularMaterial))
                            .overlay(RoundedRectangle(cornerRadius: style.cornerRadius).strokeBorder(Color.primary.opacity(0.08)))
                        Text(tile.variant.map { "\(tile.name) · \($0)" } ?? tile.name)
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity)
                }
            }
        }
        .padding(24)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            ZStack {
                Color(nsColor: .windowBackgroundColor)
                LinearGradient(colors: [Color(red: 0.25, green: 0.42, blue: 0.75), Color(red: 0.55, green: 0.35, blue: 0.7)],
                               startPoint: .topLeading, endPoint: .bottomTrailing)
                    .opacity(0.35)
            }
            .clipShape(RoundedRectangle(cornerRadius: 16)))
    }
}
