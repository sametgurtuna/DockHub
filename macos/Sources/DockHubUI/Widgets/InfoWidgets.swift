import AppKit
import SwiftUI
import Combine
import DockHubCore
import DockHubPlatform

// Windows 1.4.3 bilgi widget'larinin Mac karsiliklari: haberler, hava kalitesi, ay ve gunes, kripto, tatiller.
// Ayar anahtarlari Windows'la ayni (feeds, usScale, fromWeather, place, coins, currency, alarms, country).

// MARK: - Haberler

struct NewsWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var news = Poller<(items: [FeedItem], failures: [String])>()
    @State private var index = 0
    @State private var open = false
    private let turn = Timer.publish(every: 8, on: .main, in: .common).autoconnect()

    private var addresses: [String] {
        let own = item.stringSetting("feeds", default: "").split(whereSeparator: \.isNewline)
            .map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        return own.isEmpty ? FeedParser.suggestions(for: L.code).prefix(3).map(\.url) : own
    }

    private var items: [FeedItem] { news.value?.items ?? [] }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start() }
            .onChange(of: addresses) { start() }
            .onReceive(turn) { _ in if !items.isEmpty { index = (index + 1) % min(items.count, 10) } }
            .showcaseOpens($open).dockPopover(isPresented: $open) { panel }
    }

    private func start() {
        let list = addresses
        news.start(key: list.joined(separator: "|"), every: 900) {
            let result = await NewsService.load(list)
            if result.items.isEmpty && !result.failures.isEmpty { throw WidgetHTTP.StatusError(status: 0) }
            return result
        }
    }

    @ViewBuilder private var tile: some View {
        if item.effectiveVariant == "icon" {
            Image(systemName: "newspaper").font(.system(size: style.iconSize * 0.55)).foregroundStyle(brushColor("AccentOrangeBrush"))
                .help(items.first?.title ?? L.t("News"))
        } else if items.isEmpty {
            IconTile(symbol: "newspaper", color: .secondary, value: news.failed ? L.t("No news yet") : L.t("Loading…"), style: style)
        } else {
            let current = items[min(index, items.count - 1)]
            HStack(spacing: 5) {
                Image(systemName: "newspaper").font(.system(size: style.iconSize * 0.45)).foregroundStyle(brushColor("AccentOrangeBrush"))
                TileText(value: current.title, detail: current.source, style: style, width: style.itemHeight * 4.5)
                    .id(current.link)
                    .transition(.opacity)
            }
            .animation(.easeInOut(duration: 0.3), value: index)
            .help(current.title)
        }
    }

    private var panel: some View {
        NewsPanel(item: item, model: model, items: items, failures: news.value?.failures ?? [], suggested: item.stringSetting("feeds", default: "").isEmpty,
                  refresh: { news.refresh() })
    }
}

