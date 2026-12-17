import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Masaustu sahneleri (1.7): acmak calismayan uygulamalari baslatir, her pencereyi yerine koyar (baslatilanlarin
/// penceresini `SceneMath.launchWait` kadar bekler) ve sahnede olmayan pencereleri birakir, kucultur ya da kapatir.
/// Kaydetmek acik pencerelerden bir sahne yapar. Windows karsiligi: Services/SceneService.cs.
@MainActor
public final class SceneRunner {
    public static let shared = SceneRunner()

    public var service: ConfigService?
    private var opening = false

    private init() {}

    public var scenes: [DesktopScene] { service?.config.scenes ?? [] }

    public func find(_ id: String) -> DesktopScene? { scenes.first { $0.id == id } }

    /// Erisilebilirlik izni yoksa ne icin gerektigini soyler ve Sistem Ayarlari'ni acmayi onerir.
    public static func askForPermission() {
        Accessibility.request()
        NotchCenter.shared.show(NotchAlert(symbol: "hand.raised.fill",
                                           title: L.t("DockHub needs the Accessibility permission"),
                                           detail: L.t("It moves and sizes the windows of other apps. Turn DockHub on in Privacy & Security › Accessibility."),
                                           tint: .orange, duration: 12, actionTitle: L.t("Open System Settings"),
                                           action: { Accessibility.openSettings() }))
    }

    // MARK: - Acmak

    public func open(_ scene: DesktopScene) {
        guard !opening else { return }
        guard Accessibility.isTrusted else { Self.askForPermission(); return }
        opening = true
        Task { @MainActor in
            await run(scene)
            opening = false
        }
    }

    private func run(_ scene: DesktopScene) async {
        Log.info("Sahne aciliyor: \(scene.name) (\(scene.apps.count) uygulama)")
        if let widgets = scene.widgets, let service {
            var items = service.config.items
            if SceneMath.applyWidgets(widgets, &items) {
                do {
                    try service.update { $0.items = items }
                    NotificationCenter.default.post(name: ConfigEvents.didChange, object: nil)
                } catch {
                    Log.error("Sahnenin widget'lari yazilamadi", error)
                }
            }
        }

        let windows = AXWindow.all()
        let assigned = SceneMath.assign(scene.apps, windows.map(\.path))
        var used: [AXWindow] = []
        var placed: [AXWindow] = []
        var pending: [SceneApp] = []
        for (i, app) in scene.apps.enumerated() {
            if assigned[i] >= 0 {
                let window = windows[assigned[i]]
                used.append(window)
                place(window, app)
                placed.append(window)
            } else if launch(app) {
                pending.append(app)
            }
        }

        if scene.others != .leave {
            for window in windows where !used.contains(where: { $0.same(window) })
                && !scene.apps.contains(where: { SceneMath.samePath($0.path, window.path) }) {
                if scene.others == .minimize { window.minimize() } else { window.close() }
            }
        }

        // Yeni baslatilan uygulamalarin pencereleri: her biri programinin ilk yeni penceresini alir.
        let deadline = Date().addingTimeInterval(SceneMath.launchWait)
        var late: [(AXWindow, SceneApp)] = []
        while !pending.isEmpty && Date() < deadline {
            try? await Task.sleep(for: .milliseconds(400))
            for window in AXWindow.all() where !used.contains(where: { $0.same(window) }) {
                guard let k = pending.firstIndex(where: { SceneMath.samePath($0.path, window.path) }) else { continue }
                let app = pending.remove(at: k)
                used.append(window)
                place(window, app)
                placed.append(window)
                late.append((window, app))
            }
        }
        if !pending.isEmpty {
            Log.info("Sahne \(scene.name): pencere gelmedi: \(pending.map { ($0.path as NSString).lastPathComponent }.joined(separator: ", "))")
        }
        // Uygulamalar yeni pencerelerini gorununce kendi son yerlerine geri goturur: bir kez daha yerlestirilir.
        if !late.isEmpty {
            try? await Task.sleep(for: .milliseconds(1200))
            for (window, app) in late { place(window, app) }
        }
        // Sahnenin ilk uygulamasi en one gelir.
        for window in placed.reversed() { window.raise() }
    }

    private func place(_ window: AXWindow, _ app: SceneApp) {
        guard let screen = ScreenGeometry.screen(named: app.display) else { return }
        let work = ScreenGeometry.work(screen)
        window.unminimize()
        window.setFrame(SceneMath.resolve(app, work) ?? work)
    }

    /// Mac'in baslatabildigi uygulamalar: var olan bir `.app` paketi (Windows'un kaydettigi .exe'ler atlanir).
    private func launch(_ app: SceneApp) -> Bool {
        guard app.path.hasSuffix(".app"), FileManager.default.fileExists(atPath: app.path) else { return false }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = false
        if let arguments = app.arguments { configuration.arguments = LaunchArguments.split(arguments) }
        NSWorkspace.shared.openApplication(at: URL(fileURLWithPath: app.path), configuration: configuration) { _, error in
            if let error { Log.error("Sahne uygulamasi acilamadi", error) }
        }
        return true
    }

    // MARK: - Kaydetmek

    /// Acik pencerelerden bir sahne: uygulamalari, ekranlari ve yerleri, ondeki pencere once.
    public func capture(name: String) -> DesktopScene {
        var scene = DesktopScene(name: name)
        let widgets = SceneMath.captureWidgets(service?.config.items ?? [])
        scene.widgets = widgets.isEmpty ? nil : widgets
        for window in AXWindow.all() where !window.isMinimized {
            guard let path = window.path, let frame = window.frame, let screen = ScreenGeometry.screen(of: frame) else { continue }
            let work = ScreenGeometry.work(screen)
            var app = SceneApp(path: path, display: screen.localizedName)
            SceneMath.capture(&app, frame: frame, work: work, maximized: window.isFullScreen || frame.near(work, tolerance: 16))
            scene.apps.append(app)
        }
        return scene
    }

    /// Sahneyi kaydeder (ayni kimlikteki sahnenin yerine).
    public func save(_ scene: DesktopScene, undo: String? = nil) {
        write(undo) { config in
            var list = config.scenes ?? []
            if let index = list.firstIndex(where: { $0.id == scene.id }) { list[index] = scene } else { list.append(scene) }
            config.scenes = list
        }
    }

    public func delete(_ id: String) {
        let name = find(id)?.name ?? ""
        write(L.t("Removed {0}", name)) { config in config.scenes = (config.scenes ?? []).filter { $0.id != id } }
    }

    private func write(_ undo: String?, _ change: (inout AppConfig) -> Void) {
        guard let service else { return }
        if let undo { service.history.push(service.config, undo) }
        do {
            try service.update(change)
            NotificationCenter.default.post(name: ConfigEvents.didChange, object: nil)
        } catch {
            Log.error("Sahne kaydedilemedi", error)
        }
    }
}
