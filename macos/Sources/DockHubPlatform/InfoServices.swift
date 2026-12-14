import Foundation
import Darwin
import CoreWLAN
import DockHubCore

// 1.5 widget'larinin veri kaynaklari. Windows'taki adreslerle ayni; anahtar gerekmez.

private func json(_ data: Data) -> [String: Any]? { try? JSONSerialization.jsonObject(with: data) as? [String: Any] }
private func number(_ any: Any?) -> Double? {
    switch any {
    case let d as Double: return d
    case let i as Int: return Double(i)
    case let s as String: return Double(s)
    default: return nil
    }
}

/// Onbellekli GET: ayni adres `maxAge` icinde tekrar istenmez; hata olursa son veri kullanilir.
func cachedGet(_ url: URL, maxAge: TimeInterval) async throws -> Data {
    let key = url.absoluteString
    if let data = await WidgetCache.shared.get(key, maxAge: maxAge) { return data }
    do {
        let data = try await WidgetHTTP.get(url)
        await WidgetCache.shared.set(key, data)
        return data
    } catch {
        if let stale = await WidgetCache.shared.stale(key) { return stale }
        throw error
    }
}

// MARK: - Yer

public struct GeoPlace: Sendable, Equatable, Identifiable {
    public var id: String { "\(latitude),\(longitude)" }
    public let name: String
    public let detail: String
    public let latitude: Double
    public let longitude: Double

    public init(name: String, detail: String = "", latitude: Double, longitude: Double) {
        self.name = name
        self.detail = detail
        self.latitude = latitude
        self.longitude = longitude
    }
}

public enum Geocoding {
    /// Open-Meteo'nun sehir aramasi (Windows'la ayni adres).
    public static func search(_ query: String, language: String) async throws -> [GeoPlace] {
        var c = URLComponents(string: "https://geocoding-api.open-meteo.com/v1/search")!
        c.queryItems = [URLQueryItem(name: "name", value: query.trimmingCharacters(in: .whitespaces)),
                        URLQueryItem(name: "count", value: "8"), URLQueryItem(name: "language", value: language),
                        URLQueryItem(name: "format", value: "json")]
        let data = try await WidgetHTTP.get(c.url!)
        let results = json(data)?["results"] as? [[String: Any]] ?? []
        return results.compactMap { r in
            guard let name = r["name"] as? String, let lat = number(r["latitude"]), let lon = number(r["longitude"]) else { return nil }
            let detail = [r["admin1"] as? String, r["country"] as? String].compactMap { $0 }.joined(separator: ", ")
            return GeoPlace(name: name, detail: detail, latitude: lat, longitude: lon)
        }
    }
}

// MARK: - Hava kalitesi

public struct PollenCount: Sendable {
    /// Ingilizce ad ("Birch"); ceviri anahtari.
    public let name: String
    public let grains: Double
}

public struct AirHour: Sendable {
    public let time: Date
    public let european: Double?
    public let us: Double?
}

public struct AirReading: Sendable {
    public let european: Double?
    public let us: Double?
    public let pm25: Double?
    public let pm10: Double?
    public let ozone: Double?
    public let nitrogenDioxide: Double?
    /// Polen turu (Ingilizce ad) ve metrekupte tane.
    public let pollen: [PollenCount]
    /// Onumuzdeki saatler.
    public let hours: [AirHour]
    public let fetchedAt: Date

    public func index(us useUs: Bool) -> Double? { useUs ? us : european }

    /// Hicbir sey olculmemis: servis bazen her degeri bos ya da sifir dondurur; bu temiz hava degil, olcum yok
    /// (Windows: AirData.IsEmpty).
    public var isEmpty: Bool { [european, us, pm25, pm10, ozone, nitrogenDioxide].allSatisfy { $0 == nil || $0 == 0 } }
}

public enum AirQualityService {
    private static let pollenKinds = [("alder_pollen", "Alder"), ("birch_pollen", "Birch"), ("grass_pollen", "Grass"),
                                      ("mugwort_pollen", "Mugwort"), ("olive_pollen", "Olive"), ("ragweed_pollen", "Ragweed")]

