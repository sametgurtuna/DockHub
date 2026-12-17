import AppKit
import SwiftUI
import Combine
import DockHubCore
import DockHubPlatform

// 1.5 widget'larinin ortak parcalari: renkler, halka, sureler, kalici veri, yer secimi.

/// Windows'taki firca adindan renk (AccentGreenBrush...).
func brushColor(_ key: String) -> Color { Color(nsColor: DockStyle.groupAccent(key)) }

/// Ortasi bos ilerleme halkasi; ortaya istenen gorunum konur.
struct ProgressRing<Center: View>: View {
    let value: Double
    var color: Color = .accentColor
    var lineWidth: CGFloat = 3
    @ViewBuilder var center: () -> Center

    var body: some View {
        ZStack {
            Circle().stroke(Color.primary.opacity(0.14), lineWidth: lineWidth)
            Circle().trim(from: 0, to: CGFloat(min(max(value, 0), 1)))
                .stroke(color, style: StrokeStyle(lineWidth: lineWidth, lineCap: .round))
                .rotationEffect(.degrees(-90))
            center()
        }
    }
}

extension ProgressRing where Center == EmptyView {
    init(value: Double, color: Color = .accentColor, lineWidth: CGFloat = 3) {
        self.init(value: value, color: color, lineWidth: lineWidth) { EmptyView() }
    }
}

/// Dock kutucugunun simge + iki satir duzeni.
struct IconTile: View {
    let symbol: String
    var color: Color = .accentColor
    let value: String
    var detail: String?
    let style: DockStyle
    var width: CGFloat?
    @Environment(\.dockEdge) private var edge

    var body: some View {
        if edge.isVertical {
            // Dikey dock: simge ustte, deger altta.
            VStack(spacing: 1) {
                Image(systemName: symbol)
                    .font(.system(size: style.iconSize * 0.4))
                    .foregroundStyle(color)
                TileText(value: value, detail: nil, style: style)
            }
        } else {
            HStack(spacing: 5) {
                Image(systemName: symbol)
                    .font(.system(size: style.iconSize * 0.48))
                    .foregroundStyle(color)
                TileText(value: value, detail: detail, style: style, width: width)
            }
        }
    }
}

public enum DurationText {
    /// "2 d 4 h", "3 h 12 min", "8 min" (Windows'la ayni anahtarlar).
    static func long(_ seconds: TimeInterval) -> String {
        let p = UptimeMath.parts(seconds)
        if p.days > 0 { return L.t("{0} d {1} h", p.days, p.hours) }
        if p.hours > 0 { return L.t("{0} h {1} min", p.hours, p.minutes) }
        return L.t("{0} min", p.minutes)
    }

    /// "3d", "5h", "12 min".
    static func short(_ seconds: TimeInterval) -> String {
        let p = UptimeMath.parts(seconds)
        if p.days > 0 { return L.t("{0}d", p.days) }
        if p.hours > 0 { return L.t("{0}h", p.hours) }
        return L.t("{0} min", p.minutes)
    }

    /// Ayarlardaki saat bicimi (AppDelegate kurar; Windows: TimeFormats.Apply).
    nonisolated(unsafe) public static var format: TimeFormat = .system

    static func time(_ date: Date) -> String {
        switch format {
        case .system: return date.formatted(date: .omitted, time: .shortened)
        case .twentyFourHour: return fixed("HH:mm", date)
        case .twelveHour: return fixed("h:mm a", date)
        }
    }

    /// Tarihli saat: "12.05 14:30" (tarih sistem bicimiyle, saat ayardaki gibi).
    static func dayAndTime(_ date: Date) -> String {
        date.formatted(date: .numeric, time: .omitted) + " " + time(date)
    }

    private static func fixed(_ pattern: String, _ date: Date) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = pattern
        return f.string(from: date)
    }
    static func day(_ date: Date) -> String { date.formatted(.dateTime.weekday(.abbreviated).day().month(.abbreviated)) }
}

