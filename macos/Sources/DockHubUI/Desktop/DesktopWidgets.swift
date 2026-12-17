import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Masaustu widget'lari (1.7). Her kart masaustu simgelerinin hemen ustunde, pencerelerin altinda duran kenarliksiz bir
/// panel; tum masaustlerinde (Spaces) gorunur. Kisayol (`desktop-widgets`) kartlari pencerelerin ustune getirir ve geri
/// gonderir; duzenleme modunda kartlar pencerelerin ustune gelir, sallanir, silinir ve kosesinden boyutlanir.
/// Windows karsiligi: Dock/DesktopWidgets.cs, DesktopWidgets.Move.cs ve DesktopStacks.cs.
@MainActor
public final class DesktopWidgets {
    public static let shared = DesktopWidgets()

    /// Kartlarin normal katmani: masaustu simgelerinin hemen ustu.
    static let desktopLevel = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)

    private var service: ConfigService?
    /// Dock'un ekrandaki cercevesi: karti oraya birakmak onu dock'a geri goturur.
    public var dockFrame: () -> NSRect? = { nil }
    public var openGallery: () -> Void = {}
    public var openSettings: (SettingsPage) -> Void = { _ in }

    private(set) var model: DockModel?
    private var cards: [String: DesktopCardController] = [:]
    private var signature = Data()
    private var editBar: NSPanel?
    private var dims: [NSWindow] = []
    private var guide: DesktopGuideWindow?
    private var smartTimer: Timer?
    private var turnedByHand: [String: Date] = [:]
    private var screenObserver: NSObjectProtocol?

    public private(set) var isEditing = false
    /// Kisayolla pencerelerin ustune getirildi.
    public private(set) var isRaised = false
    /// Duzenleme modunda ok tuslariyla tasinan kart.
    var selected: String?

    private init() {}

    public func start(service: ConfigService) {
        self.service = service
        apply()
        smartTimer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { _ in
            MainActor.assumeIsolated { DesktopWidgets.shared.rethinkStacks() }
        }
        screenObserver = NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                                                object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { DesktopWidgets.shared.placeAll() }
        }
    }

    var config: AppConfig? { service?.config }

    // MARK: - Config'ten kurmak

    /// Kartlari config'e esitler: yeni kart acilir, gidenler kapanir, kalanlarin icerigi ve yeri tazelenir.
    public func apply() {
        guard let service else { return }
        let config = service.config
        let layout = config.layoutSignature()
        if model == nil || layout != signature {
            // Gorunumu etkileyen genel bir ayar degisti (tema, saat bicimi...): kartlar yeniden kurulur.
            cards.values.forEach { $0.close() }
            cards.removeAll()
            model = DockModel(config: config, items: config.items, service: service)
            signature = layout
        } else {
            model?.reload(config.items)
        }
        let wanted = DesktopStacks.cards(config.items)
        let ids = Set(wanted.map(\.id))
        for (id, card) in cards where !ids.contains(id) {
            card.close()
            cards.removeValue(forKey: id)
        }
        guard let model else { return }
        var unplaced: Set<String> = []
        for entry in wanted {
            let card = cards[entry.id] ?? DesktopCardController(id: entry.id, model: model)
            cards[entry.id] = card
            card.update(members: entry.members, config: config)
            if !card.hasPosition { unplaced.insert(entry.id) }
        }
        placeAll()
        updateLevels()
        // Yeni gelenler ilk bos yeri buldu: yerleri kaydedilir (tek yazma).
        if !unplaced.isEmpty { savePositions(of: unplaced) }
    }

    /// Her karti kaydedilmis yerine koyar; yeri olmayana ilk bos yeri bulur.
    func placeAll() {
        var taken: [String: [DesktopRect]] = [:]
        let ordered = cards.values.sorted { ($0.hasPosition ? 0 : 1, $0.id) < ($1.hasPosition ? 0 : 1, $1.id) }
        for card in ordered {
            let key = card.screen.localizedName
            card.place(taken: taken[key] ?? [])
            taken[key, default: []].append(card.rect)
        }
    }

    // MARK: - Katmanlar

    private func updateLevels() {
        let level: NSWindow.Level = isEditing || isRaised ? .floating : Self.desktopLevel
        for card in cards.values {
            card.panel.level = level
            card.model.editing = isEditing
            card.model.selected = isEditing && selected == card.id
        }
    }

    /// Kisayol: kartlar pencerelerin ustune gelir; tekrar basinca geri gider.
    public func toggleRaised() {
        if isEditing { setEditing(false); return }
        isRaised.toggle()
        updateLevels()
        if isRaised { cards.values.forEach { $0.panel.orderFrontRegardless() } }
    }

    public func setEditing(_ on: Bool) {
        guard on != isEditing else { return }
        isEditing = on
        isRaised = false
        if !on { selected = nil }
        if on { showEditChrome() } else { hideEditChrome() }
        updateLevels()
        if on { cards.values.forEach { $0.panel.orderFrontRegardless() } }
    }

    private func showEditChrome() {
        for screen in NSScreen.screens {
            let dim = NSWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
            dim.isReleasedWhenClosed = false
            dim.level = NSWindow.Level(rawValue: NSWindow.Level.floating.rawValue - 1)
            dim.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
            dim.backgroundColor = NSColor.black.withAlphaComponent(0.28)
            dim.isOpaque = false
            dim.contentView = DesktopDimView { DesktopWidgets.shared.setEditing(false) }
            dim.orderFrontRegardless()
            dims.append(dim)
        }
        let bar = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        bar.isReleasedWhenClosed = false
        // Kartlarin (.floating) ustunde: kucuk ekranda bir kart cubugun altina girip dugmelerini kapatmasin.
        bar.level = NSWindow.Level(rawValue: NSWindow.Level.floating.rawValue + 1)
        bar.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
        bar.backgroundColor = .clear
        bar.isOpaque = false
        bar.hasShadow = true
        let host = NSHostingView(rootView: DesktopEditBar(add: { [weak self] in self?.openGallery() },
                                                          done: { DesktopWidgets.shared.setEditing(false) }))
        bar.contentView = host
        let size = host.fittingSize
        let screen = NSScreen.screens.first ?? NSScreen.main
        if let area = screen?.visibleFrame {
            bar.setFrame(NSRect(x: area.midX - size.width / 2, y: area.maxY - size.height - 12, width: size.width, height: size.height), display: true)
        }
        bar.orderFrontRegardless()
        editBar = bar
    }

    private func hideEditChrome() {
        dims.forEach { $0.orderOut(nil) }
        dims.removeAll()
        editBar?.orderOut(nil)
        editBar = nil
    }

    // MARK: - Yazmak

    /// Config'i degistirir ve herkese duyurur; `undo` adi verilirse geri alinabilir bir adim olur.
    func write(_ undo: String? = nil, _ change: (inout AppConfig) -> Void) {
        guard let service else { return }
        if let undo { service.history.push(service.config, undo) }
        do {
            try service.update(change)
            NotificationCenter.default.post(name: ConfigEvents.didChange, object: nil)
        } catch {
            Log.error("Masaustu widget'lari kaydedilemedi", error)
        }
    }

    /// Kartlarin su anki yerlerini (ve ekranlarini) yazar; yigindaki her uye ayni yeri tasir.
    func savePositions(of ids: Set<String>) {
        let changes = cards.values.filter { ids.contains($0.id) }.map { ($0.memberIds, $0.position, $0.displayName) }
        guard !changes.isEmpty else { return }
        write { config in
            for (members, position, display) in changes {
                for k in config.items.indices where members.contains(config.items[k].id) {
                    config.items[k].desktopX = position.x
                    config.items[k].desktopY = position.y
                    config.items[k].display = display
                }
            }
        }
    }

    // MARK: - Surukleme

    func dragMoved(_ card: DesktopCardController, freely: Bool) {
        let others = cards.values.filter { $0 !== card && $0.screen.localizedName == card.screen.localizedName }.map(\.rect)
        let area = card.screen.visibleFrame
        var rect = card.rect
        var guides: (x: Double?, y: Double?) = (nil, nil)
        if !freely {
            let aligned = DesktopLayout.align(x: rect.x, y: rect.y, width: rect.width, height: rect.height,
                                              areaWidth: area.width, areaHeight: area.height, others: others)
            rect.x = aligned.x
            rect.y = aligned.y
            guides = (aligned.guideX, aligned.guideY)
            card.move(to: rect)
        }
        if guides.x != nil || guides.y != nil {
            if guide == nil { guide = DesktopGuideWindow() }
            guide?.show(on: card.screen, x: guides.x, y: guides.y)
        } else {
            guide?.orderOut(nil)
        }
    }

    func dragEnded(_ card: DesktopCardController, at point: NSPoint) {
        guide?.orderOut(nil)
        if let dock = dockFrame(), dock.insetBy(dx: -8, dy: -8).contains(point) {
            write(L.t("Moved {0}", card.title)) { config in
                for id in card.memberIds { DesktopStacks.toDock(&config.items, id) }
            }
            return
        }
        let screen = NSScreen.screens.first { $0.frame.contains(point) } ?? card.screen
        card.adopt(screen)
        let area = screen.visibleFrame
        let others = cards.values.filter { $0 !== card && $0.screen.localizedName == screen.localizedName }.map(\.rect)
        let r = card.rect
        let clamped = DesktopLayout.clamp(x: r.x, y: r.y, width: r.width, height: r.height, areaWidth: area.width, areaHeight: area.height)
        let free = DesktopLayout.nearestFree(x: clamped.x, y: clamped.y, width: r.width, height: r.height,
                                             areaWidth: area.width, areaHeight: area.height, taken: others)
        card.move(to: DesktopRect(free.x, free.y, r.width, r.height), animate: free.x != clamped.x || free.y != clamped.y)
        savePositions(of: [card.id])
    }

    /// Duzenleme modunda ok tuslari (Shift ile 10) ve Tab.
    func key(_ event: NSEvent, on card: DesktopCardController) -> Bool {
        if event.keyCode == 53 { setEditing(false); return true }                 // Esc
        guard isEditing else { return false }
        if event.keyCode == 48 {                                                    // Tab
            let ordered = cards.values.sorted { ($0.rect.x, $0.rect.y) < ($1.rect.x, $1.rect.y) }
            if let i = ordered.firstIndex(where: { $0 === card }) {
                let next = ordered[(i + 1) % ordered.count]
                select(next)
            }
            return true
        }
        let moves: [UInt16: (Int, Int)] = [123: (-1, 0), 124: (1, 0), 125: (0, 1), 126: (0, -1)]
        guard let (dx, dy) = moves[event.keyCode] else { return false }
        let area = card.screen.visibleFrame
        let r = card.rect
        let p = DesktopLayout.nudge(x: r.x, y: r.y, dx: dx, dy: dy, large: event.modifierFlags.contains(.shift),
                                    width: r.width, height: r.height, areaWidth: area.width, areaHeight: area.height)
        card.move(to: DesktopRect(p.x, p.y, r.width, r.height))
        savePositions(of: [card.id])
        return true
    }

    func select(_ card: DesktopCardController) {
        selected = card.id
        card.panel.makeKey()
        updateLevels()
    }

    // MARK: - Yiginlar

    func turn(_ card: DesktopCardController, direction: Int) {
        guard card.members.count > 1 else { return }
        turnedByHand[card.id] = Date()
        let next = StackRules.turn(card.frontIndex, count: card.members.count, direction: direction)
        let front = card.members[next].id
        card.showFront(front)
        write { DesktopStacks.setFront(&$0.items, card.id, front) }
    }

    private func rethinkStacks() {
        let now = Date()
        for card in cards.values where card.members.count > 1 && card.members.contains(where: \.stackSmart) {
            let scores = card.members.map { StackRules.timeScore($0.widget ?? "", now) }
            let front = StackRules.pickFront(scores, current: card.frontIndex, now: now, turnedByHand: turnedByHand[card.id])
            guard front != card.frontIndex else { continue }
            let id = card.members[front].id
            card.showFront(id)
            write { DesktopStacks.setFront(&$0.items, card.id, id) }
        }
    }

    /// Bu kartla yigin kurabilecek kartlar: ayni ekranda, kendi yigini disinda.
    func partners(of card: DesktopCardController) -> [DesktopCardController] {
        cards.values.filter { $0 !== card && $0.screen.localizedName == card.screen.localizedName }.sorted { $0.title < $1.title }
    }

    // MARK: - Menu

    func menu(for card: DesktopCardController) -> NSMenu {
        let menu = NSMenu()
        let item = card.frontItem
        let size = DesktopCells.parse(item.desktopSize)
        let sizes = NSMenu()
        var offered: [DesktopSize] = [.small, .medium]
        if DesktopCells.largeWidgets.contains(item.widget ?? "") { offered.append(.large) }
        for option in offered {
            let entry = DesktopMenuItem(L.t(option.rawValue.capitalized)) { [weak self] in self?.resize(card, to: option) }
            entry.state = size == option ? .on : .off
            sizes.addItem(entry)
        }
        menu.addSubmenu(L.t("Size"), sizes)
        let edit = DesktopMenuItem(L.t("Edit widgets")) { DesktopWidgets.shared.setEditing(!DesktopWidgets.shared.isEditing) }
        edit.state = isEditing ? .on : .off
        menu.addItem(edit)
        let partners = partners(of: card)
        if !partners.isEmpty {
            let stack = NSMenu()
            for target in partners {
                stack.addItem(DesktopMenuItem(target.title) { [weak self] in
                    self?.write(L.t("Moved {0}", card.title)) { config in
                        for id in card.memberIds { DesktopStacks.join(&config.items, item: id, target: target.frontItem.id) }
                    }
                })
            }
            menu.addSubmenu(L.t("Stack with"), stack)
        }
        if card.members.count > 1 {
            let smart = DesktopMenuItem(L.t("Smart stack")) { [weak self] in
                self?.write { DesktopStacks.setSmart(&$0.items, card.id, !item.stackSmart) }
            }
            smart.state = item.stackSmart ? .on : .off
            menu.addItem(smart)
            menu.addItem(DesktopMenuItem(L.t("Take out of the stack")) { [weak self] in
                self?.write(L.t("Moved {0}", card.title)) { DesktopStacks.leave(&$0.items, item.id) }
            })
        }
        menu.addItem(.separator())
        let showOn = NSMenu()
        showOn.addItem(DesktopMenuItem(L.t("Main dock")) { [weak self] in
            self?.write(L.t("Moved {0}", card.title)) { DesktopStacks.toDock(&$0.items, item.id) }
        })
        let desktop = DesktopMenuItem(L.t("Desktop")) {}
        desktop.state = .on
        showOn.addItem(desktop)
        showOn.addItem(DesktopMenuItem(L.t("Menu bar")) { [weak self] in
            self?.write(L.t("Moved {0}", card.title)) { DesktopStacks.toMenuBar(&$0.items, item.id) }
        })
        menu.addSubmenu(L.t("Show on"), showOn)
        menu.addItem(DesktopMenuItem(L.t("Widget settings…")) { [weak self] in self?.openSettings(.items) })
        menu.addItem(DesktopMenuItem(L.t("Remove")) { [weak self] in self?.remove(item.id) })
        return menu
    }

    func resize(_ card: DesktopCardController, to size: DesktopSize) {
        write(L.t("Resized {0}", card.title)) { config in
            for k in config.items.indices where card.memberIds.contains(config.items[k].id) {
                config.items[k].desktopSize = DesktopCells.format(size)
            }
        }
    }

    func remove(_ id: String) {
        let title = cards.values.first { $0.memberIds.contains(id) }?.title ?? ""
        write(L.t("Removed {0}", title)) { config in
            DesktopStacks.leave(&config.items, id)
            config.items.removeAll { $0.id == id }
        }
    }
}

