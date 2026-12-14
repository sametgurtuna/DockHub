import AppKit
import SwiftUI
import Combine
import UniformTypeIdentifiers
import DockHubCore
import DockHubPlatform

// Windows 1.4.3 eglence widget'larinin Mac karsiliklari: etkinlik geri sayimi, evcil hayvan, zar ve cark, skorlar.
// Cizim tahtasi DrawingWidget.swift'te. Veri dosyalari Windows'la ayni ad ve bicimde (data/<widget>-<oge>.json).

private func dayKey(_ day: LocalDay) -> String { day.description }
private func parseDay(_ text: String) -> LocalDay? {
    let parts = text.split(separator: "-").compactMap { Int($0) }
    return parts.count == 3 ? LocalDay(parts[0], parts[1], parts[2]) : nil
}

// MARK: - Etkinlik geri sayimi

struct CountdownEvent: Codable, Equatable, Identifiable {
    var id: String = String(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(8)).lowercased()
    var name: String
    /// yyyy-MM-dd
    var date: String
    /// Eklendigi gun (halkanin basladigi yer).
    var added: String
    var emoji: String = "🏖️"
    var color: Int = 0
}

struct CountdownEventData: Codable, Equatable {
    var events: [CountdownEvent] = []
    var celebrated: [String] = []
}

struct EventCountdownWidget: View {
    let item: DockItem
    let style: DockStyle
    @StateObject private var file: ItemFile<CountdownEventData>
    @State private var open = false
    @State private var now = Date()
    private let tick = Timer.publish(every: 1800, on: .main, in: .common).autoconnect()
    static let colors = ["AccentBlueBrush", "AccentGreenBrush", "AccentOrangeBrush", "AccentMagentaBrush", "AccentPinkBrush", "AccentCyanBrush"]

    init(item: DockItem, style: DockStyle) {
        self.item = item
        self.style = style
        _file = StateObject(wrappedValue: ItemFile(widget: "event-countdown", itemId: item.id, empty: CountdownEventData()))
    }

    private var today: LocalDay { LocalDay(now) }

    private var upcoming: [CountdownEvent] {
        file.value.events.filter { (parseDay($0.date) ?? today) >= today }.sorted { $0.date < $1.date }
    }

    static func progress(_ e: CountdownEvent, today: LocalDay) -> Double {
        guard let day = parseDay(e.date) else { return 0 }
        let start = parseDay(e.added) ?? day.adding(days: -30)
        let total = Double(max(1, day.dayNumber - start.dayNumber))
        return min(max(Double(today.dayNumber - start.dayNumber) / total, 0), 1)
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { celebrate() }
            .onReceive(tick) { now = $0; celebrate() }
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { EventCountdownPanel(file: file, today: today) }
    }

    @ViewBuilder private var tile: some View {
        if let next = upcoming.first, let day = parseDay(next.date) {
            let days = DayMath.daysUntil(today, day)
            let color = brushColor(Self.colors[abs(next.color) % Self.colors.count])
            if item.effectiveVariant == "ring" {
                ProgressRing(value: Self.progress(next, today: today), color: color) {
                    Text(days == 0 ? next.emoji : "\(days)").font(.system(size: style.height * 0.17, weight: .semibold)).monospacedDigit()
                }
                .frame(width: style.itemHeight * 0.8, height: style.itemHeight * 0.8)
                .help(next.name)
            } else {
                HStack(spacing: 5) {
                    Text(next.emoji).font(.system(size: style.iconSize * 0.45))
                    TileText(value: next.name, detail: days == 0 ? L.t("Today!") : L.t("{0} days", days), style: style, width: style.itemHeight * 3)
                }
            }
        } else {
            IconTile(symbol: "star", color: .secondary, value: L.t("No countdowns yet"), detail: L.t("Click to add an event"), style: style)
        }
    }

    private func celebrate() {
        for e in file.value.events where e.date == dayKey(today) && !file.value.celebrated.contains(e.id) {
            file.value.celebrated.append(e.id)
            NotchCenter.shared.show(NotchAlert(symbol: "party.popper.fill", title: L.t("The day is here!"), detail: "\(e.emoji) \(e.name)",
                                               tint: brushColor("AccentMagentaBrush"), confetti: true))
        }
    }
}

private struct EventCountdownPanel: View {
    @ObservedObject var file: ItemFile<CountdownEventData>
    let today: LocalDay
    @State private var name = ""
    @State private var date = Date().addingTimeInterval(14 * 86_400)
    @State private var emoji = "🏖️"
    private let emojis = ["🏖️", "✈️", "🎂", "🎉", "🎓", "🎸", "🚀", "❤️", "🎄", "⚽️"]