    public static func fetch(latitude: Double, longitude: Double) async throws -> AirReading {
        let pollen = pollenKinds.map(\.0).joined(separator: ",")
        let url = URL(string: String(format: "https://air-quality-api.open-meteo.com/v1/air-quality?latitude=%.4f&longitude=%.4f", latitude, longitude)
            + "&current=european_aqi,us_aqi,pm2_5,pm10,ozone,nitrogen_dioxide,\(pollen)&hourly=european_aqi,us_aqi&forecast_days=2&timezone=GMT")!
        return try parse(try await cachedGet(url, maxAge: 1800), now: Date())
    }

    /// Open-Meteo yaniti; `time` alanlari GMT. Windows: AirQualityService.Parse.
    public static func parse(_ data: Data, now: Date) throws -> AirReading {
        guard let root = json(data), let current = root["current"] as? [String: Any] else { throw WidgetHTTP.StatusError(status: 0) }
        var hours: [AirHour] = []
        if let hourly = root["hourly"] as? [String: Any], let times = hourly["time"] as? [String] {
            let eu = hourly["european_aqi"] as? [Any] ?? [], us = hourly["us_aqi"] as? [Any] ?? []
            for (i, t) in times.enumerated() {
                guard let date = DateText.iso(t + "Z") ?? DateText.iso(t), date > now.addingTimeInterval(-3600) else { continue }
                hours.append(AirHour(time: date, european: i < eu.count ? number(eu[i]) : nil, us: i < us.count ? number(us[i]) : nil))
                if hours.count >= 24 { break }
            }
        }
        let pollenNow = pollenKinds.compactMap { key, name in number(current[key]).map { PollenCount(name: name, grains: $0) } }
        return AirReading(european: number(current["european_aqi"]), us: number(current["us_aqi"]), pm25: number(current["pm2_5"]),
                          pm10: number(current["pm10"]), ozone: number(current["ozone"]), nitrogenDioxide: number(current["nitrogen_dioxide"]),
                          pollen: pollenNow, hours: hours, fetchedAt: now)
    }
}

// MARK: - Kripto

public struct CoinQuote: Sendable, Identifiable {
    public var id: String { symbol }
    public let symbol: String
    public let name: String
    public let price: Double
    public let change24h: Double?
    public let week: [Double]
}

public enum CryptoService {
    /// Kisaltma -> CoinGecko kimligi (Windows'taki listeyle ayni).
    public static let ids: [String: String] = [
        "BTC": "bitcoin", "ETH": "ethereum", "SOL": "solana", "BNB": "binancecoin", "XRP": "ripple",
        "ADA": "cardano", "DOGE": "dogecoin", "TRX": "tron", "TON": "the-open-network", "DOT": "polkadot",
        "AVAX": "avalanche-2", "LTC": "litecoin", "LINK": "chainlink", "BCH": "bitcoin-cash", "XLM": "stellar",
        "ATOM": "cosmos", "SHIB": "shiba-inu", "USDT": "tether", "USDC": "usd-coin",
    ]

    public static func symbols(_ text: String) -> [String] {
        var seen = Set<String>()
        return text.uppercased().split(whereSeparator: { $0 == "," || $0 == " " || $0.isNewline })
            .map(String.init).filter { ids[$0] != nil && seen.insert($0).inserted }.prefix(8).map { $0 }
    }

    public static func quotes(_ symbols: [String], currency: String) async throws -> [CoinQuote] {
        let wanted = symbols.compactMap { s in ids[s].map { (s, $0) } }
        guard !wanted.isEmpty else { return [] }
        let url = URL(string: "https://api.coingecko.com/api/v3/coins/markets?vs_currency=\(currency.lowercased())&ids="
                      + wanted.map(\.1).joined(separator: ",") + "&sparkline=true&price_change_percentage=24h")!
        let data = try await cachedGet(url, maxAge: 300)
        let rows = (try? JSONSerialization.jsonObject(with: data) as? [[String: Any]]) ?? []
        return wanted.compactMap { symbol, id in
            guard let row = rows.first(where: { $0["id"] as? String == id }), let price = number(row["current_price"]) else { return nil }
            let week = ((row["sparkline_in_7d"] as? [String: Any])?["price"] as? [Any] ?? []).compactMap(number)
            return CoinQuote(symbol: symbol, name: row["name"] as? String ?? symbol, price: price,
                             change24h: number(row["price_change_percentage_24h"]), week: week)
        }
    }
}