private struct NewsPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    let items: [FeedItem]
    let failures: [String]
    let suggested: Bool
    let refresh: () -> Void
    @State private var editing = false
    @State private var text = ""

    var body: some View {
        WidgetPanel(title: L.t("News"), symbol: "newspaper", width: .wide) {
            Button { refresh() } label: { Image(systemName: "arrow.clockwise") }.help(L.t("Refresh"))
            Button { editing.toggle(); text = item.stringSetting("feeds", default: "") } label: { Image(systemName: "gearshape") }
                .help(L.t("Choose sites…"))
        } content: {
            if editing {
                Text(L.t("One address per line: a feed (RSS or Atom) or just the site; its feed is found for you. Empty: the suggestions."))
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                TextEditor(text: $text).font(.callout).frame(height: 90)
                    .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
                HStack {
                    Menu(L.t("Suggestions")) {
                        ForEach(FeedParser.suggestions(for: L.code), id: \.url) { s in
                            Button("\(s.name) · \(L.t(s.topic))") { text += (text.isEmpty || text.hasSuffix("\n") ? "" : "\n") + s.url }
                        }
                    }
                    .fixedSize()
                    Spacer()
                    Button(L.t("Save")) {
                        model.setSetting(item.id, "feeds", .string(text.trimmingCharacters(in: .whitespacesAndNewlines)))
                        editing = false
                    }
                    .keyboardShortcut(.defaultAction)
                }
            } else if items.isEmpty {
                PanelEmptyState(symbol: "newspaper", title: L.t("No news yet"), message: L.t("Add news sites in the widget settings."))
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(items.prefix(20), id: \.link) { entry in
                            Button {
                                if let url = URL(string: entry.link) { NSWorkspace.shared.open(url) }
                            } label: {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(entry.title).font(.callout.weight(.medium)).multilineTextAlignment(.leading)
                                    Text([entry.source, entry.published.map(ago)].compactMap { $0 }.joined(separator: " · "))
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                .frame(maxHeight: 340)
            }
            ForEach(failures, id: \.self) { Text(L.t("{0} couldn't be loaded", $0)).font(.caption).foregroundStyle(.red) }
            if suggested && !editing {
                Text(L.t("Showing suggested sites. Choose your own in the widget settings.")).font(.caption).foregroundStyle(.secondary)
            }
        }
    }

    private func ago(_ date: Date) -> String {
        let minutes = Int(Date().timeIntervalSince(date) / 60)
        if minutes < 1 { return L.t("just now") }
        if minutes < 60 { return L.t("{0} min ago", minutes) }
        if minutes < 24 * 60 { return L.t("{0} h ago", minutes / 60) }
        return DurationText.day(date)
    }
}

// MARK: - Hava kalitesi

/// Yer basina son dolu olcum (bu oturum); servis bos dondugunde soluk gosterilir.
@MainActor
enum AirMemory {
    static var last: [String: AirReading] = [:]
}

struct AirQualityWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var air = Poller<AirReading>()
    @State private var open = false

    private var place: GeoPlace? { PlaceResolver.resolve(item, items: model.items) }

    /// Servis olcum dondurmedi (her deger bos ya da sifir).
    private var noData: Bool { air.value?.isEmpty == true }

    /// Gosterilen: olcum, bossa bu oturumda bu yer icin son dolu olcum (soluk).
    private var shown: AirReading? { noData ? place.flatMap { AirMemory.last[$0.id] } : air.value }
    private var us: Bool { item.boolSetting("usScale", default: false) }

    private func band(_ value: Double) -> Int { us ? AirMath.usBand(value) : AirMath.europeanBand(value) }
    private func bandName(_ b: Int) -> String { L.t(us ? AirMath.usName(b) : AirMath.europeanName(b)) }
    private func bandColor(_ b: Int) -> Color { brushColor(AirMath.brush(forBand: b)) }

    var body: some View {
        tile
            .opacity(noData ? 0.5 : 1)
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start() }
            .onChange(of: place) { start() }
            .onChange(of: air.value?.fetchedAt) {
                if let r = air.value, !r.isEmpty, let place { AirMemory.last[place.id] = r }
            }
            .showcaseOpens($open).dockPopover(isPresented: $open) { panel }
    }

    private func start() {
        guard let place else { return }
        air.start(key: place.id, every: 1800) { try await AirQualityService.fetch(latitude: place.latitude, longitude: place.longitude) }
    }

    @ViewBuilder private var tile: some View {
        if noData, shown == nil {
            IconTile(symbol: "aqi.medium", color: .secondary, value: L.t("No data"), style: style)
                .help(L.t("The air quality service has no measurements for this place right now."))
        } else if let r = shown, let index = r.index(us: us) {
            let b = band(index)
            if item.effectiveVariant == "details" {
                HStack(spacing: 6) {
                    ProgressRing(value: min(index / (us ? 300 : 100), 1), color: bandColor(b)) {
                        Text("\(Int(index.rounded()))").font(.system(size: style.height * 0.15, weight: .semibold)).monospacedDigit()
                    }
                    .frame(width: style.itemHeight * 0.75, height: style.itemHeight * 0.75)
                    TileText(value: bandName(b), detail: r.pm25.map { "PM2.5 \(Int($0.rounded()))" }, style: style)
                }
            } else {
                ProgressRing(value: min(index / (us ? 300 : 100), 1), color: bandColor(b)) {
                    Text("\(Int(index.rounded()))").font(.system(size: style.height * 0.17, weight: .semibold)).monospacedDigit()
                }
                .frame(width: style.itemHeight * 0.8, height: style.itemHeight * 0.8)
                .help(L.t("Air quality") + ": " + bandName(b))
            }
        } else {
            IconTile(symbol: "aqi.medium", color: .secondary,
                     value: place == nil ? L.t("Choose a city") : air.failed ? L.t("Air quality") : L.t("Loading…"), style: style)
        }
    }

    private var panel: some View {
        WidgetPanel(title: L.t("Air quality"), symbol: "aqi.medium", width: .standard) {
            if noData, shown == nil {
                Text(L.t("The air quality service has no measurements for this place right now.")).font(.caption).foregroundStyle(.secondary)
            } else if let r = shown {
                if noData {
                    Text(L.t("No current measurements. Last measured at {0}.", DurationText.time(r.fetchedAt)))
                        .font(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                }
                if let index = r.index(us: us) {
                    HStack {
                        Text("\(Int(index.rounded()))").font(.system(size: 30, weight: .semibold)).monospacedDigit()
                        VStack(alignment: .leading) {
                            Text(bandName(band(index))).font(.headline).foregroundStyle(bandColor(band(index)))
                            Text(us ? L.t("US AQI") : L.t("European AQI")).font(.caption).foregroundStyle(.secondary)
                        }
                    }
                }
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 3) {
                    measure("PM2.5", r.pm25)
                    measure("PM10", r.pm10)
                    measure(L.t("Ozone"), r.ozone)
                    measure(L.t("Nitrogen dioxide"), r.nitrogenDioxide)
                }
                .font(.callout.monospacedDigit())
                let hours = r.hours.compactMap { $0.european }
                if hours.count > 1 {
                    Text(L.t("Next 24 hours (European AQI)")).font(.caption.weight(.semibold))
                    Sparkline(values: hours, color: bandColor(AirMath.europeanBand(hours.max() ?? 0))).frame(height: 28)
                }
                let pollen = r.pollen.filter { AirMath.pollenBand($0.grains) > 0 }
                Text(L.t("Pollen")).font(.caption.weight(.semibold))
                if pollen.isEmpty {
                    Text(L.t("None in the air now")).font(.caption).foregroundStyle(.secondary)
                } else {
                    ForEach(pollen, id: \.name) { p in
                        Text(L.t("{0} pollen: {1}", L.t(p.name), L.t(AirMath.pollenName(AirMath.pollenBand(p.grains))))).font(.caption)
                    }
                }
            } else if place == nil {
                Text(L.t("Choose a city below.")).font(.caption).foregroundStyle(.secondary)
            } else if air.failed {
                Text(L.t("Air quality couldn't be loaded.")).font(.caption).foregroundStyle(.red)
            } else {
                ProgressView().frame(maxWidth: .infinity)
            }
        } footer: {
            VStack(alignment: .leading, spacing: 8) {
                Divider()
                Toggle(L.t("US index"), isOn: Binding(get: { us }, set: { model.setSetting(item.id, "usScale", .bool($0)) }))
                    .help(L.t("The US EPA scale (0 to 500) instead of the European one (0 to 100)."))
                PlacePicker(item: item, model: model)
                Text(L.t("{0} · Open-Meteo, Copernicus CAMS. Pollen is forecast for Europe only.", place?.name ?? ""))
                    .font(.caption2).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func measure(_ label: String, _ value: Double?) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value.map { String(format: "%.0f µg/m³", $0) } ?? "-")
        }
    }
}