// MARK: - Bir kart

/// Kartin gorunumunun okudugu durum.
@MainActor
final class DesktopCardModel: ObservableObject {
    @Published var members: [DockItem] = []
    @Published var front: String = ""
    @Published var size: DesktopSize = .medium
    @Published var look: DesktopWidgetLook = .glass
    @Published var corner: Double = 18
    @Published var editing = false
    @Published var selected = false
    @Published var reducedMotion = false
    /// Kose tutamaciyla boyutlanirken gosterilen boyut.
    @Published var resizing: DesktopSize?

    var onResize: ((DesktopSize) -> Void)?
    var onResizeEnd: ((DesktopSize) -> Void)?
    var onRemove: (() -> Void)?
    var onSelectDot: ((Int) -> Void)?
}

@MainActor
final class DesktopCardController {
    let id: String
    let panel: DesktopCardPanel
    let model: DesktopCardModel
    private let host: NSHostingView<DesktopCardView>
    private var screenName: String?
    private var stored: (x: Double, y: Double)?

    init(id: String, model dockModel: DockModel) {
        self.id = id
        panel = DesktopCardPanel(contentRect: NSRect(x: 0, y: 0, width: 160, height: 160),
                                 styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        let cardModel = DesktopCardModel()
        model = cardModel
        host = NSHostingView(rootView: DesktopCardView(card: cardModel, dock: dockModel))
        panel.isReleasedWhenClosed = false
        panel.level = DesktopWidgets.desktopLevel
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
        panel.isFloatingPanel = false
        panel.hidesOnDeactivate = false
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false
        panel.contentView = host
        panel.card = self
        model.onResize = { [weak self] size in self?.liveResize(size) }
        model.onResizeEnd = { [weak self] size in
            guard let self else { return }
            DesktopWidgets.shared.resize(self, to: size)
        }
        model.onRemove = { [weak self] in
            guard let self else { return }
            DesktopWidgets.shared.remove(self.frontItem.id)
        }
        model.onSelectDot = { [weak self] index in
            guard let self, index != self.frontIndex else { return }
            DesktopWidgets.shared.turn(self, direction: index > self.frontIndex ? 1 : -1)
        }
    }

    var members: [DockItem] { model.members }
    var memberIds: [String] { model.members.map(\.id) }
    var frontIndex: Int { model.members.firstIndex { $0.id == model.front } ?? 0 }
    var frontItem: DockItem { model.members.indices.contains(frontIndex) ? model.members[frontIndex] : (model.members.first ?? DockItem.widget("clock")) }
    var title: String { ItemText.title(frontItem) }
    var hasPosition: Bool { stored != nil }
    var displayName: String? { screen.localizedName == NSScreen.screens.first?.localizedName ? nil : screen.localizedName }

    var screen: NSScreen {
        if let screenName, let match = NSScreen.screens.first(where: { $0.localizedName == screenName }) { return match }
        return NSScreen.screens.first ?? NSScreen.main!
    }

    func adopt(_ screen: NSScreen) { screenName = screen.localizedName }

    func update(members: [DockItem], config: AppConfig) {
        let previous = model.size
        model.members = members
        model.front = (members.first { $0.stackFront } ?? members.first)?.id ?? ""
        let first = members.first
        var size = DesktopCells.parse(first?.desktopSize)
        if size == .large, !DesktopCells.largeWidgets.contains(frontItem.widget ?? "") { size = .medium }
        model.size = size
        model.look = config.desktopWidgetLook
        model.corner = config.desktopWidgetCorner
        model.reducedMotion = config.reducesMotion
        panel.appearance = Appearance.nsAppearance(for: config.theme)
        screenName = first?.display
        if let x = first?.desktopX, let y = first?.desktopY { stored = (x, y) } else { stored = nil }
        if previous != size { resizeToContent() }
    }

    func showFront(_ id: String) {
        withAnimation(model.reducedMotion ? nil : .easeOut(duration: 0.22)) { model.front = id }
        resizeToContent()
    }

    /// Kartin boyutu: hucre boyutlari sabit; dogal boyut widget'in kendi olcusu.
    private var contentSize: NSSize {
        if model.size != .natural {
            let (w, h) = DesktopCells.size(of: model.size)
            return NSSize(width: w, height: h)
        }
        let fitting = host.fittingSize
        return NSSize(width: max(60, fitting.width), height: max(40, fitting.height))
    }

    private func resizeToContent() {
        let size = contentSize
        var frame = panel.frame
        frame.origin.y += frame.height - size.height
        frame.size = size
        panel.setFrame(frame, display: true)
    }

    /// Calisma alanina gore yer (y asagi).
    var rect: DesktopRect {
        let area = screen.visibleFrame
        let f = panel.frame
        return DesktopRect(f.minX - area.minX, area.maxY - f.maxY, f.width, f.height)
    }

    var position: (x: Double, y: Double) { (rect.x, rect.y) }

    func place(taken: [DesktopRect]) {
        let size = contentSize
        let area = screen.visibleFrame
        let spot: (x: Double, y: Double)
        if let stored {
            spot = DesktopLayout.clamp(x: stored.x, y: stored.y, width: size.width, height: size.height,
                                       areaWidth: area.width, areaHeight: area.height)
        } else {
            spot = DesktopLayout.firstFree(width: size.width, height: size.height, areaWidth: area.width, areaHeight: area.height, taken: taken)
        }
        move(to: DesktopRect(spot.x, spot.y, size.width, size.height))
        if !panel.isVisible { panel.orderFrontRegardless() }
    }

    func move(to r: DesktopRect, animate: Bool = false) {
        let area = screen.visibleFrame
        let frame = NSRect(x: area.minX + r.x, y: area.maxY - r.y - r.height, width: r.width, height: r.height)
        if animate, !model.reducedMotion {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.18
                panel.animator().setFrame(frame, display: true)
            }
        } else {
            panel.setFrame(frame, display: true)
        }
    }