// MARK: - Resmi tatiller

public struct PublicHoliday: Sendable, Equatable {
    public let day: LocalDay
    public let name: String
    public let localName: String

    public init(day: LocalDay, name: String, localName: String) {
        self.day = day; self.name = name; self.localName = localName
    }

    /// Arayuz ulkenin dilindeyse ulkenin kendi adi, degilse Ingilizce ad (Windows: Holiday.NameFor).
    public func name(country: String, uiLanguage: String) -> String {
        HolidayService.languages(of: country).contains(uiLanguage.lowercased()) || name.trimmingCharacters(in: .whitespaces).isEmpty ? localName : name
    }
}

public enum HolidayService {
    public static let countries = ["TR", "US", "GB", "DE", "FR", "ES", "IT", "NL", "BE", "AT", "CH", "PL", "PT", "SE", "NO", "DK", "FI",
                                   "IE", "CZ", "GR", "RO", "HU", "BG", "UA", "CA", "MX", "BR", "AR", "AU", "NZ", "JP", "KR", "ZA"]

    /// Ulkenin kendi tatil adlarinin dili (TR -> tr); DockHub'da o dil yoksa bos.
    public static func languages(of country: String) -> [String] {
        switch country.uppercased() {
        case "TR": ["tr"]
        case "DE", "AT", "CH": ["de"]
        case "ES", "MX", "AR": ["es"]
        case "US", "GB", "IE", "CA", "AU", "NZ", "ZA": ["en"]
        default: []
        }
    }

    public static func holidays(year: Int, country: String) async throws -> [PublicHoliday] {
        let url = URL(string: "https://date.nager.at/api/v3/PublicHolidays/\(year)/\(country)")!
        let data = try await cachedGet(url, maxAge: 12 * 3600)
        let rows = (try? JSONSerialization.jsonObject(with: data) as? [[String: Any]]) ?? []
        return rows.compactMap { row in
            guard let date = row["date"] as? String, let parts = Optional(date.split(separator: "-").compactMap { Int($0) }), parts.count == 3 else { return nil }
            return PublicHoliday(day: LocalDay(parts[0], parts[1], parts[2]), name: row["name"] as? String ?? "",
                                 localName: row["localName"] as? String ?? row["name"] as? String ?? "")
        }
    }

    /// Bu yilin ve gelecek yilin tatilleri, bugunden itibaren.
    public static func upcoming(country: String, from today: LocalDay) async throws -> [PublicHoliday] {
        var all = try await holidays(year: today.year, country: country)
        if let next = try? await holidays(year: today.year + 1, country: country) { all += next }
        return all.filter { $0.day >= today }.sorted { $0.day < $1.day }
    }
}

// MARK: - Haberler

public enum NewsService {
    /// Her akistan ogeler; sayfa adresi verilmisse akisi bulunur. Hatali kaynaklar `failures`ta.
    public static func load(_ addresses: [String]) async -> (items: [FeedItem], failures: [String]) {
        var feeds: [[FeedItem]] = []
        var failures: [String] = []
        for address in addresses {
            var text = address.trimmingCharacters(in: .whitespaces)
            if !text.contains("://") { text = "https://" + text }
            guard let url = URL(string: text), url.host != nil else { failures.append(address); continue }
            do {
                feeds.append(try await feed(url))
            } catch {
                failures.append(url.host ?? address)
            }
        }
        return (FeedParser.merge(feeds, count: 40), failures)
    }