extension AirMath {
    static func brush(forBand band: Int) -> String {
        switch band {
        case 0: "AccentGreenBrush"
        case 1: "AccentCyanBrush"
        case 2: "AccentYellowBrush"
        case 3: "AccentOrangeBrush"
        default: "AccentRedBrush"
        }
    }
}

// MARK: - Ay ve gunes

/// Ayin evresi: aydinlik kisim, dolunaya gore buyuyup kuculur (guney yarim kurede ters).
struct MoonDisc: View {
    let age: Double
    var southern = false

    var body: some View {
        Canvas { context, size in
            let r = min(size.width, size.height) / 2
            let center = CGPoint(x: size.width / 2, y: size.height / 2)
            let disc = Path(ellipseIn: CGRect(x: center.x - r, y: center.y - r, width: 2 * r, height: 2 * r))
            let dark = GraphicsContext.Shading.color(Color(white: 0.32))
            let bright = GraphicsContext.Shading.color(Color(white: 0.95))
            context.fill(disc, with: dark)
            // Aydinlik yari ve uzerine sinir elipsi: hilalde koyu, siskinde acik.
            let phase = cos(age * 2 * .pi)          // 1 yeni ay, -1 dolunay
            let rightLit = (age < 0.5) != southern
            var layer = context
            layer.clip(to: disc)
            let half = rightLit ? CGRect(x: center.x, y: center.y - r, width: r, height: 2 * r)
                                : CGRect(x: center.x - r, y: center.y - r, width: r, height: 2 * r)
            layer.fill(Path(half), with: bright)
            let w = r * CGFloat(abs(phase))
            layer.fill(Path(ellipseIn: CGRect(x: center.x - w, y: center.y - r, width: 2 * w, height: 2 * r)), with: phase > 0 ? dark : bright)
            context.stroke(disc, with: .color(Color.primary.opacity(0.25)), lineWidth: 0.6)
        }
        .accessibilityHidden(true)
    }
}

