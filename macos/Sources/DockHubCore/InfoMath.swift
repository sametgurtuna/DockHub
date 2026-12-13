import Foundation

// Bilgi widget'larinin hesaplari. Windows karsiligi: src/CustomDock/Core/InfoMath.cs.

/// Hava kalitesi endeksi ve polen bantlari.
public enum AirMath {
    /// 0 iyi ... 5 cok kotu, Avrupa olcegi (Copernicus CAMS).
    public static func europeanBand(_ aqi: Double) -> Int {
        switch aqi { case ..<20: 0; case ..<40: 1; case ..<60: 2; case ..<80: 3; case ..<100: 4; default: 5 }
    }

    /// 0 iyi ... 5 tehlikeli, ABD EPA olcegi.
    public static func usBand(_ aqi: Double) -> Int {
        switch aqi { case ...50: 0; case ...100: 1; case ...150: 2; case ...200: 3; case ...300: 4; default: 5 }
    }

    public static func europeanName(_ band: Int) -> String {
        ["Good", "Fair", "Moderate", "Poor", "Very poor", "Extremely poor"][min(max(band, 0), 5)]
    }

    public static func usName(_ band: Int) -> String {
        ["Good", "Moderate", "Unhealthy for sensitive groups", "Unhealthy", "Very unhealthy", "Hazardous"][min(max(band, 0), 5)]
    }

    /// 0 yok, 1 dusuk, 2 orta, 3 yuksek; metrekupte tane.
    public static func pollenBand(_ grains: Double) -> Int {
        switch grains { case ..<1: 0; case ..<20: 1; case ..<100: 2; default: 3 }
    }

    public static func pollenName(_ band: Int) -> String { ["None", "Low", "Moderate", "High"][min(max(band, 0), 3)] }
}

/// Fiyat alarmi ne zaman calar.
public enum PriceAlarm {
    /// Fiyat iki okuma arasinda esigin bir yanindan obur yanina gecti mi: "ustunde" alarmi icin yukari, "altinda" icin
    /// asagi. Ilk okuma (onceki yok) hic calmaz.
    public static func crossed(previous: Double?, current: Double, threshold: Double, above: Bool) -> Bool {
        guard let before = previous else { return false }
        return above ? before < threshold && current >= threshold : before > threshold && current <= threshold
    }
}

/// Bir olaya kalan gun ve yillik bir gunun bir sonraki tarihi.
public enum DayMath {
    public static func daysUntil(_ today: LocalDay, _ day: LocalDay) -> Int { day.dayNumber - today.dayNumber }

    /// Yillik bir gunun bir sonraki gelisi, bugun dahil; 29 Subat diger yillarda 28'ine duser.
    public static func nextYearly(_ today: LocalDay, month: Int, day: Int) -> LocalDay {
        func inYear(_ year: Int) -> LocalDay { LocalDay(year, month, min(day, LocalDay.daysInMonth(year, month))) }
        let thisYear = inYear(today.year)
        return thisYear >= today ? thisYear : inYear(today.year + 1)
    }

    /// Dogum gununun yasi (ya da yildonumunun sayisi), ilk yil biliniyorsa.
    public static func turns(_ firstYear: Int?, _ next: LocalDay) -> Int? {
        guard let year = firstYear, year < next.year else { return nil }
        return next.year - year
    }
}

/// Zar, yazi tura ve karar carki.
public enum Chance {
    public static func dice<R: RandomNumberGenerator>(_ count: Int, sides: Int = 6, using random: inout R) -> [Int] {
        (0..<min(max(count, 1), 6)).map { _ in Int.random(in: 1...max(2, sides), using: &random) }
    }

    /// Carkin secenekleri: her satira ya da virgulle bir tane, boslar atilir, en fazla 12.
    public static func options(_ text: String) -> [String] {
        Array(text.split(whereSeparator: { $0 == "\n" || $0 == "\r" || $0 == "," || $0 == "\r\n" })
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
            .prefix(12))
    }