    private static func feed(_ url: URL) async throws -> [FeedItem] {
        let text = try await download(url)
        if let parsed = FeedParser.parse(text, fallbackTitle: url.host) { return parsed.items }
        // Bir web sayfasi: duyurdugu akisi dene.
        for link in FeedParser.discover(text, page: url).prefix(2) {
            if let feedURL = URL(string: link), let parsed = FeedParser.parse(try await download(feedURL), fallbackTitle: url.host) {
                return parsed.items
            }
        }
        throw WidgetHTTP.StatusError(status: 0)
    }

    private static func download(_ url: URL) async throws -> String {
        let key = "news:" + url.absoluteString
        if let cached = await WidgetCache.shared.get(key, maxAge: 900) { return String(decoding: cached, as: UTF8.self) }
        let (data, response) = try await WidgetHTTP.session.data(from: url)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw WidgetHTTP.StatusError(status: status) }
        let text = FeedParser.decode(data, headerCharset: response.textEncodingName, host: url.host)
        await WidgetCache.shared.set(key, Data(text.utf8))
        return text
    }
}

// MARK: - Spor

public enum SportsService {
    /// Lig kimligi -> ad (Windows'takiyle ayni kimlikler).
    public static let leagues: [(id: String, name: String)] = [
        ("soccer/tur.1", "Süper Lig"), ("soccer/eng.1", "Premier League"), ("soccer/esp.1", "LaLiga"), ("soccer/ger.1", "Bundesliga"),
        ("soccer/ita.1", "Serie A"), ("soccer/fra.1", "Ligue 1"), ("soccer/uefa.champions", "UEFA Champions League"),
        ("soccer/uefa.europa", "UEFA Europa League"), ("basketball/nba", "NBA"), ("f1", "Formula 1"),
    ]

    /// Dunden bes gun sonrasina kadar mac gunleri, gun gun (ESPN tek gun verir).
    public static func week(league: String, today: LocalDay, timeZone: TimeZone = .current) async throws -> [MatchInfo] {
        var matches: [MatchInfo] = []
        var firstError: Error?
        for offset in -1...5 {
            let day = today.adding(days: offset)
            let stamp = String(format: "%04d%02d%02d", day.year, day.month, day.day)
            let url = URL(string: "https://site.api.espn.com/apis/site/v2/sports/\(league)/scoreboard?dates=\(stamp)")!
            let keep = SportsParser.dayKeep(day: day, today: today, matches: matches.filter { LocalDay($0.start, timeZone: timeZone) == day },
                                            now: Date(), keep: 60)
            do {
                matches += SportsParser.scoreboard(try await cachedGet(url, maxAge: keep), league: league)
            } catch {
                firstError = firstError ?? error
            }
        }
        if matches.isEmpty, let firstError { throw firstError }
        var seen = Set<String>()
        return matches.filter { seen.insert($0.id).inserted }.sorted { $0.start < $1.start }
    }

    public static func formulaOne() async throws -> (races: [RaceInfo], last: RaceResult?, standings: [DriverStanding]) {
        let schedule = SportsParser.schedule(try await cachedGet(URL(string: "https://api.jolpi.ca/ergast/f1/current.json")!, maxAge: 6 * 3600))
        let last = (try? await cachedGet(URL(string: "https://api.jolpi.ca/ergast/f1/current/last/results.json")!, maxAge: 3600))
            .flatMap { SportsParser.lastResult($0) }
        let standings = (try? await cachedGet(URL(string: "https://api.jolpi.ca/ergast/f1/current/driverStandings.json")!, maxAge: 3600))
            .map { SportsParser.standings($0) } ?? []
        return (schedule, last, standings)
    }
}

// MARK: - Internet hizi

public struct SpeedResult: Codable, Sendable, Equatable {
    public var date: Date
    public var download: Double
    public var upload: Double
    public var ping: Double
    public var jitter: Double
}

public enum SpeedTest {
    public enum Phase: Sendable { case ping, download, upload }

