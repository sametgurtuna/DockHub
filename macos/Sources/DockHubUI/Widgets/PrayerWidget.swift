import AppKit
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Namaz vakitleri (1.6). Windows karsiligi: Widgets/Info/PrayerWidget.cs (ayni ayar anahtarlari: method, school, alert,
/// fromWeather, place). Bu Mac'te hesaplanir; sonraki vakit ve geri sayim dock'ta, gunun vakitleri panelde, vakit
/// girince centikte kisa uyari.
struct PrayerWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @State private var now = Date()
    @State private var open = false
    @State private var alerted: Date?
    private let tick = Timer.publish(every: 20, on: .main, in: .common).autoconnect()

    static var country: String { Locale.current.region?.identifier ?? "" }

    private var place: GeoPlace? { PlaceResolver.resolve(item, items: model.items) }
    private var method: PrayerMethod {
        PrayerTimes.resolve(PrayerMethod(rawValue: item.stringSetting("method", default: "Auto")) ?? .auto, country: Self.country)
    }
    private var school: AsrSchool {
        PrayerTimes.resolve(AsrSchool(rawValue: item.stringSetting("school", default: "Auto")) ?? .auto, country: Self.country)
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onReceive(tick) { date in
                now = date
                alertIfDue()
            }
            .showcaseOpens($open).dockPopover(isPresented: $open) {
                PrayerPanel(item: item, model: model, place: place, method: method, school: school, now: now)
            }
    }

    @ViewBuilder private var tile: some View {
        if let place {
            let next = PrayerTimes.next(now, latitude: place.latitude, longitude: place.longitude, method: method, school: school)
            let left = PrayerTimes.countdown(next.time.timeIntervalSince(now))
            if item.effectiveVariant == "countdown" {
                TileText(value: left, detail: prayerName(next.prayer), style: style)
                    .help("\(prayerName(next.prayer)) \(DurationText.time(next.time))")
            } else {
                IconTile(symbol: "moon.stars", color: .green, value: "\(prayerName(next.prayer)) \(DurationText.time(next.time))",
                         detail: L.t("in {0}", left), style: style)
            }
        } else {
            IconTile(symbol: "moon.stars", color: .secondary, value: L.t("Choose a city"), style: style)
        }
    }

    /// Her vakit icin bir kez, iki dakika icinde: centikte kisa uyari. Gunes imsaki bitirir; onun icin uyari yok.
    private func alertIfDue() {
        guard item.boolSetting("alert", default: true), let place else { return }
        let day = PrayerTimes.day(for: now, latitude: place.latitude, longitude: place.longitude, method: method, school: school)
        for (prayer, time) in day.all where prayer != .sunrise && time <= now && now.timeIntervalSince(time) <= 120 && alerted != time {
            alerted = time
            NotchCenter.shared.show(NotchAlert(symbol: "moon.stars", title: L.t("Time for {0}", prayerName(prayer)),
                                               detail: "\(DurationText.time(time)) · \(place.name)", tint: .green, duration: 12))
        }
    }
}

func prayerName(_ prayer: Prayer) -> String {
    switch prayer {
    case .fajr: L.t("Fajr")
    case .sunrise: L.t("Sunrise")
    case .dhuhr: L.t("Dhuhr")
    case .asr: L.t("Asr")
    case .maghrib: L.t("Maghrib")
    case .isha: L.t("Isha")
    }
}

func prayerMethodName(_ method: PrayerMethod) -> String {
    switch method {
    case .turkey: L.t("Diyanet (Turkey)")
    case .egyptian: L.t("Egyptian General Authority")
    case .karachi: L.t("University of Islamic Sciences, Karachi")
    case .ummAlQura: L.t("Umm al-Qura, Makkah")
    case .dubai: L.t("Dubai")
    case .qatar: L.t("Qatar")
    case .kuwait: L.t("Kuwait")
    case .northAmerica: L.t("Islamic Society of North America")
    case .singapore: L.t("Singapore, Malaysia and Indonesia")
    case .tehran: L.t("Institute of Geophysics, Tehran")
    case .auto, .muslimWorldLeague: L.t("Muslim World League")
    }
}

private struct PrayerPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    let place: GeoPlace?
    let method: PrayerMethod
    let school: AsrSchool
    let now: Date
    @State private var editing = false

    var body: some View {
        WidgetPanel(title: L.t("Prayer times"), symbol: "moon.stars", width: .standard) {
            Button { editing.toggle() } label: { Image(systemName: "gearshape") }.help(L.t("Settings"))
        } content: {
            if editing || place == nil {
                settings
            }
            if let place {
                let day = PrayerTimes.day(for: now, latitude: place.latitude, longitude: place.longitude, method: method, school: school)
                let current = PrayerTimes.current(now, day)
                let next = PrayerTimes.next(now, latitude: place.latitude, longitude: place.longitude, method: method, school: school)
                VStack(alignment: .leading, spacing: 2) {
                    Text(L.t("{0} in {1}", prayerName(next.prayer), PrayerTimes.countdown(next.time.timeIntervalSince(now)))).font(.title3.weight(.semibold))
                    Text("\(place.name) · \(now.formatted(.dateTime.weekday(.wide).day().month(.wide)))").font(.caption).foregroundStyle(.secondary)
                }
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 4) {
                    ForEach(day.all, id: \.prayer) { entry in
                        GridRow {
                            Text(prayerName(entry.prayer))
                            Text(DurationText.time(entry.time)).monospacedDigit()
                        }
                        .fontWeight(entry.prayer == current ? .semibold : .regular)
                        .foregroundStyle(entry.prayer == current ? Color.accentColor : entry.prayer == .sunrise ? .secondary : .primary)
                    }
                    let tomorrow = PrayerTimes.day(for: now.addingTimeInterval(86_400), latitude: place.latitude, longitude: place.longitude,
                                                   method: method, school: school)
                    GridRow {
                        Text(L.t("Tomorrow's {0}", prayerName(.fajr))).foregroundStyle(.secondary)
                        Text(DurationText.time(tomorrow.fajr)).monospacedDigit().foregroundStyle(.secondary)
                    }
                }
                Text(L.t("{0}. Worked out on this Mac; it can differ by a minute or two from your mosque's timetable.", prayerMethodName(method)))
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder private var settings: some View {
        PlacePicker(item: item, model: model)
        Picker(L.t("Calculation method"), selection: Binding(
            get: { PrayerMethod(rawValue: item.stringSetting("method", default: "Auto")) ?? .auto },
            set: { model.setSetting(item.id, "method", .string($0.rawValue)) })) {
            Text(L.t("By country: {0}", prayerMethodName(PrayerTimes.forCountry(PrayerWidget.country)))).tag(PrayerMethod.auto)
            ForEach(PrayerMethod.allCases.filter { $0 != .auto }, id: \.self) { Text(prayerMethodName($0)).tag($0) }
        }
        Picker(L.t("Asr"), selection: Binding(
            get: { AsrSchool(rawValue: item.stringSetting("school", default: "Auto")) ?? .auto },
            set: { model.setSetting(item.id, "school", .string($0.rawValue)) })) {
            Text(L.t("By country")).tag(AsrSchool.auto)
            Text(L.t("Standard (Shafi'i, Maliki, Hanbali)")).tag(AsrSchool.standard)
            Text(L.t("Hanafi")).tag(AsrSchool.hanafi)
        }
        Toggle(L.t("Alert in the notch"), isOn: Binding(
            get: { item.boolSetting("alert", default: true) },
            set: { model.setSetting(item.id, "alert", .bool($0)) }))
        Divider()
    }
}