    private func liveResize(_ size: DesktopSize) {
        let (w, h) = DesktopCells.size(of: size)
        var frame = panel.frame
        frame.origin.y += frame.height - h
        frame.size = NSSize(width: w, height: h)
        panel.setFrame(frame, display: true)
    }

    func close() {
        panel.orderOut(nil)
        panel.close()
    }
}

// MARK: - Pencere

/// Kart penceresi. Tiklamalar widget'a gider; surukleme karti tasir (widget'in kendi surukleme jesti olan buyuk cizim
/// tahtasi disinda, o da duzenleme modunda tasinir). Sag tik menuyu, tekerlek yigini cevirir.
final class DesktopCardPanel: NSPanel {
    weak var card: DesktopCardController?
    private var pressed: NSEvent?
    private var dragging = false
    private var startFrame = NSRect.zero
    private var startPoint = NSPoint.zero
    private var lastTurn = Date.distantPast

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }

    override func sendEvent(_ event: NSEvent) {
        MainActor.assumeIsolated { handle(event) }
    }

    @MainActor private func handle(_ event: NSEvent) {
        guard let card else { super.sendEvent(event); return }
        let desktop = DesktopWidgets.shared
        switch event.type {
        case .rightMouseDown:
            NSMenu.popUpContextMenu(desktop.menu(for: card), with: event, for: contentView ?? NSView())
            return
        case .leftMouseDown where event.modifierFlags.contains(.control):
            NSMenu.popUpContextMenu(desktop.menu(for: card), with: event, for: contentView ?? NSView())
            return
        case .leftMouseDown:
            if desktop.isEditing { desktop.select(card) }
            // Duzenleme modundaki dugmeler (sil, kose tutamaci) ve buyuk cizim tahtasi olayi dogrudan alir.
            if passesThrough(event, card: card) { super.sendEvent(event); return }
            pressed = event
            dragging = false
            startFrame = frame
            startPoint = NSEvent.mouseLocation
            return
        case .leftMouseDragged where pressed != nil:
            let now = NSEvent.mouseLocation
            if !dragging, hypot(now.x - startPoint.x, now.y - startPoint.y) < 4 { return }
            dragging = true
            setFrameOrigin(NSPoint(x: startFrame.minX + now.x - startPoint.x, y: startFrame.minY + now.y - startPoint.y))
            desktop.dragMoved(card, freely: event.modifierFlags.contains(.option))
            return
        case .leftMouseUp where pressed != nil:
            let down = pressed
            pressed = nil
            if dragging {
                dragging = false
                desktop.dragEnded(card, at: NSEvent.mouseLocation)
            } else if let down, !desktop.isEditing {
                // Bir tiklamaydi: bekletilen basma ve birakma widget'a gider.
                super.sendEvent(down)
                super.sendEvent(event)
            }
            return
        case .scrollWheel where card.members.count > 1 && card.model.size != .large:
            let delta = event.scrollingDeltaY
            if abs(delta) > 2, event.momentumPhase.isEmpty || event.momentumPhase == .began,
               Date().timeIntervalSince(lastTurn) > 0.35 {
                lastTurn = Date()
                desktop.turn(card, direction: delta < 0 ? 1 : -1)
            }
            return
        case .keyDown:
            if desktop.key(event, on: card) { return }
        default:
            break
        }
        super.sendEvent(event)
    }

    @MainActor private func passesThrough(_ event: NSEvent, card: DesktopCardController) -> Bool {
        let p = event.locationInWindow
        let size = frame.size
        if DesktopWidgets.shared.isEditing {
            let corner: CGFloat = 26
            let topLeft = p.x < corner && p.y > size.height - corner
            let bottomRight = p.x > size.width - corner && p.y < corner
            return topLeft || bottomRight
        }
        // Yiginin noktalari (sag kenar) ve buyuk cizim tahtasi kendi tiklamasini alir.
        if card.members.count > 1, p.x > size.width - 18 { return true }
        return card.model.size == .large && card.frontItem.widget == "drawing"
    }
}