    /// speed.cloudflare.com ile ping, indirme ve yukleme (Windows'la ayni yontem; ~15 sn, en fazla ~100 MB).
    public static func run(progress: @escaping @Sendable (Phase) async -> Void) async throws -> SpeedResult {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 15
        config.urlCache = nil
        let session = URLSession(configuration: config)
        defer { session.finishTasksAndInvalidate() }

        await progress(.ping)
        var pings: [Double] = []
        for _ in 0..<8 {
            try Task.checkCancellation()
            let start = Date()
            _ = try await session.data(from: URL(string: "https://speed.cloudflare.com/__down?bytes=0")!)
            pings.append(Date().timeIntervalSince(start) * 1000)
        }

        await progress(.download)
        var downs: [(bytes: Int64, seconds: Double)] = []
        var size: Int64 = 100_000
        let deadline = Date().addingTimeInterval(7)
        while Date() < deadline {
            try Task.checkCancellation()
            let start = Date()
            let (data, _) = try await session.data(from: URL(string: "https://speed.cloudflare.com/__down?bytes=\(size)")!)
            let seconds = Date().timeIntervalSince(start)
            downs.append((Int64(data.count), seconds))
            size = SpeedTestMath.nextSize(last: size, seconds: seconds, max: 50_000_000)
        }

        await progress(.upload)
        var ups: [(bytes: Int64, seconds: Double)] = []
        size = 100_000
        let upDeadline = Date().addingTimeInterval(6)
        while Date() < upDeadline {
            try Task.checkCancellation()
            var request = URLRequest(url: URL(string: "https://speed.cloudflare.com/__up")!)
            request.httpMethod = "POST"
            let body = Data(count: Int(size))
            let start = Date()
            _ = try await session.upload(for: request, from: body)
            let seconds = Date().timeIntervalSince(start)
            ups.append((size, seconds))
            size = SpeedTestMath.nextSize(last: size, seconds: seconds, max: 25_000_000)
        }
        return SpeedResult(date: Date(), download: SpeedTestMath.speed(downs), upload: SpeedTestMath.speed(ups),
                           ping: SpeedTestMath.median(pings), jitter: SpeedTestMath.jitter(pings))
    }

    public static func history() -> [SpeedResult] {
        JSONStore.load([SpeedResult].self, from: AppPaths.dataDir.appendingPathComponent("speed-test-mac.json")) ?? []
    }

    public static func save(_ results: [SpeedResult]) {
        try? JSONStore.save(Array(results.suffix(10)), to: AppPaths.dataDir.appendingPathComponent("speed-test-mac.json"))
    }
}

// MARK: - Sistem bilgisi

public struct VolumeUsage: Sendable, Identifiable {
    public var id: String { path }
    public let name: String
    public let path: String
    public let total: Int64
    public let free: Int64
    public let removable: Bool
    public var usedPercent: Double { DiskMath.usedPercent(total: total, free: free) }
}

public enum Volumes {
    /// Bagli birimler (sistem birimleri haric).
    public static func all() -> [VolumeUsage] {
        let keys: [URLResourceKey] = [.volumeNameKey, .volumeTotalCapacityKey, .volumeAvailableCapacityForImportantUsageKey,
                                      .volumeAvailableCapacityKey, .volumeIsRemovableKey, .volumeIsEjectableKey, .volumeIsBrowsableKey]
        let urls = FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys: keys, options: [.skipHiddenVolumes]) ?? []
        return urls.compactMap { url in
            guard let v = try? url.resourceValues(forKeys: Set(keys)), v.volumeIsBrowsable != false,
                  let total = v.volumeTotalCapacity, total > 0 else { return nil }
            let free = v.volumeAvailableCapacityForImportantUsage ?? Int64(v.volumeAvailableCapacity ?? 0)
            return VolumeUsage(name: v.volumeName ?? url.lastPathComponent, path: url.path, total: Int64(total), free: free,
                               removable: v.volumeIsRemovable == true || v.volumeIsEjectable == true)
        }
    }
}