    /// Secilen dilim icin carkin duracagi aci: tam turlar arti `index` diliminin ortasini tepedeki okun altina getiren aci
    /// (dilimler tepeden saat yonunde).
    public static func wheelAngle(index: Int, count: Int, turns: Int, jitter: Double = 0) -> Double {
        let slice = 360.0 / Double(count)
        let middle = Double(index) * slice + slice / 2 + min(max(jitter, -0.4), 0.4) * slice
        return Double(turns) * 360 + (360 - middle)
    }

    /// `angle` acisinda okun altindaki dilim.
    public static func sliceAt(angle: Double, count: Int) -> Int {
        let slice = 360.0 / Double(count)
        let under = ((360 - angle.truncatingRemainder(dividingBy: 360)).truncatingRemainder(dividingBy: 360) + 360)
            .truncatingRemainder(dividingBy: 360)
        return Int(under / slice) % count
    }
}

// MARK: - Spor

public enum MatchState: String, Sendable { case scheduled, live, finished }

public struct MatchInfo: Sendable, Equatable {
    public var id: String
    public var league: String
    public var start: Date
    public var state: MatchState
    public var detail: String
    public var home: String
    public var away: String
    public var homeScore: Int?
    public var awayScore: Int?
    /// Takimin kisaltmasi ("FEN").
    public var homeShort: String?
    public var awayShort: String?
    /// Takimin kisa adi ("Man City", "Istanbul BB").
    public var homeNick: String?
    public var awayNick: String?

    public init(id: String, league: String, start: Date, state: MatchState, detail: String, home: String, away: String,
                homeScore: Int?, awayScore: Int?, homeShort: String?, awayShort: String?, homeNick: String? = nil, awayNick: String? = nil) {
        self.id = id
        self.league = league
        self.start = start
        self.state = state
        self.detail = detail
        self.home = home
        self.away = away
        self.homeScore = homeScore
        self.awayScore = awayScore
        self.homeShort = homeShort
        self.awayShort = awayShort
        self.homeNick = homeNick
        self.awayNick = awayNick
    }

    public func involves(_ teams: [String]) -> Bool {
        teams.contains { Self.matches($0, home, homeShort, homeNick) || Self.matches($0, away, awayShort, awayNick) }
    }

    private static func matches(_ wanted: String, _ name: String, _ abbreviation: String?, _ nick: String?) -> Bool {
        SportsParser.same(wanted, name)
            || abbreviation.map { SportsParser.same(wanted, $0) } == true
            || nick.map { SportsParser.same(wanted, $0) } == true
    }
}

public struct RaceInfo: Sendable, Equatable {
    public let name: String
    public let circuit: String
    public let country: String
    public let start: Date
    public let round: Int
}

public struct RaceResult: Sendable, Equatable {
    public let name: String
    public let podium: [String]
}

public struct DriverStanding: Sendable, Equatable {
    public let position: Int
    public let driver: String
    public let team: String
    public let points: Double
}

/// ESPN'in herkese acik skor tablolari (futbol, basketbol) ve Jolpica'nin Formula 1 verisi (Ergast bicimi).
public enum SportsParser {
    /// Insanlarin yazdigi takma adlar ve ESPN'in kullandigi ad (ikisi de sadelestirilmis). ESPN Turk adlarini harfsiz
    /// ("Fenerbahce", "Besiktas"), Alman adlarini Ingilizce ("Bayern Munich", "FC Cologne") yazar.
    private static let nicknames: [String: String] = [
        "gs": "galatasaray", "cimbom": "galatasaray", "fb": "fenerbahce", "bjk": "besiktas", "ts": "trabzonspor",
        "basaksehir": "istanbul basaksehir", "man united": "manchester united", "man utd": "manchester united",
        "man u": "manchester united", "man city": "manchester city", "spurs": "tottenham hotspur",
        "wolves": "wolverhampton wanderers", "barca": "barcelona", "atleti": "atletico madrid",
        "bayern munchen": "bayern munich", "koln": "fc cologne", "fc koln": "fc cologne", "gladbach": "borussia monchengladbach",
        "bvb": "borussia dortmund", "psg": "paris saint germain", "om": "marseille", "inter": "internazionale",
        "juve": "juventus", "lakers": "los angeles lakers", "warriors": "golden state warriors",
    ]