/// Duzenleme modunda masaustunu karartan katman; tiklamak modu bitirir.
private final class DesktopDimView: NSView {
    let onClick: () -> Void
    init(onClick: @escaping () -> Void) {
        self.onClick = onClick
        super.init(frame: .zero)
    }
    required init?(coder: NSCoder) { fatalError() }
    override func mouseDown(with event: NSEvent) { MainActor.assumeIsolated { onClick() } }
}

/// Suruklerken hizalama cizgileri: calisma alanini kaplayan, tiklamalari gecirir bir pencere.
final class DesktopGuideWindow: NSWindow {
    private let lines = DesktopGuideView()

    init() {
        super.init(contentRect: .zero, styleMask: .borderless, backing: .buffered, defer: false)
        isReleasedWhenClosed = false
        ignoresMouseEvents = true
        backgroundColor = .clear
        isOpaque = false
        level = NSWindow.Level(rawValue: NSWindow.Level.floating.rawValue + 1)
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
        contentView = lines
    }

    required init?(coder: NSCoder) { fatalError() }

    func show(on screen: NSScreen, x: Double?, y: Double?) {
        let area = screen.visibleFrame
        if frame != area { setFrame(area, display: false) }
        lines.guideX = x
        lines.guideY = y
        lines.needsDisplay = true
        orderFrontRegardless()
    }
}