    var body: some View {
        WidgetPanel(title: L.t("Countdowns"), symbol: "star", width: .standard) {
            if file.value.events.isEmpty {
                PanelEmptyState(symbol: "star", title: L.t("No countdowns yet"), message: L.t("Add a trip, a birthday or a launch, and see the days go by."))
            }
            ForEach(file.value.events.sorted { $0.date < $1.date }) { e in
                let day = parseDay(e.date) ?? today
                let days = DayMath.daysUntil(today, day)
                HStack {
                    Text(e.emoji)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(e.name).font(.callout.weight(.medium))
                        ProgressView(value: days < 0 ? 1 : EventCountdownWidget.progress(e, today: today))
                            .tint(brushColor(EventCountdownWidget.colors[abs(e.color) % EventCountdownWidget.colors.count]))
                    }
                    Text(days < 0 ? L.t("Over") : days == 0 ? L.t("Today!") : L.t("{0} days", days)).font(.caption).foregroundStyle(.secondary)
                    Button { file.value.events.removeAll { $0.id == e.id } } label: { Image(systemName: "xmark.circle") }
                        .buttonStyle(.borderless).help(L.t("Remove"))
                }
            }
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Divider()
                Text(L.t("Add a countdown")).font(.caption.weight(.semibold))
                HStack {
                    Picker("", selection: $emoji) { ForEach(emojis, id: \.self) { Text($0).tag($0) } }.labelsHidden().fixedSize()
                    TextField(L.t("Name, e.g. Summer holiday"), text: $name)
                }
                HStack {
                    DatePicker("", selection: $date, in: Date()..., displayedComponents: .date).labelsHidden()
                    Spacer()
                    Button(L.t("Add")) {
                        let text = name.trimmingCharacters(in: .whitespaces)
                        guard !text.isEmpty else { return }
                        file.value.events.append(CountdownEvent(name: text, date: dayKey(LocalDay(date)), added: dayKey(today), emoji: emoji,
                                                                color: file.value.events.count))
                        name = ""
                    }
                    .keyboardShortcut(.defaultAction)
                }
            }
        }
    }
}

// MARK: - Evcil hayvan

struct PetData: Codable, Equatable {
    var day: String = ""
    var petsToday: Int = 0
    var petsTotal: Int = 0
}

/// Hucre hucre cizilen ozgun piksel kedi ya da kopek (Windows'taki PetSprite ile ayni desenler).
struct PetSprite: View {
    enum Pose { case stand, step, sit }
    let kind: String
    let color: String
    var pose: Pose = .stand
    var blink = false
    var flipped = false

    static let palettes: [String: (body: Color, dark: Color, eye: Color)] = [
        "ginger": (rgb(0xE8, 0x95, 0x4A), rgb(0xB0, 0x62, 0x24), rgb(0x2A, 0x22, 0x1C)),
        "gray": (rgb(0x9A, 0xA3, 0xAD), rgb(0x63, 0x6B, 0x75), rgb(0x22, 0x2A, 0x30)),
        "black": (rgb(0x3A, 0x3A, 0x42), rgb(0x1E, 0x1E, 0x24), rgb(0xF2, 0xD0, 0x4A)),
        "cream": (rgb(0xEB, 0xD9, 0xB4), rgb(0xC2, 0xA6, 0x78), rgb(0x2E, 0x26, 0x20)),
        "brown": (rgb(0x8B, 0x5A, 0x3C), rgb(0x5E, 0x3A, 0x24), rgb(0x1E, 0x16, 0x10)),
    ]
    static let colorNames = [("ginger", "Ginger"), ("gray", "Gray"), ("black", "Black"), ("cream", "Cream"), ("brown", "Brown")]

    private static func rgb(_ r: Int, _ g: Int, _ b: Int) -> Color { Color(red: Double(r) / 255, green: Double(g) / 255, blue: Double(b) / 255) }