/// Bir widget kopyasinin kalici verisi: data/<widget>-<oge>.json (Windows'la ayni yer ve bicim).
@MainActor
final class ItemFile<Value: Codable & Equatable>: ObservableObject {
    @Published var value: Value {
        didSet { if value != oldValue { save() } }
    }
    private let url: URL

    init(widget: String, itemId: String, empty: Value) {
        url = AppPaths.widgetData(widget, itemId)
        value = JSONStore.load(Value.self, from: url) ?? empty
    }

    private func save() {
        do { try JSONStore.save(value, to: url) } catch { Log.error("Widget verisi kaydedilemedi: \(url.lastPathComponent)", error) }
    }
}

extension JSONValue {
    subscript(key: String) -> JSONValue? {
        if case .object(let d) = self { return d[key] }
        return nil
    }
    var doubleValue: Double? { if case .number(let v) = self { v } else { nil } }
    var stringValue: String? { if case .string(let v) = self { v } else { nil } }
    var boolValue: Bool? { if case .bool(let v) = self { v } else { nil } }
}

// MARK: - Yer

/// Yer isteyen widget'lar (hava kalitesi, ay ve gunes): dock'taki Hava durumu widget'inin yeri, yoksa kendi sehri.
/// Windows karsiligi: Widgets/Info/WidgetPlace.cs (ayni anahtarlar: fromWeather, place{cityName, latitude, longitude}).
enum PlaceResolver {
    static func resolve(_ item: DockItem, items: [DockItem]) -> GeoPlace? {
        if item.boolSetting("fromWeather", default: true), let weather = items.first(where: { $0.widget == "weather" }),
           let place = fromWeather(weather) {
            return place
        }
        return own(item)
    }

    static func own(_ item: DockItem) -> GeoPlace? {
        guard let place = item.setting("place"), let lat = place["latitude"]?.doubleValue, let lon = place["longitude"]?.doubleValue,
              lat != 0 || lon != 0 else { return nil }
        return GeoPlace(name: place["cityName"]?.stringValue ?? "", latitude: lat, longitude: lon)
    }

    private static func fromWeather(_ weather: DockItem) -> GeoPlace? {
        guard let lat = weather.setting("latitude")?.doubleValue, let lon = weather.setting("longitude")?.doubleValue,
              lat != 0 || lon != 0 else { return nil }
        let name = weather.setting("place")?.stringValue ?? weather.setting("cityName")?.stringValue ?? ""
        return GeoPlace(name: name, latitude: lat, longitude: lon)
    }
}

/// Panelin altinda sehir secimi.
struct PlacePicker: View {
    let item: DockItem
    @ObservedObject var model: DockModel
    @State private var query = ""
    @State private var results: [GeoPlace] = []
    @State private var searching = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Toggle(L.t("Use the Weather widget's place"), isOn: Binding(
                get: { item.boolSetting("fromWeather", default: true) },
                set: { model.setSetting(item.id, "fromWeather", .bool($0)) }))
                .help(L.t("When a Weather widget is on the dock; otherwise the place below."))
            HStack {
                TextField(L.t("City"), text: $query, prompt: Text(PlaceResolver.own(item)?.name ?? L.t("City")))
                    .onSubmit(search)
                if searching { ProgressView().controlSize(.small) }
            }
            ForEach(results) { place in
                Button {
                    model.setSetting(item.id, "place", .object(["cityName": .string(place.name), "latitude": .number(place.latitude),
                                                               "longitude": .number(place.longitude)]))
                    results = []
                    query = ""
                } label: {
                    HStack {
                        Text(place.name)
                        Text(place.detail).foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .buttonStyle(.plain)
            }
        }
        .font(.callout)
    }