private final class DesktopGuideView: NSView {
    var guideX: Double?
    var guideY: Double?
    override func draw(_ dirtyRect: NSRect) {
        NSColor.controlAccentColor.withAlphaComponent(0.85).setFill()
        if let x = guideX { NSRect(x: x - 0.5, y: 0, width: 1, height: bounds.height).fill() }
        if let y = guideY { NSRect(x: 0, y: bounds.height - y - 0.5, width: bounds.width, height: 1).fill() }
    }
}

/// Kapanisli menu ogesi.
final class DesktopMenuItem: NSMenuItem {
    private let run: @MainActor () -> Void
    init(_ title: String, _ run: @escaping @MainActor () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(fire), keyEquivalent: "")
        target = self
    }
    required init(coder: NSCoder) { fatalError() }
    @objc @MainActor private func fire() { run() }
}

extension NSMenu {
    func addSubmenu(_ title: String, _ submenu: NSMenu) {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.submenu = submenu
        addItem(item)
    }
}

// MARK: - Gorunumler

/// Duzenleme modunun ust cubugu (Windows: masaustu duzenleme cubugu).
struct DesktopEditBar: View {
    let add: () -> Void
    let done: () -> Void

    var body: some View {
        HStack(spacing: 12) {
            Text(L.t("Drag widgets to move them; hold Option to place one freely. Arrow keys move the selected widget."))
                .font(.callout)
                .foregroundStyle(.secondary)
            Button(L.t("Add widgets…"), action: add)
            Button(L.t("Done"), action: done).buttonStyle(.borderedProminent)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(.regularMaterial))
        .fixedSize()
    }
}