    static let catStand = ["..........D...D.", "..........DD.DD.", "..........DBBBD.", "D.........BEBEB.", "D.........BBPBB.", ".D...BBBBBBBBBD.",
                           ".DBBBBBBBBBBBD..", "..BBBBWWWBBBB...", "..BBBBWWWBBBB...", "..BB.BB...BB.BB.", "..DD.DD...DD.DD."]
    static let catStep = ["..........D...D.", "..........DD.DD.", "..........DBBBD.", ".D........BEBEB.", "D.........BBPBB.", "D....BBBBBBBBBD.",
                          ".DBBBBBBBBBBBD..", "..BBBBWWWBBBB...", "..BBBBWWWBBBB...", "...BB.BB.BB.BB..", "...DD.DD.DD.DD.."]
    static let dogStand = ["..........BBB...", ".........BBBBB..", "D.......DBEBBB..", "D.......DBBBBBD.", ".D......DBBBBBBD", ".DBBBBBBBBBBBBP.",
                           "..BBBBBBBBBBBB..", "..BBBWWWWBBBB...", "..BBBBBBBBBBB...", "..BB.BB...BB.BB.", "..DD.DD...DD.DD."]
    static let dogStep = ["..........BBB...", ".........BBBBB..", ".D......DBEBBB..", "D.......DBBBBBD.", "D.......DBBBBBBD", ".DBBBBBBBBBBBBP.",
                          "..BBBBBBBBBBBB..", "..BBBWWWWBBBB...", "..BBBBBBBBBBB...", "...BB.BB.BB.BB..", "...DD.DD.DD.DD.."]
    static let catSit = ["..........D...D.", "..........DD.DD.", "..........DBBBD.", "..........BEBEB.", "..........BBPBB.", "........BBBBBBD.",
                         ".......BBBBWWB..", "......BBBBBWWB..", "..DD..BBBBBWWB..", "...DDDBBBBBBBB..", "......DD.DD.DD.."]
    static let dogSit = ["..........BBB...", ".........BBBBB..", "........DBEBBB..", "........DBBBBBD.", "........DBBBBBBD", "........BBBBBBP.",
                         ".......BBBBWWB..", "......BBBBBWWB..", "..D...BBBBBWWB..", "...DDDBBBBBBBB..", "......DD.DD.DD.."]

    var body: some View {
        Canvas { context, size in
            let rows: [String]
            switch (kind == "dog", pose) {
            case (false, .stand): rows = Self.catStand
            case (false, .step): rows = Self.catStep
            case (false, .sit): rows = Self.catSit
            case (true, .stand): rows = Self.dogStand
            case (true, .step): rows = Self.dogStep
            case (true, .sit): rows = Self.dogSit
            }
            let palette = Self.palettes[color] ?? Self.palettes["ginger"]!
            let cell = min(size.width / 16, size.height / 11)
            let originX = (size.width - cell * 16) / 2, originY = size.height - cell * 11
            for (y, row) in rows.enumerated() {
                for (x, ch) in row.enumerated() {
                    let shade: Color?
                    switch ch {
                    case "B": shade = palette.body
                    case "D": shade = palette.dark
                    case "E": shade = blink ? palette.dark : palette.eye
                    case "P": shade = Color(red: 0.95, green: 0.55, blue: 0.62)
                    case "W": shade = Color(white: 0.96)
                    default: shade = nil
                    }
                    guard let shade else { continue }
                    let column = flipped ? 15 - x : x
                    context.fill(Path(CGRect(x: originX + CGFloat(column) * cell, y: originY + CGFloat(y) * cell, width: cell + 0.3, height: cell + 0.3)),
                                 with: .color(shade))
                }
            }
        }
        .accessibilityHidden(true)
    }
}