    /// Takim adlari buyuk-kucuk harf, aksan ve noktalama gozetmeden eslesir; biri otekini iceriyorsa da
    /// ("Galatasaray" ve "Galatasaray SK") ve yaygin takma adlarda ("GS", "Man Utd", "Köln").
    public static func same(_ wanted: String, _ name: String) -> Bool {
        let a = fold(wanted), b = fold(name)
        if a.isEmpty || b.isEmpty { return false }
        if let full = nicknames[a], b == full || b.contains(full) { return true }
        return a == b || a.count >= 4 && b.contains(a) || b.count >= 4 && a.contains(b)
    }

    static func fold(_ text: String) -> String {
        let decomposed = text.replacingOccurrences(of: "ı", with: "i").replacingOccurrences(of: "İ", with: "i")
            .lowercased().decomposedStringWithCanonicalMapping
        var out = String.UnicodeScalarView()
        for scalar in decomposed.unicodeScalars {
            if scalar.properties.generalCategory == .nonspacingMark { continue }
            if scalar.properties.isAlphabetic || scalar.properties.numericType != nil {
                out.append(scalar)
            } else if let last = out.last, last != " " {
                out.append(" ")
            }
        }
        return String(out).trimmingCharacters(in: .whitespaces)
    }

    /// Bir gunun skor tablosu ne kadar saklanir. ESPN bir seferde bir gun verir; hafta gun gun istenir: bugun ve
    /// suren ya da baslamak uzere maci olan gunler `keep` kadar, bitmis gunler gunde iki kez, gelecek gunler uc saatte bir.
    public static func dayKeep(day: LocalDay, today: LocalDay, matches: [MatchInfo]?, now: Date, keep: TimeInterval) -> TimeInterval {
        if day == today { return keep }
        if let matches, matches.contains(where: { $0.state == .live || $0.state == .scheduled && $0.start.timeIntervalSince(now) < 3 * 3600 }) {
            return keep
        }
        return day < today ? 12 * 3600 : 3 * 3600
    }

    public static func scoreboard(_ json: Data, league: String) -> [MatchInfo] {
        guard let root = try? JSONSerialization.jsonObject(with: json) as? [String: Any],
              let events = root["events"] as? [[String: Any]] else { return [] }
        var matches: [MatchInfo] = []
        for e in events {
            guard let startText = str(e, "date"), let start = DateText.iso(startText) else { continue }
            let status = (e["status"] as? [String: Any])?["type"] as? [String: Any]
            let state = status.flatMap { str($0, "state") } ?? "pre"
            let detail = status.flatMap { str($0, "shortDetail") ?? str($0, "detail") } ?? ""
            guard let competitions = e["competitions"] as? [[String: Any]], let first = competitions.first,
                  let competitors = first["competitors"] as? [[String: Any]] else { continue }
            var home: [String: Any]?, away: [String: Any]?
            for c in competitors {
                if str(c, "homeAway") == "home" { home = c } else { away = c }
            }
            guard let home, let away else { continue }
            func team(_ c: [String: Any]) -> [String: Any]? { c["team"] as? [String: Any] }
            func name(_ c: [String: Any]) -> String { team(c).flatMap { str($0, "displayName") ?? str($0, "name") } ?? "?" }
            func score(_ c: [String: Any]) -> Int? { state == "pre" ? nil : str(c, "score").flatMap { Int($0) } }
            let matchState: MatchState = state == "in" ? .live : state == "post" ? .finished : .scheduled
            matches.append(MatchInfo(id: str(e, "id") ?? "", league: league, start: start, state: matchState, detail: detail,
                                     home: name(home), away: name(away), homeScore: score(home), awayScore: score(away),
                                     homeShort: team(home).flatMap { str($0, "abbreviation") },
                                     awayShort: team(away).flatMap { str($0, "abbreviation") },
                                     homeNick: team(home).flatMap { str($0, "shortDisplayName") },
                                     awayNick: team(away).flatMap { str($0, "shortDisplayName") }))
        }
        return matches.enumerated().sorted { $0.element.start != $1.element.start ? $0.element.start < $1.element.start : $0.offset < $1.offset }
            .map(\.element)
    }