    private func search() {
        let text = query.trimmingCharacters(in: .whitespaces)
        guard text.count >= 2 else { return }
        searching = true
        Task { @MainActor in
            results = (try? await Geocoding.search(text, language: L.code)) ?? []
            searching = false
        }
    }
}

/// Bir widget kopyasinin periyodik yukleyicisi; kopya kalkinca zamanlayici kendini durdurur.
@MainActor
final class Poller<Value>: ObservableObject {
    @Published var value: Value?
    @Published var failed = false
    @Published var loading = false
    private var timer: Timer?
    private var key = ""
    private var fetch: (@MainActor () async throws -> Value)?

    func start(key: String, every interval: TimeInterval, _ fetch: @escaping @MainActor () async throws -> Value) {
        self.fetch = fetch
        if key != self.key {
            self.key = key
            value = nil
            refresh()
        }
        if timer == nil {
            timer = Timer.scheduledTimer(withTimeInterval: interval, repeats: true) { [weak self] t in
                guard let self else { t.invalidate(); return }
                MainActor.assumeIsolated { self.refresh() }
            }
        }
    }

    func refresh() {
        guard fetch != nil, !loading else { return }
        loading = true
        Task { @MainActor [weak self] in
            guard let self, let fetch = self.fetch else { return }
            do {
                self.value = try await fetch()
                self.failed = false
            } catch {
                self.failed = true
            }
            self.loading = false
        }
    }
}

// MARK: - Dock kenari

extension EnvironmentValues {
    /// Widget'in durdugu dock'un kenari: dikey dockta kutucuklar karelesir, paneller yandan acilir.
    @Entry var dockEdge: DockEdge = .bottom
}

extension DockEdge {
    /// Panelin oku: dock'tan ekranin icine dogru acilir.
    var popoverArrow: Edge {
        switch self {
        case .bottom: .top
        case .top: .bottom
        case .left: .trailing
        case .right: .leading
        }
    }
}

extension EnvironmentValues {
    /// Panel acilir pencere yerine yerinde gosterilsin: buyuk masaustu kartlari (1.7, Windows: HasLargeView).
    @Entry var inlinePanel: Bool = false
}

/// Dock kenarina gore acilan panel (Windows: dikey dockta acilir pencere dock'un yanindan cikar).
/// `inlinePanel` acikken panel kutucugun yerinde durur; kutucuk gorunmez ama verisini yuklemeye devam eder.
private struct DockPopover<Panel: View>: ViewModifier {
    @Environment(\.dockEdge) private var edge
    @Environment(\.inlinePanel) private var inline
    @Binding var isPresented: Bool
    let panel: () -> Panel

    @ViewBuilder func body(content: Content) -> some View {
        if inline {
            panel()
                .background(content.opacity(0).allowsHitTesting(false).frame(width: 1, height: 1).clipped())
        } else {
            content.popover(isPresented: $isPresented, arrowEdge: edge.popoverArrow) { panel() }
                .onChange(of: isPresented) { _, open in
                    if open, let config = DockSoundPlayer.config { DockSoundPlayer.play(.open, config: config) }
                }
        }
    }
}

extension View {
    func dockPopover<Panel: View>(isPresented: Binding<Bool>, @ViewBuilder content: @escaping () -> Panel) -> some View {
        modifier(DockPopover(isPresented: isPresented, panel: content))
    }
}

/// Dikey dockta widget'i kare kutucuga sigdirir: dogal boyutunda olculur, sigmazsa orantili kuculur.
struct SquareFit: ViewModifier {
    let side: CGFloat
    @State private var size: CGSize = .zero

    func body(content: Content) -> some View {
        let scale = size.width > 0 && size.height > 0 ? min(1, side / size.width, side / size.height) : 1
        content
            .fixedSize()
            .background(GeometryReader { g in
                Color.clear
                    .onAppear { size = g.size }
                    .onChange(of: g.size) { _, new in size = new }
            })
            .scaleEffect(scale)
            .frame(width: side, height: side)
    }
}