struct PetWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var file: ItemFile<PetData>
    @State private var hearts: [UUID] = []
    @State private var blink = false
    @State private var open = false
    @State private var anchor: NSWindow?
    private let tick = Timer.publish(every: 4, on: .main, in: .common).autoconnect()

    init(item: DockItem, style: DockStyle, model: DockModel) {
        self.item = item
        self.style = style
        self.model = model
        _file = StateObject(wrappedValue: ItemFile(widget: "pet", itemId: item.id, empty: PetData()))
    }

    private var kind: String { item.stringSetting("kind", default: "cat") == "dog" ? "dog" : "cat" }
    private var color: String { PetSprite.palettes[item.stringSetting("color", default: "ginger")] != nil ? item.stringSetting("color", default: "ginger") : "ginger" }
    private var name: String {
        let n = item.stringSetting("name", default: "").trimmingCharacters(in: .whitespaces)
        return n.isEmpty ? (kind == "dog" ? L.t("Your dog") : L.t("Your cat")) : n
    }
    private var sleeping: Bool { let h = Calendar.current.component(.hour, from: Date()); return h >= 22 || h < 7 }

    var body: some View {
        HStack(spacing: 4) {
            ZStack {
                PetSprite(kind: kind, color: color, pose: sleeping ? .sit : .stand, blink: blink || sleeping)
                    .frame(width: style.itemHeight * 1.1, height: style.itemHeight * 0.8)
                ForEach(hearts, id: \.self) { id in
                    HeartFloat().id(id)
                }
                if sleeping {
                    Text(verbatim: "z z z").font(.system(size: style.height * 0.12)).foregroundStyle(.secondary).offset(x: style.itemHeight * 0.35, y: -style.itemHeight * 0.32)
                }
            }
            if item.effectiveVariant == "named" {
                Text(name).font(.system(size: style.height * 0.17, weight: .medium)).lineLimit(1)
            }
        }
        .background(WindowReader { anchor = $0 })
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { open = true }
        .onTapGesture { pet() }
        .onReceive(tick) { _ in
            blink = true
            Task { @MainActor in try? await Task.sleep(for: .milliseconds(180)); blink = false }
            maybeWalk()
        }
        .help(L.t("{0} · click to pet, double-click for more", name))
        .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    private func pet() {
        let today = LocalDay(Date()).description
        if file.value.day != today { file.value.day = today; file.value.petsToday = 0 }
        file.value.petsToday += 1
        file.value.petsTotal += 1
        let id = UUID()
        hearts.append(id)
        if item.boolSetting("sound", default: false) { NSSound(named: "Pop")?.play() }
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(1.2))
            hearts.removeAll { $0 == id }
        }
    }

    /// Ara sira dock boyunca kisa bir yuruyus (Windows: PetMath.CanWalk).
    private func maybeWalk() {
        guard Int.random(in: 0..<60) == 0, let window = anchor else { return }
        PetWalker.shared.walk(kind: kind, color: color, along: window, walksOn: item.boolSetting("walks", default: true), panelOpen: open)
    }

    private var panel: some View {
        WidgetPanel(title: name, symbol: "pawprint.fill", width: .narrow) {
            HStack {
                PetSprite(kind: kind, color: color).frame(width: 64, height: 44)
                Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 3) {
                    GridRow { Text(L.t("Petted today")).foregroundStyle(.secondary); Text("\(file.value.day == LocalDay(Date()).description ? file.value.petsToday : 0)") }
                    GridRow { Text(L.t("Petted in all")).foregroundStyle(.secondary); Text("\(file.value.petsTotal)") }
                }
                .font(.callout.monospacedDigit())
            }
            Divider()
            Picker(L.t("Animal"), selection: Binding(get: { kind }, set: { model.setSetting(item.id, "kind", .string($0)) })) {
                Text(L.t("Cat")).tag("cat")
                Text(L.t("Dog")).tag("dog")
            }
            Picker(L.t("Color"), selection: Binding(get: { color }, set: { model.setSetting(item.id, "color", .string($0)) })) {
                ForEach(PetSprite.colorNames, id: \.0) { Text(L.t($0.1)).tag($0.0) }
            }
            TextField(L.t("Name"), text: Binding(get: { item.stringSetting("name", default: "") },
                                                 set: { model.setSetting(item.id, "name", .string($0)) }))
            Toggle(L.t("Walks along the dock"), isOn: Binding(get: { item.boolSetting("walks", default: true) },
                                                              set: { model.setSetting(item.id, "walks", .bool($0)) }))
                .help(L.t("Now and then it goes for a short walk on the dock. Never while motion is reduced."))
            Toggle(L.t("Sound when petted"), isOn: Binding(get: { item.boolSetting("sound", default: false) },
                                                           set: { model.setSetting(item.id, "sound", .bool($0)) }))
            if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
                Text(L.t("Walks are off while motion is reduced.")).font(.caption).foregroundStyle(.secondary)
            }
        } footer: {
            Button(L.t("Go for a walk")) {
                if let window = anchor {
                    open = false
                    PetWalker.shared.walk(kind: kind, color: color, along: window, walksOn: true, panelOpen: false)
                }
            }
        }
    }
}

private struct HeartFloat: View {
    @State private var up = false
    var body: some View {
        Image(systemName: "heart.fill").foregroundStyle(.pink).font(.system(size: 10))
            .offset(y: up ? -22 : -6).opacity(up ? 0 : 1)
            .onAppear { withAnimation(.easeOut(duration: 1.1)) { up = true } }
    }
}

/// Gorunumun penceresini verir (dock paneli).
struct WindowReader: NSViewRepresentable {
    let found: (NSWindow?) -> Void