struct SkyWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @State private var now = Date()
    @State private var open = false
    private let tick = Timer.publish(every: 300, on: .main, in: .common).autoconnect()

    private var place: GeoPlace? { PlaceResolver.resolve(item, items: model.items) }
    private var today: LocalDay { LocalDay(now) }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onReceive(tick) { now = $0 }
            .showcaseOpens($open).dockPopover(isPresented: $open) { SkyPanel(item: item, model: model, place: place, now: now) }
    }

    @ViewBuilder private var tile: some View {
        let moon = Astronomy.moon(now)
        let moonView = MoonDisc(age: moon.age, southern: (place?.latitude ?? 1) < 0)
            .frame(width: style.itemHeight * 0.62, height: style.itemHeight * 0.62)
        switch item.effectiveVariant {
        case "sun", "both":
            HStack(spacing: 5) {
                if item.effectiveVariant == "both" { moonView }
                if let place {
                    let day = Astronomy.sunDay(year: today.year, month: today.month, day: today.day, latitude: place.latitude, longitude: place.longitude)
                    let next = [day.sunrise, day.sunset].compactMap { $0 }.first { $0 > now }
                    IconTile(symbol: next == day.sunset ? "sunset.fill" : "sunrise.fill", color: .orange,
                             value: next.map(DurationText.time) ?? "-", detail: L.t("Day length") + " " + DurationText.long(day.dayLength), style: style)
                } else {
                    IconTile(symbol: "sun.max", color: .secondary, value: L.t("Choose a city"), style: style)
                }
            }
        default:
            HStack(spacing: 5) {
                moonView
                TileText(value: L.t("{0}% lit", Int((moon.illumination * 100).rounded())), detail: L.t(moonName(moon.name)), style: style)
            }
            .help(L.t(moonName(moon.name)))
        }
    }
}

func moonName(_ name: MoonPhaseName) -> String {
    switch name {
    case .new: "New moon"
    case .waxingCrescent: "Waxing crescent"
    case .firstQuarter: "First quarter"
    case .waxingGibbous: "Waxing gibbous"
    case .full: "Full moon"
    case .waningGibbous: "Waning gibbous"
    case .lastQuarter: "Last quarter"
    case .waningCrescent: "Waning crescent"
    }
}