    static func str(_ object: [String: Any], _ name: String) -> String? {
        switch object[name] {
        case let s as String: return s
        case let i as Int: return String(i)
        case let d as Double: return d == d.rounded() && abs(d) < 1e15 ? String(Int(d)) : String(d)
        default: return nil
        }
    }

    private static func races(_ json: Data) -> [[String: Any]]? {
        guard let root = try? JSONSerialization.jsonObject(with: json) as? [String: Any],
              let data = root["MRData"] as? [String: Any], let table = data["RaceTable"] as? [String: Any] else { return nil }
        return table["Races"] as? [[String: Any]]
    }

    private static func race(_ race: [String: Any]) -> RaceInfo? {
        let date = str(race, "date") ?? ""
        let time = str(race, "time") ?? "12:00:00Z"
        guard let start = DateText.iso("\(date)T\(time)") else { return nil }
        let circuit = race["Circuit"] as? [String: Any]
        let country = (circuit?["Location"] as? [String: Any]).flatMap { str($0, "country") } ?? ""
        return RaceInfo(name: str(race, "raceName") ?? "", circuit: circuit.flatMap { str($0, "circuitName") } ?? "",
                        country: country, start: start, round: str(race, "round").flatMap { Int($0) } ?? 0)
    }

    /// Bir sezonun yarislari (.../f1/current.json), sirayla.
    public static func schedule(_ json: Data) -> [RaceInfo] {
        (races(json) ?? []).compactMap(race).sorted { $0.start < $1.start }
    }

    /// Son yarisin podyumu (.../f1/current/last/results.json).
    public static func lastResult(_ json: Data) -> RaceResult? {
        guard let race = races(json)?.last, let results = race["Results"] as? [[String: Any]] else { return nil }
        return RaceResult(name: str(race, "raceName") ?? "", podium: results.prefix(3).map(driver))
    }

    private static func driver(_ entry: [String: Any]) -> String {
        guard let driver = entry["Driver"] as? [String: Any] else { return "?" }
        return "\(str(driver, "givenName") ?? "") \(str(driver, "familyName") ?? "")".trimmingCharacters(in: .whitespaces)
    }

    /// Pilotlar sampiyonasi (.../f1/current/driverStandings.json).
    public static func standings(_ json: Data) -> [DriverStanding] {
        guard let root = try? JSONSerialization.jsonObject(with: json) as? [String: Any],
              let data = root["MRData"] as? [String: Any], let table = data["StandingsTable"] as? [String: Any],
              let lists = table["StandingsLists"] as? [[String: Any]], let first = lists.first,
              let entries = first["DriverStandings"] as? [[String: Any]] else { return [] }
        var list: [DriverStanding] = []
        for entry in entries {
            let team = (entry["Constructors"] as? [[String: Any]])?.first.flatMap { str($0, "name") } ?? ""
            list.append(DriverStanding(position: str(entry, "position").flatMap { Int($0) } ?? list.count + 1, driver: driver(entry),
                                       team: team, points: str(entry, "points").flatMap { Double($0) } ?? 0))
        }
        return list
    }

    /// Takip edilen macta gol (ya da basket): skor son bakistan beri artti.
    public static func scored(before: MatchInfo?, now: MatchInfo) -> Bool {
        guard let before, now.state == .live else { return false }
        return (now.homeScore ?? 0) > (before.homeScore ?? 0) || (now.awayScore ?? 0) > (before.awayScore ?? 0)
    }
}