    final class Probe: NSView {
        var found: ((NSWindow?) -> Void)?
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            found?(window)
        }
    }

    func makeNSView(context: Context) -> Probe {
        let view = Probe()
        view.found = found
        return view
    }
    func updateNSView(_ nsView: Probe, context: Context) { nsView.found = found }
}

@MainActor
final class PetWalkState: ObservableObject {
    @Published var step = false
    var flipped = false
    var kind = "cat"
    var color = "ginger"
}

private struct WalkingPet: View {
    @ObservedObject var state: PetWalkState
    var body: some View {
        PetSprite(kind: state.kind, color: state.color, pose: state.step ? .step : .stand, flipped: state.flipped)
    }
}

/// Dock'un ust kenari boyunca yuruyen hayvan: dock'un ustunde saydam bir panel.
@MainActor
final class PetWalker {
    static let shared = PetWalker()
    private var panel: NSPanel?
    private var timer: Timer?
    private weak var dock: NSWindow?
    private let state = PetWalkState()
    private var x: CGFloat = 0
    private var right = true
    private let size = NSSize(width: 44, height: 30)

    func walk(kind: String, color: String, along window: NSWindow, walksOn: Bool, panelOpen: Bool) {
        let frame = window.frame
        let reduced = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        guard PetMath.canWalk(isPreview: false, walksOn: walksOn, reducedMotion: reduced, alreadyWalking: timer != nil, panelOpen: panelOpen,
                              horizontal: frame.width > frame.height, dockShown: window.isVisible,
                              fullscreen: NotchGeometry.fullscreenInFront()) else { return }
        dock = window
        state.kind = kind
        state.color = color
        right = Bool.random()
        state.flipped = !right
        x = right ? frame.minX + 8 : frame.maxX - size.width - 8
        let panel = self.panel ?? makePanel()
        panel.level = window.level
        place()
        panel.orderFrontRegardless()
        timer = Timer.scheduledTimer(withTimeInterval: 0.12, repeats: true) { _ in
            MainActor.assumeIsolated { PetWalker.shared.advance() }
        }
    }

    private func makePanel() -> NSPanel {
        let panel = NSPanel(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = true
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle]
        panel.contentView = NSHostingView(rootView: WalkingPet(state: state).frame(width: size.width, height: size.height))
        self.panel = panel
        return panel
    }

    private func place() {
        guard let dock else { return }
        panel?.setFrame(NSRect(x: x, y: dock.frame.maxY - 6, width: size.width, height: size.height), display: true)
    }

    private func advance() {
        guard let dock else { return stop() }
        let frame = dock.frame
        x += right ? 3 : -3
        state.step.toggle()
        let done = right ? x > frame.maxX - size.width - 8 : x < frame.minX + 8
        if done || PetMath.mustStop(dockShown: dock.isVisible, fullscreen: false,
                                    reducedMotion: NSWorkspace.shared.accessibilityDisplayShouldReduceMotion) {
            return stop()
        }
        place()
    }

    private func stop() {
        timer?.invalidate()
        timer = nil
        panel?.orderOut(nil)
    }
}

// MARK: - Zar ve cark

@MainActor
final class ChanceMemory: ObservableObject {
    static let shared = ChanceMemory()
    @Published var last: [String: String] = [:]
}