private struct SkyPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    let place: GeoPlace?
    let now: Date

    var body: some View {
        let today = LocalDay(now)
        let moon = Astronomy.moon(now)
        WidgetPanel(title: L.t("Moon and sun"), symbol: "moon.stars", width: .standard) {
            HStack(spacing: 12) {
                MoonDisc(age: moon.age, southern: (place?.latitude ?? 1) < 0).frame(width: 54, height: 54)
                VStack(alignment: .leading, spacing: 2) {
                    Text(L.t(moonName(moon.name))).font(.headline)
                    Text(L.t("{0}% lit · day {1} of 29.5", Int((moon.illumination * 100).rounded()), Int((moon.age * Astronomy.synodicMonth).rounded())))
                        .font(.caption).foregroundStyle(.secondary)
                    Text(L.t("Next full moon") + ": " + DurationText.day(Astronomy.nextMoonPhase(from: now, elongation: 180))).font(.caption)
                    Text(L.t("Next new moon") + ": " + DurationText.day(Astronomy.nextMoonPhase(from: now, elongation: 0))).font(.caption)
                }
            }
            if let place {
                let day = Astronomy.sunDay(year: today.year, month: today.month, day: today.day, latitude: place.latitude, longitude: place.longitude)
                Divider()
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 3) {
                    row(L.t("Dawn"), day.dawn)
                    row(L.t("Sunrise"), day.sunrise)
                    row(L.t("Golden hour"), day.goldenEveningStart)
                    row(L.t("Sunset"), day.sunset)
                    row(L.t("Dusk"), day.dusk)
                    GridRow { Text(L.t("Day length")).foregroundStyle(.secondary); Text(DurationText.long(day.dayLength)) }
                }
                .font(.callout.monospacedDigit())
                if day.sunrise == nil {
                    Text(day.noonAltitude > 0 ? L.t("Up all day (midnight sun)") : L.t("Below the horizon all day (polar night)")).font(.caption)
                }
                let planets = Astronomy.visiblePlanets(year: today.year, month: today.month, day: today.day,
                                                       latitude: place.latitude, longitude: place.longitude)
                Text(L.t("Planets tonight")).font(.caption.weight(.semibold))
                if planets.isEmpty {
                    Text(L.t("No bright planet is up in the dark tonight.")).font(.caption).foregroundStyle(.secondary)
                }
                ForEach(planets, id: \.planet) { p in
                    Text(L.t(p.planet.englishName) + " · " + L.t("best {0}, {1}° up in the {2}", DurationText.time(p.best),
                                                                Int(p.position.altitude.rounded()), L.t(Astronomy.direction(p.position.azimuth))))
                        .font(.caption)
                }
            }
            Text(L.t("Coming up in the sky")).font(.caption.weight(.semibold))
            ForEach(Astronomy.upcomingEvents(year: today.year, month: today.month, day: today.day, count: 3), id: \.name) { e in
                let name = e.kind.hasPrefix("shower:") ? L.t("{0} meteor shower, up to {1} an hour", e.name, String(e.kind.dropFirst(7))) : L.t(e.name)
                Text(LocalDay(e.year, e.month, e.day).start().formatted(.dateTime.day().month(.abbreviated)) + " · " + name).font(.caption)
            }
        } footer: {
            VStack(alignment: .leading, spacing: 8) {
                Divider()
                PlacePicker(item: item, model: model)
                Text(L.t("Worked out on this Mac. Eclipses can't be seen from everywhere, and meteors are best after midnight away from city lights."))
                    .font(.caption2).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func row(_ label: String, _ date: Date?) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(date.map(DurationText.time) ?? "-")
        }
    }
}

// MARK: - Kripto

struct CryptoAlarm: Codable, Equatable, Sendable {
    var coin: String
    var price: Double
    var above: Bool
}