/// Bir karttaki widget: gorunum (cam, opak, kartsiz), icerigin karta sigdirilmasi, yigin noktalari ve duzenleme modu.
struct DesktopCardView: View {
    @ObservedObject var card: DesktopCardModel
    @ObservedObject var dock: DockModel
    @State private var wiggle = false
    @State private var dragStart: CGSize?

    private var style: DockStyle { DockStyle(height: CGFloat(dock.config.size.thickness)) }

    var body: some View {
        let shown = card.resizing ?? card.size
        ZStack {
            background
            content(for: shown)
                .padding(card.look == .clear ? 4 : 10)
            if card.members.count > 1 { dots }
        }
        .frame(width: shown == .natural ? nil : DesktopCells.size(of: shown).width,
               height: shown == .natural ? nil : DesktopCells.size(of: shown).height)
        .fixedSize(horizontal: shown == .natural, vertical: shown == .natural)
        .clipShape(RoundedRectangle(cornerRadius: card.corner, style: .continuous))
        .overlay {
            if card.editing {
                RoundedRectangle(cornerRadius: card.corner, style: .continuous)
                    .strokeBorder(card.selected ? Color.accentColor : Color.white.opacity(0.5), lineWidth: card.selected ? 2 : 1)
            }
        }
        .overlay(alignment: .topLeading) { if card.editing { removeButton } }
        .overlay(alignment: .bottomTrailing) { if card.editing { resizeHandle } }
        .rotationEffect(.degrees(card.editing && !card.reducedMotion ? (wiggle ? 0.8 : -0.8) : 0))
        .animation(card.editing && !card.reducedMotion ? .easeInOut(duration: 0.14).repeatForever(autoreverses: true) : .default, value: wiggle)
        .onChange(of: card.editing) { _, on in wiggle = on }
        .environment(\.dockEdge, .bottom)
    }