struct ChanceWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @ObservedObject private var memory = ChanceMemory.shared
    @State private var open = false

    var body: some View {
        Group {
            if item.effectiveVariant == "text" {
                IconTile(symbol: "dice.fill", color: brushColor("AccentRedBrush"),
                         value: memory.last[item.id].map { L.t("Last: {0}", $0) } ?? L.t("Dice and wheel"), style: style, width: style.itemHeight * 3)
            } else {
                Image(systemName: "dice.fill").font(.system(size: style.iconSize * 0.58)).foregroundStyle(brushColor("AccentRedBrush"))
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { open = true }
        .help(L.t("Click to roll the dice, flip a coin or spin the wheel."))
        .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { ChancePanel(item: item, model: model, memory: memory) }
    }
}

private struct ChancePanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    @ObservedObject var memory: ChanceMemory
    @State private var tab = 0
    @State private var dice: [Int] = [6]
    @State private var coin: String?
    @State private var angle: Double = 0
    @State private var spinning = false
    @State private var winner: String?
    @State private var optionsText = ""

    private var count: Int { min(max(Int(item.numberSetting("dice", default: 1)), 1), 3) }
    private var options: [String] {
        let list = Chance.options(item.stringSetting("options", default: ""))
        return list.count >= 2 ? list : [L.t("Yes"), L.t("No")]
    }

    var body: some View {
        WidgetPanel(title: L.t("Chance"), symbol: "dice", width: .standard) {
            Picker("", selection: $tab) {
                Text(L.t("Dice")).tag(0)
                Text(L.t("Coin")).tag(1)
                Text(L.t("Wheel")).tag(2)
            }
            .pickerStyle(.segmented).labelsHidden()
            switch tab {
            case 0: diceView
            case 1: coinView
            default: wheelView
            }
        }
        .onAppear { optionsText = item.stringSetting("options", default: "") }
    }

    private var diceView: some View {
        VStack(spacing: 10) {
            HStack(spacing: 10) {
                ForEach(Array(dice.enumerated()), id: \.offset) { _, value in
                    Image(systemName: "die.face.\(value).fill").font(.system(size: 44)).foregroundStyle(brushColor("AccentRedBrush"))
                }
            }
            if dice.count > 1 { Text(L.t("Total {0}", dice.reduce(0, +))).font(.callout) }
            HStack {
                Picker("", selection: Binding(get: { count }, set: { model.setSetting(item.id, "dice", .number(Double($0))) })) {
                    Text(verbatim: "1").tag(1); Text(verbatim: "2").tag(2); Text(verbatim: "3").tag(3)
                }
                .pickerStyle(.segmented).labelsHidden().frame(width: 110)
                Spacer()
                Button(L.t("Roll")) {
                    var random = SystemRandomNumberGenerator()
                    withAnimation(.spring(duration: 0.3)) { dice = Chance.dice(count, using: &random) }
                    memory.last[item.id] = dice.map(String.init).joined(separator: " + ")
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var coinView: some View {
        VStack(spacing: 10) {
            ZStack {
                Circle().fill(LinearGradient(colors: [.yellow, .orange], startPoint: .top, endPoint: .bottom)).frame(width: 70, height: 70)
                Text(coin ?? "?").font(.headline).foregroundStyle(.black.opacity(0.7))
            }
            Button(L.t("Flip")) {
                let result = Bool.random() ? L.t("Heads") : L.t("Tails")
                withAnimation(.spring(duration: 0.4)) { coin = result }
                memory.last[item.id] = result
            }
            .keyboardShortcut(.defaultAction)
        }
        .frame(maxWidth: .infinity)
    }

    private var wheelView: some View {
        VStack(spacing: 8) {
            ZStack(alignment: .top) {
                Wheel(options: options).rotationEffect(.degrees(angle)).frame(width: 170, height: 170)
                Image(systemName: "arrowtriangle.down.fill").foregroundStyle(.primary).offset(y: -6)
            }
            Text(winner ?? " ").font(.headline)
            Button(L.t("Spin")) {
                guard !spinning else { return }
                let index = Int.random(in: 0..<options.count)
                let target = Chance.wheelAngle(index: index, count: options.count, turns: 5, jitter: Double.random(in: -0.3...0.3))
                spinning = true
                winner = nil
                let base = angle - angle.truncatingRemainder(dividingBy: 360)
                withAnimation(.timingCurve(0.1, 0.7, 0.2, 1, duration: 3)) { angle = base + target }
                Task { @MainActor in
                    try? await Task.sleep(for: .seconds(3))
                    winner = options[Chance.sliceAt(angle: angle, count: options.count)]
                    memory.last[item.id] = winner
                    spinning = false
                }
            }
            .keyboardShortcut(.defaultAction)
            Text(L.t("Options, one per line (up to 12):")).font(.caption).frame(maxWidth: .infinity, alignment: .leading)
            TextEditor(text: $optionsText).font(.callout).frame(height: 60)
                .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
                .onChange(of: optionsText) { model.setSetting(item.id, "options", .string(optionsText)) }
        }
        .frame(maxWidth: .infinity)
    }
}

private struct Wheel: View {
    let options: [String]
    private static let colors: [Color] = [.red, .orange, .yellow, .green, .teal, .blue, .indigo, .purple, .pink, .mint, .cyan, .brown]

    var body: some View {
        Canvas { context, size in
            let r = min(size.width, size.height) / 2
            let center = CGPoint(x: size.width / 2, y: size.height / 2)
            let slice = 360.0 / Double(options.count)
            for (i, option) in options.enumerated() {
                // Dilimler tepeden saat yonunde (Chance.wheelAngle ile ayni).
                let start = Angle.degrees(-90 + Double(i) * slice), end = Angle.degrees(-90 + Double(i + 1) * slice)
                var path = Path()
                path.move(to: center)
                path.addArc(center: center, radius: r, startAngle: start, endAngle: end, clockwise: false)
                path.closeSubpath()
                context.fill(path, with: .color(Self.colors[i % Self.colors.count].opacity(0.85)))
                let middle = Angle.degrees(-90 + (Double(i) + 0.5) * slice)
                let point = CGPoint(x: center.x + cos(middle.radians) * r * 0.62, y: center.y + sin(middle.radians) * r * 0.62)
                context.draw(Text(option).font(.system(size: 10, weight: .semibold)).foregroundStyle(.white), at: point)
            }
        }
    }
}

// MARK: - Skorlar

struct SportsWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var matches = Poller<[MatchInfo]>()
    @StateObject private var f1 = Poller<F1Data>()
    @State private var open = false
    @State private var seen: [String: MatchInfo] = [:]

    struct F1Data {
        let races: [RaceInfo]
        let last: RaceResult?
        let standings: [DriverStanding]
    }

    private var league: String {
        let l = item.stringSetting("league", default: "soccer/tur.1")
        return SportsService.leagues.contains { $0.id == l } ? l : "soccer/tur.1"
    }
    private var teams: [String] {
        item.stringSetting("teams", default: "").split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }
    private var followed: [MatchInfo] {
        let all = matches.value ?? []
        return teams.isEmpty ? all : all.filter { $0.involves(teams) }
    }

    /// Dock'ta gosterilecek mac: suren, yoksa siradaki, yoksa son biten.
    private var featured: MatchInfo? {
        followed.first { $0.state == .live } ?? followed.first { $0.state == .scheduled } ?? followed.last { $0.state == .finished }
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start() }
            .onChange(of: league) { start() }
            .onReceive(matches.$value) { checkGoals($0 ?? []) }
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    private func start() {
        if league == "f1" {
            f1.start(key: "f1", every: 1800) {
                let data = try await SportsService.formulaOne()
                return F1Data(races: data.races, last: data.last, standings: data.standings)
            }
        } else {
            let l = league
            matches.start(key: l, every: 90) { try await SportsService.week(league: l, today: LocalDay(Date())) }
        }
    }

    private func score(_ m: MatchInfo) -> String { "\(m.homeScore ?? 0) - \(m.awayScore ?? 0)" }
    private func short(_ name: String, _ abbreviation: String?) -> String { abbreviation ?? String(name.prefix(3)).uppercased() }

    private func when(_ m: MatchInfo) -> String {
        switch m.state {
        case .live: return m.detail
        case .finished: return L.t("Full time")
        case .scheduled:
            let day = LocalDay(m.start), today = LocalDay(Date())
            let prefix = day == today ? L.t("Today") : day == today.adding(days: 1) ? L.t("Tomorrow") : DurationText.day(m.start)
            return prefix + " " + DurationText.time(m.start)
        }
    }

    @ViewBuilder private var tile: some View {
        if league == "f1" {
            if let next = f1.value?.races.first(where: { $0.start > Date() }) {
                IconTile(symbol: "flag.checkered", value: next.name, detail: DurationText.day(next.start) + " " + DurationText.time(next.start),
                         style: style, width: style.itemHeight * 3.2)
            } else {
                IconTile(symbol: "flag.checkered", color: .secondary, value: f1.failed ? L.t("Scores couldn't be loaded.") : L.t("Formula 1"), style: style)
            }
        } else if let m = featured {
            if item.effectiveVariant == "compact" {
                VStack(spacing: 0) {
                    Text(m.state == .scheduled ? DurationText.time(m.start) : score(m))
                        .font(.system(size: style.height * 0.2, weight: .semibold)).monospacedDigit()
                        .foregroundStyle(m.state == .live ? .green : .primary)
                    Text("\(short(m.home, m.homeShort))·\(short(m.away, m.awayShort))").font(.system(size: style.height * 0.12)).foregroundStyle(.secondary)
                }
                .help("\(m.home) - \(m.away)")
            } else {
                HStack(spacing: 6) {
                    if m.state == .live { Circle().fill(.green).frame(width: 6, height: 6) }
                    TileText(value: "\(short(m.home, m.homeShort)) \(m.state == .scheduled ? "-" : score(m)) \(short(m.away, m.awayShort))",
                             detail: when(m), style: style)
                }
                .help("\(m.home) - \(m.away)")
            }
        } else {
            IconTile(symbol: "sportscourt", color: .secondary,
                     value: matches.failed ? L.t("Scores couldn't be loaded.") : matches.value == nil ? L.t("Loading…") : L.t("No matches this week"),
                     style: style, width: style.itemHeight * 3)
        }
    }

    /// Takip edilen takim gol atinca ve mac bitince centikte haber (Windows: Scored).
    private func checkGoals(_ list: [MatchInfo]) {
        defer { for m in list { seen[m.id] = m } }
        guard item.boolSetting("notify", default: true), !teams.isEmpty, !seen.isEmpty else { return }
        for m in list where m.involves(teams) {
            let before = seen[m.id]
            if SportsParser.scored(before: before, now: m) {
                let homeScored = (m.homeScore ?? 0) > (before?.homeScore ?? 0)
                NotchCenter.shared.show(NotchAlert(symbol: "soccerball", title: L.t("Goal for {0}!", homeScored ? m.home : m.away),
                                                   detail: "\(m.home) \(score(m)) \(m.away)", tint: .green, confetti: true))
            } else if before?.state == .live && m.state == .finished {
                NotchCenter.shared.show(NotchAlert(symbol: "flag.checkered", title: L.t("Final · {0}", score(m)), detail: "\(m.home) - \(m.away)"))
            }
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Scores"), symbol: "sportscourt", width: .standard) {
            Button { league == "f1" ? f1.refresh() : matches.refresh() } label: { Image(systemName: "arrow.clockwise") }.help(L.t("Refresh"))
        } content: {
            if league == "f1" {
                f1Panel
            } else {
                if followed.isEmpty {
                    Text(teams.isEmpty ? L.t("No matches this week") : L.t("Check the team names in the widget settings.")).font(.caption).foregroundStyle(.secondary)
                }
                ScrollView {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(followed, id: \.id) { m in
                            HStack {
                                Text(m.home).lineLimit(1).frame(maxWidth: .infinity, alignment: .trailing)
                                Text(m.state == .scheduled ? DurationText.time(m.start) : score(m)).monospacedDigit().font(.callout.weight(.semibold))
                                    .foregroundStyle(m.state == .live ? .green : .primary).frame(width: 54)
                                Text(m.away).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading)
                            }
                            .font(.callout)
                            .help(when(m))
                        }
                    }
                }
                .frame(maxHeight: 260)
            }
            Divider()
            Picker(L.t("League"), selection: Binding(get: { league }, set: { model.setSetting(item.id, "league", .string($0)) })) {
                ForEach(SportsService.leagues, id: \.id) { Text(verbatim: $0.name).tag($0.id) }
            }
            if league != "f1" {
                TextField(L.t("Teams to follow"), text: Binding(get: { item.stringSetting("teams", default: "") },
                                                                set: { model.setSetting(item.id, "teams", .string($0)) }))
                Text(L.t("Separated by commas, e.g. Galatasaray, Real Madrid. Empty: every match of the league.")).font(.caption2).foregroundStyle(.secondary)
                Toggle(L.t("Goal alerts in the notch"), isOn: Binding(get: { item.boolSetting("notify", default: true) },
                                                                      set: { model.setSetting(item.id, "notify", .bool($0)) }))
            }
        }
    }

    @ViewBuilder private var f1Panel: some View {
        if let data = f1.value {
            if let next = data.races.first(where: { $0.start > Date() }) {
                Text(L.t("Next race")).font(.caption.weight(.semibold))
                Text(next.name).font(.headline)
                Text("\(next.circuit), \(next.country) · \(DurationText.day(next.start)) \(DurationText.time(next.start))").font(.caption)
            } else {
                Text(L.t("No race left this season")).font(.caption)
            }
            if let last = data.last {
                Text(L.t("Last race: {0}", last.name)).font(.caption.weight(.semibold))
                ForEach(Array(last.podium.enumerated()), id: \.offset) { i, driver in Text("\(i + 1). \(driver)").font(.caption) }
            }
            if !data.standings.isEmpty {
                Text(L.t("Drivers' championship")).font(.caption.weight(.semibold))
                ForEach(data.standings.prefix(5), id: \.position) { s in
                    Text("\(s.position). \(s.driver) · " + L.t("{0} pts · {1}", Int(s.points.rounded()), s.team)).font(.caption)
                }
            }
            Text(L.t("Formula 1 data from Jolpica (the Ergast archive).")).font(.caption2).foregroundStyle(.secondary)
        } else {
            Text(f1.failed ? L.t("Scores couldn't be loaded.") : L.t("Loading…")).font(.caption)
        }
    }
}