struct CryptoWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var quotes = Poller<[CoinQuote]>()
    @State private var open = false
    @State private var lastPrices: [String: Double] = [:]
    @Environment(\.dockEdge) private var edge

    private var coins: [String] {
        let list = CryptoService.symbols(item.stringSetting("coins", default: "BTC, ETH"))
        return list.isEmpty ? ["BTC"] : list
    }
    private var currency: String {
        let c = item.stringSetting("currency", default: "USD")
        return ["USD", "EUR", "TRY"].contains(c) ? c : "USD"
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start() }
            .onChange(of: coins) { start() }
            .onChange(of: currency) { start() }
            .onReceive(quotes.$value) { checkAlarms($0 ?? []) }
            .showcaseOpens($open).dockPopover(isPresented: $open) { panel }
    }

    private func start() {
        let list = coins, cur = currency
        quotes.start(key: list.joined(separator: ",") + cur, every: 300) { try await CryptoService.quotes(list, currency: cur) }
    }

    private func price(_ value: Double) -> String {
        let symbol = ["USD": "$", "EUR": "€", "TRY": "₺"][currency] ?? ""
        return symbol + NumberText.price(value)
    }

    @ViewBuilder private var tile: some View {
        let list = quotes.value ?? []
        if list.isEmpty {
            IconTile(symbol: "bitcoinsign.circle", color: .secondary, value: quotes.failed ? L.t("Crypto") : L.t("Loading…"), style: style)
        } else if edge.isVertical, let q = list.first {
            // Dikey dock: ilk coin, kisaltmasi ve degisimi; grafik yok.
            VStack(spacing: 1) {
                Text(q.symbol).font(.system(size: style.height * 0.17, weight: .semibold))
                ChangeText(percent: q.change24h, size: style.height * 0.13)
            }
            .help("\(q.symbol) \(price(q.price))")
        } else if item.effectiveVariant == "list" {
            HStack(spacing: 10) {
                ForEach(list.prefix(3)) { q in
                    VStack(alignment: .leading, spacing: 0) {
                        Text("\(q.symbol) \(price(q.price))").font(.system(size: style.height * 0.17, weight: .semibold)).monospacedDigit()
                        ChangeText(percent: q.change24h, size: style.height * 0.13)
                    }
                }
            }
        } else if let q = list.first {
            HStack(spacing: 5) {
                Image(systemName: "bitcoinsign.circle.fill").font(.system(size: style.iconSize * 0.48)).foregroundStyle(brushColor("AccentOrangeBrush"))
                VStack(alignment: .leading, spacing: 0) {
                    Text("\(q.symbol) \(price(q.price))").font(.system(size: style.height * 0.19, weight: .semibold)).monospacedDigit()
                    ChangeText(percent: q.change24h, size: style.height * 0.14)
                }
                Sparkline(values: q.week, color: (q.change24h ?? 0) >= 0 ? .green : .red)
                    .frame(width: style.itemHeight * 1.1, height: style.itemHeight * 0.45)
            }
        }
    }

    private var alarms: [CryptoAlarm] {
        guard case .array(let rows)? = item.setting("alarms") else { return [] }
        return rows.compactMap { row in
            guard let coin = row["coin"]?.stringValue, let price = row["price"]?.doubleValue else { return nil }
            return CryptoAlarm(coin: coin, price: price, above: row["above"]?.boolValue ?? true)
        }
    }

    private func saveAlarms(_ list: [CryptoAlarm]) {
        model.setSetting(item.id, "alarms", .array(list.map {
            .object(["coin": .string($0.coin), "price": .number($0.price), "above": .bool($0.above)])
        }))
    }

    /// Fiyat esigi asildiginda centikte bir kez haber verir (Windows: PriceAlarm.Crossed).
    private func checkAlarms(_ list: [CoinQuote]) {
        for q in list {
            for alarm in alarms where alarm.coin == q.symbol {
                if PriceAlarm.crossed(previous: lastPrices[q.symbol], current: q.price, threshold: alarm.price, above: alarm.above) {
                    let text = alarm.above ? L.t("{0} is above {1}", q.symbol, price(alarm.price)) : L.t("{0} is below {1}", q.symbol, price(alarm.price))
                    NotchCenter.shared.show(NotchAlert(symbol: "bitcoinsign.circle.fill", title: text, detail: L.t("Now {0}", price(q.price)),
                                                       tint: brushColor("AccentOrangeBrush")))
                }
            }
            lastPrices[q.symbol] = q.price
        }
    }

    private var panel: some View {
        CryptoPanel(item: item, model: model, quotes: quotes.value ?? [], failed: quotes.failed, currency: currency, alarms: alarms,
                    price: price, saveAlarms: saveAlarms)
    }
}

private struct CryptoPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    let quotes: [CoinQuote]
    let failed: Bool
    let currency: String
    let alarms: [CryptoAlarm]
    let price: (Double) -> String
    let saveAlarms: ([CryptoAlarm]) -> Void
    @State private var coinsText = ""
    @State private var alarmCoin = "BTC"
    @State private var alarmPrice = ""
    @State private var alarmAbove = true

    var body: some View {
        WidgetPanel(title: L.t("Crypto"), symbol: "bitcoinsign.circle", width: .standard) {
            if quotes.isEmpty {
                Text(failed ? L.t("Prices couldn't be loaded.") : L.t("Add coins in the widget settings (BTC, ETH, SOL…).")).font(.caption)
            }
            ForEach(quotes) { q in
                HStack {
                    VStack(alignment: .leading) {
                        Text(q.symbol).font(.callout.weight(.semibold))
                        Text(q.name).font(.caption).foregroundStyle(.secondary)
                    }
                    Sparkline(values: q.week, color: (q.change24h ?? 0) >= 0 ? .green : .red).frame(width: 70, height: 22)
                    Spacer()
                    VStack(alignment: .trailing) {
                        Text(price(q.price)).font(.callout.monospacedDigit())
                        ChangeText(percent: q.change24h)
                    }
                }
            }
            Divider()
            Text(L.t("Price alarms")).font(.caption.weight(.semibold))
            ForEach(Array(alarms.enumerated()), id: \.offset) { i, a in
                HStack {
                    Text("\(a.coin) \(a.above ? L.t("above") : L.t("below")) \(price(a.price))").font(.caption)
                    Spacer()
                    Button { var list = alarms; list.remove(at: i); saveAlarms(list) } label: { Image(systemName: "xmark.circle") }
                        .buttonStyle(.borderless).help(L.t("Remove"))
                }
            }
            HStack {
                Picker("", selection: $alarmCoin) { ForEach(quotes) { Text($0.symbol).tag($0.symbol) } }.labelsHidden().fixedSize()
                Picker("", selection: $alarmAbove) { Text(L.t("above")).tag(true); Text(L.t("below")).tag(false) }.labelsHidden().fixedSize()
                TextField("0", text: $alarmPrice).frame(width: 80)
                Button(L.t("Add")) {
                    guard let value = Double(alarmPrice.replacingOccurrences(of: ",", with: ".")), value > 0 else { return }
                    saveAlarms(alarms + [CryptoAlarm(coin: alarmCoin, price: value, above: alarmAbove)])
                    alarmPrice = ""
                }
            }
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    TextField(L.t("Coins"), text: $coinsText, prompt: Text(verbatim: "BTC, ETH, SOL")).onSubmit(saveCoins)
                    Picker("", selection: Binding(get: { currency }, set: { model.setSetting(item.id, "currency", .string($0)) })) {
                        Text(verbatim: "USD").tag("USD"); Text(verbatim: "EUR").tag("EUR"); Text(verbatim: "TRY").tag("TRY")
                    }
                    .labelsHidden().fixedSize()
                    Button(L.t("Save"), action: saveCoins)
                }
                Text(L.t("Prices from CoinGecko, every 5 minutes. The line shows the last seven days.")).font(.caption2).foregroundStyle(.secondary)
            }
        }
        .onAppear {
            coinsText = item.stringSetting("coins", default: "BTC, ETH")
            alarmCoin = quotes.first?.symbol ?? "BTC"
        }
    }

    private func saveCoins() {
        model.setSetting(item.id, "coins", .string(CryptoService.symbols(coinsText).joined(separator: ", ")))
    }
}