    @ViewBuilder private var background: some View {
        switch card.look {
        case .glass:
            RoundedRectangle(cornerRadius: card.corner, style: .continuous).fill(.ultraThinMaterial)
                .overlay(RoundedRectangle(cornerRadius: card.corner, style: .continuous).strokeBorder(Color.white.opacity(0.12)))
        case .solid:
            RoundedRectangle(cornerRadius: card.corner, style: .continuous).fill(Color(nsColor: .windowBackgroundColor))
        case .clear:
            Color.clear.contentShape(Rectangle())
        }
    }

    @ViewBuilder private func content(for size: DesktopSize) -> some View {
        if let item = dock.items.first(where: { $0.id == card.front }) ?? card.members.first {
            let host = WidgetHost(item: item, style: style, model: dock)
                .id(item.id)
                .transition(.asymmetric(insertion: .move(edge: .bottom).combined(with: .opacity), removal: .opacity))
            if size == .large {
                FitInside(maxScale: 1) { host.environment(\.inlinePanel, true) }
            } else if size == .natural {
                host
            } else {
                FitInside(maxScale: DesktopCells.maxScale) { host }
            }
        }
    }

    private var dots: some View {
        HStack {
            Spacer()
            VStack(spacing: 5) {
                ForEach(Array(card.members.enumerated()), id: \.element.id) { index, member in
                    Circle()
                        .fill(member.id == card.front ? Color.primary : Color.secondary.opacity(0.5))
                        .frame(width: 5, height: 5)
                        .contentShape(Rectangle().inset(by: -4))
                        .onTapGesture { card.onSelectDot?(index) }
                }
            }
            .padding(.trailing, 6)
        }
    }

