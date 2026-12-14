import AppKit
import SwiftUI
import Combine
import DockHubCore
import DockHubPlatform

// Toplantilar ve aliskanliklar (Windows: Widgets/Habits). Veri bicimleri Windows'la ayni.

// MARK: - Toplantilar

struct MeetingsWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var events = Poller<[CalendarEntry]>()
    @State private var now = Date()
    @State private var open = false
    private let tick = Timer.publish(every: 20, on: .main, in: .common).autoconnect()

    private static func flatten(_ items: [DockItem]) -> [DockItem] { items.flatMap { [$0] + flatten($0.children ?? []) } }

    private static func lines(_ text: String) -> [String] {
        text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }

    /// Kendi baglantilari, istenirse dock'taki Takvim widget'larinin baglantilari (Windows: Feeds()).
    private var feeds: [String] {
        var list = Self.lines(item.stringSetting("feeds", default: ""))
        if item.boolSetting("useCalendarFeeds", default: true) {
            for calendar in Self.flatten(model.items) where calendar.widget == "calendar" {
                list += Self.lines(calendar.stringSetting("feeds", default: ""))
            }
        }
        var seen = Set<String>()
        return list.filter { seen.insert($0.lowercased()).inserted }
    }

    private var timed: [CalendarEntry] { (events.value ?? []).filter { !$0.allDay }.sorted { $0.start < $1.start } }

    private var today: [CalendarEntry] {
        timed.filter { Calendar.current.isDateInToday($0.start) || ($0.start < now && $0.end > now) }
    }

    /// Suren toplanti, yoksa bugunun siradaki toplantisi.
    private var meeting: CalendarEntry? {
        MeetingMath.current(timed, now: now, start: \.start, end: \.end, allDay: \.allDay)
            ?? today.first { $0.start > now }
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start() }
            .onChange(of: feeds) { start() }
            .onReceive(tick) { now = $0; updateNotch() }
            .onReceive(events.$value) { _ in updateNotch() }
            .help(meeting.map { "\($0.title) · \(when($0))" } ?? message)
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { panel }
    }

    private var message: String {
        if feeds.isEmpty { return L.t("Add a calendar link in the widget settings, or add a Calendar widget.") }
        if events.failed { return L.t("The calendar couldn't be loaded. Check the link.") }
        return L.t("No more meetings today")
    }

    private func start() {
        let links = feeds
        guard !links.isEmpty else { return }
        events.start(key: links.joined(separator: "\n"), every: 15 * 60) { try await CalendarFeeds.upcoming(links, days: 2) }
    }

    static func left(_ span: TimeInterval) -> String {
        if span < 60 { return L.t("now") }
        if span < 3600 { return L.t("{0} min", Int((span / 60).rounded(.up))) }
        if span < 86_400 { return L.t("{0} h {1} min", Int(span / 3600), Int(span.truncatingRemainder(dividingBy: 3600) / 60)) }
        return L.t("{0} d", Int((span / 86_400).rounded()))
    }

    private func when(_ m: CalendarEntry) -> String {
        if m.start <= now { return L.t("Ends in {0}", Self.left(m.end.timeIntervalSince(now))) }
        if Calendar.current.isDateInToday(m.start) { return L.t("In {0} · {1}", Self.left(m.start.timeIntervalSince(now)), DurationText.time(m.start)) }
        return L.t("Tomorrow {0}", DurationText.time(m.start))
    }

    /// Bes dakika kala centikte geri sayim ve Katil (Windows: ActivityRequest).
    private func updateNotch() {
        guard let next = timed.first(where: { $0.start > now }), next.start.timeIntervalSince(now) <= 5 * 60 else {
            if let shown = NotchCenter.shared.meeting, shown.start <= now || !timed.contains(where: { $0.start == shown.start && $0.title == shown.title }) {
                NotchCenter.shared.setMeeting(nil)
            }
            return
        }
        NotchCenter.shared.setMeeting(NotchMeeting(title: next.title, start: next.start, joinURL: next.joinURL.flatMap(URL.init(string:))))
    }

    @ViewBuilder private var tile: some View {
        let running = meeting.map { $0.start <= now } ?? false
        if item.effectiveVariant == "timeline" {
            IconTile(symbol: "person.2.fill", color: brushColor("AccentBlueBrush"), value: meeting?.title ?? L.t("Meetings"),
                     detail: meeting.map(when) ?? message, style: style, width: style.itemHeight * 3.2)
        } else {
            let value: Double = {
                guard let m = meeting else { return 0 }
                if running { return MeetingMath.progress(start: m.start, end: m.end, now: now) }
                return max(0, 1 - m.start.timeIntervalSince(now) / 3600)
            }()
            ProgressRing(value: value, color: brushColor(running ? "AccentOrangeBrush" : "AccentBlueBrush")) {
                VStack(spacing: 0) {
                    Text(meeting.map { running ? Self.left($0.end.timeIntervalSince(now)) : DurationText.time($0.start) } ?? "–")
                        .font(.system(size: style.height * 0.13, weight: .semibold)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
                    Text(running ? L.t("Left") : L.t("Next")).font(.system(size: style.height * 0.1)).foregroundStyle(.secondary)
                }
                .padding(3)
            }
            .frame(width: style.itemHeight * 0.82, height: style.itemHeight * 0.82)
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Today's meetings"), symbol: "person.2", width: .standard) {
            Button { events.refresh() } label: { Image(systemName: "arrow.clockwise") }.help(L.t("Refresh"))
        } content: {
            if today.isEmpty {
                PanelEmptyState(symbol: "calendar", title: message)
            }
            ForEach(Array(today.enumerated()), id: \.offset) { _, e in
                let past = e.end <= now
                HStack(alignment: .center) {
                    RoundedRectangle(cornerRadius: 2).fill(brushColor(e.start <= now && !past ? "AccentOrangeBrush" : "AccentBlueBrush"))
                        .frame(width: 3, height: 30)
                    VStack(alignment: .leading, spacing: 1) {
                        Text(e.title).font(.callout.weight(.medium)).lineLimit(1)
                        Text("\(DurationText.time(e.start))–\(DurationText.time(e.end)) · \(past ? L.t("Over") : when(e))")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    if !past, let link = e.joinURL, let url = URL(string: link) {
                        Button(L.t("Join")) { NSWorkspace.shared.open(url) }
                    }
                }
                .opacity(past ? 0.55 : 1)
            }
            if let tomorrow = timed.first(where: { Calendar.current.isDateInTomorrow($0.start) }) {
                HStack {
                    Text(L.t("First tomorrow")).foregroundStyle(.secondary)
                    Spacer()
                    Text("\(DurationText.time(tomorrow.start)) · \(tomorrow.title)").lineLimit(1)
                }
                .font(.caption)
            }
            Text(L.t("Five minutes before a meeting, a countdown with Join appears in the notch.")).font(.caption).foregroundStyle(.secondary)
            Divider()
            Toggle(L.t("Use the Calendar widget's links"), isOn: Binding(get: { item.boolSetting("useCalendarFeeds", default: true) },
                                                                       set: { model.setSetting(item.id, "useCalendarFeeds", .bool($0)) }))
            Text(L.t("Calendar links (.ics), one per line:")).font(.caption)
            FeedEditor(text: item.stringSetting("feeds", default: "")) { model.setSetting(item.id, "feeds", .string($0)) }
        }
    }
}

/// Satir satir baglanti alani; odak kaybinda ya da Enter'la kaydeder.
private struct FeedEditor: View {
    @State var text: String
    let save: (String) -> Void

    var body: some View {
        TextEditor(text: $text)
            .font(.caption.monospaced())
            .frame(height: 52)
            .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
            .onDisappear { save(text) }
            .onChange(of: text) { save(text) }
    }
}

// MARK: - Aliskanliklar

struct Habit: Codable, Equatable, Identifiable {
    var id: String = String(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(8)).lowercased()
    var name: String
    /// Yapilan gunler, yyyy-MM-dd.
    var done: [String] = []

    var days: Set<LocalDay> {
        Set(done.compactMap { text in
            let p = text.split(separator: "-").compactMap { Int($0) }
            return p.count == 3 ? LocalDay(p[0], p[1], p[2]) : nil
        })
    }
}

struct HabitData: Codable, Equatable {
    var habits: [Habit] = []
}

struct HabitsWidget: View {
    let item: DockItem
    let style: DockStyle
    @StateObject private var file: ItemFile<HabitData>
    @State private var open = false
    @State private var now = Date()
    private let tick = Timer.publish(every: 60, on: .main, in: .common).autoconnect()
    static let colors = ["AccentGreenBrush", "AccentBlueBrush", "AccentMagentaBrush", "AccentOrangeBrush", "AccentCyanBrush"]
    static let maxHabits = 5

    init(item: DockItem, style: DockStyle) {
        self.item = item
        self.style = style
        _file = StateObject(wrappedValue: ItemFile(widget: "habits", itemId: item.id, empty: HabitData()))
    }

    private var today: LocalDay { LocalDay(now) }

    /// Son yedi gunde yapilanlarin orani (halkanin dolulugu).
    private func week(_ habit: Habit) -> Int {
        let days = habit.days
        return (0..<7).filter { days.contains(today.adding(days: -$0)) }.count
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onReceive(tick) { now = $0 }
            .help(file.value.habits.isEmpty ? L.t("Click to add a habit.")
                  : file.value.habits.map { "\($0.days.contains(today) ? "✓" : "○") \($0.name)  ·  " + L.t("{0}-day streak", HabitMath.streak($0.days, today: today)) }
                    .joined(separator: "\n"))
            .showcaseOpens($open).popover(isPresented: $open, arrowEdge: .top) { HabitsPanel(file: file, today: today) }
    }

    @ViewBuilder private var tile: some View {
        let habits = file.value.habits
        if habits.isEmpty {
            IconTile(symbol: "target", color: brushColor("AccentGreenBrush"), value: L.t("Habits"), detail: L.t("Click to add one"), style: style)
        } else if item.effectiveVariant == "list" {
            VStack(alignment: .leading, spacing: 0) {
                ForEach(habits.prefix(3)) { h in
                    HStack(spacing: 3) {
                        Image(systemName: h.days.contains(today) ? "checkmark.circle.fill" : "circle")
                            .foregroundStyle(brushColor(Self.colors[(habits.firstIndex(of: h) ?? 0) % Self.colors.count]))
                        Text(h.name).lineLimit(1)
                    }
                    .font(.system(size: style.height * 0.12))
                }
            }
            .frame(maxWidth: style.itemHeight * 2.6, alignment: .leading)
        } else {
            let size = style.itemHeight * 0.84
            ZStack {
                ForEach(Array(habits.enumerated()), id: \.element.id) { i, h in
                    let inset = CGFloat(i) * size * 0.1
                    ProgressRing(value: Double(week(h)) / 7, color: brushColor(Self.colors[i % Self.colors.count]), lineWidth: size * 0.07)
                        .padding(inset)
                }
            }
            .frame(width: size, height: size)
        }
    }
}

private struct HabitsPanel: View {
    @ObservedObject var file: ItemFile<HabitData>
    let today: LocalDay
    @State private var name = ""
    @State private var removing: Habit?

    var body: some View {
        WidgetPanel(title: L.t("Habits"), symbol: "target", width: .wide) {
            if file.value.habits.isEmpty {
                PanelEmptyState(symbol: "target", title: L.t("No habits yet"),
                                message: L.t("Add up to five things you want to do every day. They stay on this Mac."))
                HStack {
                    ForEach([L.t("Drink water"), L.t("Read 10 pages"), L.t("Walk")], id: \.self) { suggestion in
                        Button(suggestion) { add(suggestion) }
                    }
                }
            }
            ForEach(Array(file.value.habits.enumerated()), id: \.element.id) { i, habit in row(habit, color: HabitsWidget.colors[i % HabitsWidget.colors.count]) }
            if !file.value.habits.isEmpty { YearGrid(habits: file.value.habits, today: today) }
            Text(L.t("Your habits are kept only on this Mac.")).font(.caption).foregroundStyle(.secondary)
        } footer: {
            if file.value.habits.count < HabitsWidget.maxHabits {
                HStack {
                    TextField(L.t("New habit, e.g. Drink water"), text: $name).onSubmit { add(name) }
                    Button(L.t("Add")) { add(name) }.disabled(name.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
        }
        .confirmationDialog(L.t("Remove \"{0}\"?", removing?.name ?? ""), isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } })) {
            Button(L.t("Remove"), role: .destructive) {
                if let removing { file.value.habits.removeAll { $0.id == removing.id } }
                removing = nil
            }
            Button(L.t("Cancel"), role: .cancel) { removing = nil }
        } message: {
            Text(L.t("Its history is deleted too."))
        }
    }

    private func add(_ text: String) {
        let text = text.trimmingCharacters(in: .whitespaces)
        guard !text.isEmpty, file.value.habits.count < HabitsWidget.maxHabits else { return }
        file.value.habits.append(Habit(name: text))
        name = ""
    }

    private func toggle(_ habit: Habit) {
        guard let index = file.value.habits.firstIndex(where: { $0.id == habit.id }) else { return }
        let key = today.description
        if let at = file.value.habits[index].done.firstIndex(of: key) {
            file.value.habits[index].done.remove(at: at)
        } else {
            file.value.habits[index].done.append(key)
        }
    }

    private func row(_ habit: Habit, color: String) -> some View {
        let days = habit.days
        let done = days.contains(today)
        let week = (0..<7).filter { days.contains(today.adding(days: -$0)) }.count
        return HStack {
            Image(systemName: done ? "checkmark.circle.fill" : "circle").font(.title3).foregroundStyle(brushColor(color))
            VStack(alignment: .leading, spacing: 1) {
                Text(habit.name).font(.callout.weight(.medium))
                Text(L.t("{0}-day streak · best {1} · {2}/7 this week", HabitMath.streak(days, today: today), HabitMath.longest(days), week))
                    .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            Button { removing = habit } label: { Image(systemName: "xmark.circle") }.buttonStyle(.borderless).help(L.t("Remove"))
        }
        .contentShape(Rectangle())
        .onTapGesture { toggle(habit) }
        .help(done ? L.t("Click to mark as not done today") : L.t("Click to mark as done today"))
    }
}

/// Son bir yil: her gun bir kare, o gun yapilan aliskanlik oranina gore koyulasir (Windows: HabitMath.Level).
private struct YearGrid: View {
    let habits: [Habit]
    let today: LocalDay
    private let weeks = 53

    var body: some View {
        let start = HabitMath.gridStart(today: today, weeks: weeks)
        let sets = habits.map(\.days)
        VStack(alignment: .leading, spacing: 4) {
            Text(L.t("The last year")).font(.caption).foregroundStyle(.secondary)
            Canvas { context, size in
                let cell = min(size.width / CGFloat(weeks), size.height / 7)
                for w in 0..<weeks {
                    for d in 0..<7 {
                        let day = start.adding(days: w * 7 + d)
                        guard day <= today else { continue }
                        let done = sets.filter { $0.contains(day) }.count
                        let level = HabitMath.level(done: done, total: habits.count)
                        let rect = CGRect(x: CGFloat(w) * cell, y: CGFloat(d) * cell, width: cell - 1.5, height: cell - 1.5)
                        let color = level == 0 ? Color.primary.opacity(0.08) : brushColor("AccentGreenBrush").opacity(0.25 + 0.75 * Double(level) / 4)
                        context.fill(Path(roundedRect: rect, cornerRadius: 1.5), with: .color(color))
                    }
                }
            }
            .frame(height: 7 * 7.2)
        }
    }
}