public enum Uptime {
    /// Acilis ani (sysctl kern.boottime).
    public static var bootTime: Date? {
        var tv = timeval()
        var size = MemoryLayout<timeval>.stride
        var mib: [Int32] = [CTL_KERN, KERN_BOOTTIME]
        guard sysctl(&mib, 2, &tv, &size, nil, 0) == 0, tv.tv_sec > 0 else { return nil }
        return Date(timeIntervalSince1970: TimeInterval(tv.tv_sec) + TimeInterval(tv.tv_usec) / 1_000_000)
    }
}

public struct NetworkDetails: Sendable {
    public var ssid: String?
    /// 0-100, RSSI'den.
    public var signal: Int?
    public var interface: String?
    public var localAddress: String?
    public var gateway: String?
    public var dns: [String] = []
    public var vpn: String?
    public var connected: Bool { localAddress != nil }

    public init() {}
}

public enum NetworkInfoReader {
    public static func read() -> NetworkDetails {
        var details = NetworkDetails()
        var addresses: [(name: String, address: String)] = []
        var list: UnsafeMutablePointer<ifaddrs>?
        if getifaddrs(&list) == 0, let first = list {
            var cursor: UnsafeMutablePointer<ifaddrs>? = first
            while let p = cursor {
                let entry = p.pointee
                if let addr = entry.ifa_addr, addr.pointee.sa_family == UInt8(AF_INET), (entry.ifa_flags & UInt32(IFF_UP)) != 0 {
                    var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                    if getnameinfo(addr, socklen_t(addr.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 {
                        let name = String(cString: entry.ifa_name)
                        let address = String(decoding: host.prefix { $0 != 0 }.map { UInt8(bitPattern: $0) }, as: UTF8.self)
                        if name != "lo0" { addresses.append((name, address)) }
                    }
                }
                cursor = entry.ifa_next
            }
            freeifaddrs(list)
        }
        let wifi = CWWiFiClient.shared().interface()
        let wifiName = wifi?.interfaceName
        let primary = addresses.first { $0.name == wifiName } ?? addresses.first { $0.name.hasPrefix("en") }
        details.interface = primary?.name
        details.localAddress = primary?.address
        details.vpn = addresses.first { $0.name.hasPrefix("utun") || $0.name.hasPrefix("ipsec") || $0.name.hasPrefix("ppp") }?.name
        if let wifi, wifi.powerOn(), primary?.name == wifiName {
            details.ssid = wifi.ssid()
            let rssi = wifi.rssiValue()
            if rssi < 0 { details.signal = min(max(2 * (rssi + 100), 0), 100) }
        }
        if let resolv = try? String(contentsOfFile: "/etc/resolv.conf", encoding: .utf8) {
            details.dns = resolv.split(separator: "\n").compactMap { line in
                let parts = line.split(separator: " ")
                return parts.count >= 2 && parts[0] == "nameserver" ? String(parts[1]) : nil
            }
        }
        return details
    }

    /// Varsayilan ag gecidi (`route -n get default`).
    public static func gateway() async -> String? {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .utility).async {
                let process = Process()
                process.executableURL = URL(fileURLWithPath: "/sbin/route")
                process.arguments = ["-n", "get", "default"]
                let pipe = Pipe()
                process.standardOutput = pipe
                process.standardError = FileHandle.nullDevice
                do {
                    try process.run()
                    process.waitUntilExit()
                    let text = String(decoding: pipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                    let line = text.split(separator: "\n").first { $0.contains("gateway:") }
                    continuation.resume(returning: line.map { $0.replacingOccurrences(of: "gateway:", with: "").trimmingCharacters(in: .whitespaces) })
                } catch {
                    continuation.resume(returning: nil)
                }
            }
        }
    }

    /// Disaridan gorunen adres (yalniz panel acilinca, api.ipify.org).
    public static func publicAddress() async -> String? {
        guard let data = try? await WidgetHTTP.get(URL(string: "https://api.ipify.org")!) else { return nil }
        let text = String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty || text.count > 45 ? nil : text
    }
}
