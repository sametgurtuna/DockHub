import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Menu cubugu (1.7): Windows'taki ust cubugun (`surface: "bar"`) widget'lari macOS'un menu cubugunda birer
/// NSStatusItem olur; tiklayinca kendi paneli acilir. Ayrica tek bir DockHub ogesi kontrol merkezini acar
/// (`hideControlCenterButton` ile gizlenir). Windows karsiligi: Dock/TopBar*.cs ve Dock/ControlCenter*.cs.
@MainActor
public final class MenuBarWidgets: NSObject {
    public static let shared = MenuBarWidgets()

    /// Menu cubugu yuksekligine sigan icerik yuksekligi.
    static let contentHeight: CGFloat = 22

    private var service: ConfigService?
    private var model: DockModel?
    private var signature = Data()
    private var order: [String] = []
    private var statusItems: [NSStatusItem] = []
    private var controlItem: NSStatusItem?
    private var controlPopover: NSPopover?

    public var openSettings: (SettingsPage) -> Void = { _ in }
    public var switchProfile: (String) -> Void = { _ in }

    private override init() {}

    public func start(service: ConfigService) {
        self.service = service
        apply()
    }

    /// Menu cubugunu config'e esitler. Sira ya da gorunum degisince ogeler yeniden kurulur (menu cubugu ogelerin
    /// sirasini eklenis sirasina gore tutar); yalniz widget ayari degisince model tazelenir.
    public func apply() {
        guard let service else { return }
        let config = service.config
        let layout = config.layoutSignature()
        let wanted = config.items.filter(\.isOnMenuBar)
        let ids = wanted.map(\.id)
        if model == nil || layout != signature || ids != order {
            statusItems.forEach { NSStatusBar.system.removeStatusItem($0) }
            statusItems.removeAll()
            let model = DockModel(config: config, items: config.items, service: service)
            self.model = model
            signature = layout
            order = ids
            // Yeni oge oncekilerin soluna eklenir: sondan baslayinca config'teki ilk widget en solda kalir.
            for item in wanted.reversed() { statusItems.append(makeItem(item.id, model: model)) }
        } else {
            model?.reload(config.items)
        }
        updateControlCenter(config)
    }

    private func makeItem(_ id: String, model: DockModel) -> NSStatusItem {
        let status = NSStatusBar.system.statusItem(withLength: 24)
        status.autosaveName = "DockHub.widget." + id
        let view = MenuBarItemView(itemId: id, model: model) { width in
            if abs(status.length - width) > 0.5 { status.length = width }
        }
        let host = NSHostingView(rootView: view)
        if let button = status.button {
            host.frame = button.bounds
            host.autoresizingMask = [.width, .height]
            button.addSubview(host)
        }
        return status
    }

    // MARK: - Kontrol merkezi

    private func updateControlCenter(_ config: AppConfig) {
        if config.hideControlCenterButton {
            if let controlItem { NSStatusBar.system.removeStatusItem(controlItem) }
            controlItem = nil
            return
        }
        guard controlItem == nil else { return }
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.autosaveName = "DockHub.controlCenter"
        if let button = item.button {
            button.image = NSImage(systemSymbolName: "switch.2", accessibilityDescription: L.t("Control center"))
            button.toolTip = L.t("Control center")
            button.target = self
            button.action = #selector(toggleControlCenter(_:))
        }
        controlItem = item
    }

    @objc private func toggleControlCenter(_ sender: NSStatusBarButton) {
        toggleControlCenter()
    }

    /// Kontrol merkezini acar ya da kapatir (kisayol da cagirir).
    public func toggleControlCenter() {
        if let popover = controlPopover, popover.isShown {
            popover.performClose(nil)
            return
        }
        guard let button = controlItem?.button, let service else { return }
        let popover = NSPopover()
        popover.behavior = .transient
        popover.animates = true
        popover.contentViewController = NSHostingController(rootView: ControlCenterView(
            profiles: service.config.profiles.map { ($0.id, $0.name) },
            activeProfile: service.config.activeProfileId,
            switchProfile: { [weak self] id in self?.switchProfile(id); self?.controlPopover?.performClose(nil) },
            openSettings: { [weak self] in self?.openSettings(.general); self?.controlPopover?.performClose(nil) }))
        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        popover.contentViewController?.view.window?.makeKey()
        controlPopover = popover
    }
}

/// Menu cubugundaki bir widget: dock kutucugu menu cubugu yuksekligine olceklenir; sag tik menusu yerini degistirir.
private struct MenuBarItemView: View {
    let itemId: String
    @ObservedObject var model: DockModel
    let onWidth: @MainActor (CGFloat) -> Void
    @State private var natural: CGSize = .zero

    private var scale: CGFloat {
        natural.height > 0 ? min(1, MenuBarWidgets.contentHeight / natural.height) : 1
    }

    var body: some View {
        if let item = model.items.first(where: { $0.id == itemId }) {
            WidgetHost(item: item, style: DockStyle(height: CGFloat(DockSize.small.thickness)), model: model)
                .fixedSize()
                .onGeometryChange(for: CGSize.self) { $0.size } action: { size in
                    natural = size
                    let s = size.height > 0 ? min(1, MenuBarWidgets.contentHeight / size.height) : 1
                    onWidth(ceil(size.width * s) + 8)
                }
                .scaleEffect(scale)
                .frame(width: natural.width * scale, height: MenuBarWidgets.contentHeight)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .environment(\.dockEdge, .top)
                .contextMenu {
                    Menu(L.t("Show on")) {
                        Button(L.t("Main dock")) { model.moveToDock(item.id) }
                        Button(L.t("Desktop")) { model.moveToDesktop(item.id) }
                        Button { } label: { Label(L.t("Menu bar"), systemImage: "checkmark") }
                    }
                    Button(L.t("Remove")) { model.removeItem(item.id) }
                }
        }
    }
}