// MARK: - Tatiller

struct SpecialDay: Codable, Equatable, Sendable {
    var name: String
    var month: Int
    var day: Int
    var year: Int?
    var emoji: String = "🎂"
}

struct SpecialDayData: Codable, Equatable, Sendable {
    var days: [SpecialDay] = []
    var celebrated: String?
}

struct HolidaysWidget: View {
    let item: DockItem
    let style: DockStyle
    @ObservedObject var model: DockModel
    @StateObject private var holidays = Poller<[PublicHoliday]>()
    @StateObject private var file: ItemFile<SpecialDayData>
    @State private var open = false
    @State private var now = Date()
    private let tick = Timer.publish(every: 1800, on: .main, in: .common).autoconnect()

    init(item: DockItem, style: DockStyle, model: DockModel) {
        self.item = item
        self.style = style
        self.model = model
        _file = StateObject(wrappedValue: ItemFile(widget: "holidays", itemId: item.id, empty: SpecialDayData()))
    }

    private var country: String {
        let c = item.stringSetting("country", default: "")
        if !c.isEmpty { return c }
        let region = Locale.current.region?.identifier ?? "TR"
        return HolidayService.countries.contains(region) ? region : "TR"
    }

    struct Upcoming: Identifiable {
        var id: String { "\(day)-\(name)" }
        let day: LocalDay
        let name: String
        let emoji: String
        let special: Bool
    }

    private var upcoming: [Upcoming] {
        let today = LocalDay(now)
        var list = (holidays.value ?? []).map { Upcoming(day: $0.day, name: $0.name(country: country, uiLanguage: L.code), emoji: "🏖️", special: false) }
        for d in file.value.days {
            let next = DayMath.nextYearly(today, month: d.month, day: d.day)
            let name = DayMath.turns(d.year, next).map { L.t("{0} ({1})", d.name, $0) } ?? d.name
            list.append(Upcoming(day: next, name: name, emoji: d.emoji, special: true))
        }
        return list.filter { $0.day >= today }.sorted { $0.day < $1.day }
    }

    var body: some View {
        tile
            .contentShape(Rectangle())
            .onTapGesture { open = true }
            .onAppear { start(); celebrate() }
            .onChange(of: country) { start() }
            .onReceive(tick) { now = $0; celebrate() }
            .showcaseOpens($open).dockPopover(isPresented: $open) { panel }
    }

    private func start() {
        let c = country
        holidays.start(key: c, every: 6 * 3600) { try await HolidayService.upcoming(country: c, from: LocalDay(Date())) }
    }