    private var removeButton: some View {
        Button { card.onRemove?() } label: {
            Image(systemName: "xmark.circle.fill")
                .symbolRenderingMode(.palette)
                .foregroundStyle(.white, Color.red)
                .font(.system(size: 16))
        }
        .buttonStyle(.plain)
        .padding(4)
        .help(L.t("Remove"))
    }

    private var resizeHandle: some View {
        Image(systemName: "arrow.up.left.and.arrow.down.right")
            .font(.system(size: 10, weight: .bold))
            .padding(5)
            .background(Circle().fill(.regularMaterial))
            .padding(4)
            .help(L.t("Drag to resize"))
            .gesture(DragGesture(minimumDistance: 2, coordinateSpace: .global)
                .onChanged { value in
                    let base = DesktopCells.size(of: card.size == .natural ? .medium : card.size)
                    let size = DesktopCells.nearest(width: base.width + value.translation.width,
                                                    height: base.height + value.translation.height,
                                                    largeOffered: DesktopCells.largeWidgets.contains(card.members.first { $0.id == card.front }?.widget ?? ""))
                    if card.resizing != size {
                        card.resizing = size
                        card.onResize?(size)
                    }
                }
                .onEnded { _ in
                    if let size = card.resizing, size != card.size { card.onResizeEnd?(size) }
                    card.resizing = nil
                })
    }
}

/// Icerigi dogal boyutunda olcer ve alana sigacak kadar olceklendirir (en cok `maxScale`).
struct FitInside<Content: View>: View {
    let maxScale: Double
    @ViewBuilder let content: () -> Content
    @State private var natural: CGSize = .zero

    var body: some View {
        GeometryReader { proxy in
            let scale = DesktopCells.fit(contentWidth: natural.width, contentHeight: natural.height,
                                         areaWidth: proxy.size.width, areaHeight: proxy.size.height, maxScale: maxScale)
            content()
                .fixedSize()
                .onGeometryChange(for: CGSize.self) { $0.size } action: { natural = $0 }
                .scaleEffect(natural == .zero ? 1 : scale)
                .frame(width: proxy.size.width, height: proxy.size.height)
        }
    }
}
