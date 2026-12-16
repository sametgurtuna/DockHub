import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Sabah ozeti (1.6). Windows karsiligi: Services/AssistantSummary.cs.
///
/// Secilen saatte (ya da o gun ondan sonraki ilk acilista) asistan bugunun takvimi, yapilacaklari ve hatirlaticilarindan
/// birkac cumle yazar; centikte ve bildirim olarak gorunur. Saglayiciya yalniz bunlar gider; yerel modelde hicbir sey
/// Mac'ten cikmaz.
@MainActor
public enum AssistantSummary {
    private struct State: Codable {
        var lastShown: Date?
        var lastText: String?
    }

    private static var stateURL: URL { AppPaths.dataDir.appendingPathComponent("assistant-summary.json") }
    private static var timer: Timer?
    private static var busy = false

    private static var state: State {
        get { JSONStore.load(State.self, from: stateURL) ?? State() }
        set { try? JSONStore.save(newValue, to: stateURL) }
    }

    /// Son yazilan ozet (sohbetteki "Gunum" dugmesi icin).
    public static var lastText: String? { state.lastText }

    public static func start() {
        guard timer == nil else { return }
        timer = Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { _ in
            MainActor.assumeIsolated { check() }
        }
        check()
    }

    private static func check() {
        let config = AssistantCenter.shared.config
        guard config.assistantEnabled, config.assistantDailySummary, !busy else { return }
        guard AssistantLogic.summaryDue(now: Date(), time: config.assistantSummaryTime, lastShown: state.lastShown) else { return }
        Task { _ = await show(manual: false) }
    }

    /// Ozeti simdi yazar ve gosterir (Ayarlar'daki "Simdi goster" ya da vakti geldiginde). Basarida nil.
    @discardableResult
    public static func show(manual: Bool) async -> String? {
        guard !busy else { return nil }
        let center = AssistantCenter.shared
        if let reason = center.notReady() { return manual ? reason : nil }
        busy = true
        defer { busy = false }
        // Gunu once isaretle: basarisizlik her dakika yeniden denenmesin.
        var saved = state
        saved.lastShown = Date()
        state = saved
        let request = await buildRequest(center.config)
        guard let text = await center.complete(system: "You write short, warm daily summaries for a dock app. No markdown.", prompt: request) else {
            return manual ? L.t("The summary couldn't be written. Check Settings › Assistant.") : nil
        }
        saved.lastText = text
        state = saved
        NotchCenter.shared.show(NotchAlert(symbol: "sparkles", title: L.t("Your day"), detail: text, tint: .purple, duration: 20))
        Notifier.gonder(baslik: L.t("Your day"), metin: text, id: "assistant-summary")
        return nil
    }

    private static func widgets(_ id: String, _ config: AppConfig) -> [DockItem] {
        config.items.flatMap { item in [item] + (item.children ?? []) }.filter { $0.widget == id }
    }

    private static func buildRequest(_ config: AppConfig) async -> String {
        let calendar = Calendar.current
        let time = DateFormatter()
        time.locale = Locale(identifier: "en_US_POSIX")
        time.dateFormat = "HH:mm"

        var events: [String] = []
        var seen = Set<String>()
        let links = widgets("calendar", config).flatMap {
            $0.stringSetting("feeds", default: "").split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
        }.filter { !$0.isEmpty && seen.insert($0).inserted }
        if !links.isEmpty, let entries = try? await CalendarFeeds.upcoming(links, days: 1) {
            let today = Date()
            events = entries.filter { calendar.isDate($0.start, inSameDayAs: today) || ($0.allDay && $0.start <= today && $0.end > today) }
                .map { $0.allDay ? $0.title : "\(time.string(from: $0.start)) \($0.title)" }
        }

        let todos = widgets("todo", config).flatMap { TodoService.loadLocal($0.id).items.map(\.text) }.prefix(8)
        let reminders = AssistantMacTools.remindersToday(config)

        var headlines: [String] = []
        if config.assistantSummaryNews, let feed = FeedParser.suggestions(for: L.code).first(where: { $0.topic == "News" }) {
            headlines = await NewsService.load([feed.url]).items.prefix(3).map(\.title)
        }
        return AssistantLogic.summaryRequest(now: Date(), languageCode: L.code, events: events, todos: Array(todos), weather: nil,
                                             reminders: reminders, headlines: headlines)
    }
}