    private func daysText(_ day: LocalDay) -> String {
        let n = DayMath.daysUntil(LocalDay(now), day)
        return n == 0 ? L.t("Today") : n == 1 ? L.t("Tomorrow") : L.t("in {0} days", n)
    }

    @ViewBuilder private var tile: some View {
        if let next = upcoming.first {
            let n = DayMath.daysUntil(LocalDay(now), next.day)
            if item.effectiveVariant == "compact" {
                HStack(spacing: 4) {
                    Text(next.emoji).font(.system(size: style.iconSize * 0.45))
                    TileText(value: n == 0 ? L.t("Today") : "\(n)", detail: n == 0 ? nil : (n == 1 ? L.t("day") : L.t("days")), style: style)
                }
                .help(next.name)
            } else {
                HStack(spacing: 5) {
                    Text(next.emoji).font(.system(size: style.iconSize * 0.45))
                    TileText(value: next.name, detail: daysText(next.day), style: style, width: style.itemHeight * 3)
                }
            }
        } else {
            IconTile(symbol: "calendar.badge.clock", color: .secondary, value: holidays.failed ? L.t("Holidays couldn't be loaded.") : L.t("Loading…"),
                     style: style, width: style.itemHeight * 3)
        }
    }

    /// Ozel gunun sabahi centikte konfeti, gunde bir kez.
    private func celebrate() {
        let today = LocalDay(now)
        guard file.value.celebrated != today.description,
              let day = upcoming.first(where: { $0.day == today && $0.special }) else { return }
        file.value.celebrated = today.description
        NotchCenter.shared.show(NotchAlert(symbol: "gift.fill", title: L.t("Today is the day!"), detail: "\(day.emoji) \(day.name)",
                                           tint: brushColor("AccentPinkBrush"), confetti: true))
    }

    private var panel: some View {
        HolidaysPanel(item: item, model: model, file: file, upcoming: upcoming, country: country, failed: holidays.failed,
                      daysText: daysText)
    }
}

private struct HolidaysPanel: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    @ObservedObject var file: ItemFile<SpecialDayData>
    let upcoming: [HolidaysWidget.Upcoming]
    let country: String
    let failed: Bool
    let daysText: (LocalDay) -> String
    @State private var name = ""
    @State private var date = Date()
    @State private var countYears = false

    var body: some View {
        WidgetPanel(title: L.t("Holidays and special days"), symbol: "calendar.badge.clock", width: .standard) {
            if failed { Text(L.t("Holidays couldn't be loaded.")).font(.caption).foregroundStyle(.red) }
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(upcoming.prefix(12)) { u in
                        HStack {
                            Text(u.emoji)
                            Text(u.name).lineLimit(1)
                            Spacer()
                            Text(daysText(u.day)).font(.caption).foregroundStyle(.secondary)
                            if u.special, let index = file.value.days.firstIndex(where: { u.name.hasPrefix($0.name) && $0.month == u.day.month && $0.day == u.day.day }) {
                                Button { file.value.days.remove(at: index) } label: { Image(systemName: "xmark.circle") }
                                    .buttonStyle(.borderless).help(L.t("Remove"))
                            }
                        }
                        .font(.callout)
                    }
                }
            }
            .frame(maxHeight: 260)
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Divider()
                Text(L.t("Add a special day")).font(.caption.weight(.semibold))
                HStack {
                    TextField(L.t("Name, e.g. Mom's birthday"), text: $name)
                    DatePicker("", selection: $date, displayedComponents: .date).labelsHidden()
                }
                HStack {
                    Toggle(L.t("Count the years"), isOn: $countYears)
                    Spacer()
                    Button(L.t("Add")) {
                        let day = LocalDay(date)
                        guard !name.trimmingCharacters(in: .whitespaces).isEmpty else { return }
                        file.value.days.append(SpecialDay(name: name.trimmingCharacters(in: .whitespaces), month: day.month, day: day.day,
                                                          year: countYears ? day.year : nil))
                        name = ""
                    }
                }
                Picker(L.t("Country"), selection: Binding(get: { country }, set: { model.setSetting(item.id, "country", .string($0)) })) {
                    ForEach(HolidayService.countries, id: \.self) { code in
                        Text(Locale.current.localizedString(forRegionCode: code) ?? code).tag(code)
                    }
                }
                Text(L.t("Public holidays from Nager.Date. Your special days are kept only on this Mac."))
                    .font(.caption2).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}
