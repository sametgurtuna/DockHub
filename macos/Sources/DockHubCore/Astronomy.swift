import Foundation

// Gunes, ay ve parlak gezegenler; bu Mac'te hesaplanir (internet gerekmez).
// Windows karsiligi: src/CustomDock/Core/Astronomy.cs. Ayni formuller, ayni test vakalari.

/// Gokyuzunde bir yer: ufkun kac derece ustunde ve kuzeyden saat yonunde kac derece.
public struct SkyPosition: Sendable, Equatable {
    public let altitude: Double
    public let azimuth: Double
}

/// Bir yerde gunesin gunu. Zamanlar mutlak (Date); gunes o yukseklige cikmiyorsa nil (kutup gunu ya da gecesi).
public struct SunDayTimes: Sendable {
    public let dawn: Date?
    public let sunrise: Date?
    public let goldenMorningEnd: Date?
    public let noon: Date
    public let goldenEveningStart: Date?
    public let sunset: Date?
    public let dusk: Date?
    /// Saniye.
    public let dayLength: TimeInterval
    public let noonAltitude: Double
}

public enum MoonPhaseName: String, Sendable, CaseIterable {
    case new = "New", waxingCrescent = "WaxingCrescent", firstQuarter = "FirstQuarter", waxingGibbous = "WaxingGibbous"
    case full = "Full", waningGibbous = "WaningGibbous", lastQuarter = "LastQuarter", waningCrescent = "WaningCrescent"
}

/// Ay: dongudeki yasi (0 yeni, 0.5 dolunay) ve aydinlik orani.
public struct MoonPhase: Sendable, Equatable {
    public let age: Double
    public let illumination: Double

    public var waxing: Bool { age < 0.5 }

    public var name: MoonPhaseName {
        switch age {
        case ..<0.0339, 0.9661...: return .new
        case ..<0.2161: return .waxingCrescent
        case ..<0.2839: return .firstQuarter
        case ..<0.4661: return .waxingGibbous
        case ..<0.5339: return .full
        case ..<0.7161: return .waningGibbous
        case ..<0.7839: return .lastQuarter
        default: return .waningCrescent
        }
    }
}

public enum Planet: Int, Sendable, CaseIterable {
    case mercury, venus, mars, jupiter, saturn

    public var englishName: String {
        switch self {
        case .mercury: "Mercury"
        case .venus: "Venus"
        case .mars: "Mars"
        case .jupiter: "Jupiter"
        case .saturn: "Saturn"
        }
    }
}

/// Bu gece gorulebilen bir gezegen: karanlikta en yuksekte oldugu an ve yeri.
public struct PlanetSighting: Sendable {
    public let planet: Planet
    public let best: Date
    public let position: SkyPosition
    public let elongation: Double
}

public struct SkyEvent: Sendable, Equatable {
    /// Olayin gunu (yil, ay, gun).
    public let year: Int, month: Int, day: Int
    public let name: String
    /// "shower:<saatlik oran>" ya da "eclipse".
    public let kind: String
}

public enum Astronomy {
    private static let rad = Double.pi / 180
    public static let synodicMonth = 29.530588853

    private static func sin(_ degrees: Double) -> Double { Foundation.sin(degrees * rad) }
    private static func cos(_ degrees: Double) -> Double { Foundation.cos(degrees * rad) }
    private static func normalize(_ degrees: Double) -> Double {
        let r = degrees.truncatingRemainder(dividingBy: 360)
        return (r + 360).truncatingRemainder(dividingBy: 360)
    }

    /// 1 Ocak 2000 12:00 UTC'den beri gecen gun.
    public static func days(_ date: Date) -> Double {
        (date.timeIntervalSince1970 - 946_728_000) / 86_400
    }

    private static func obliquity(_ d: Double) -> Double { 23.439 - 0.00000036 * d }

    /// Gunesin ekliptik boylami (derece).
    public static func sunLongitude(_ d: Double) -> Double {
        let g = normalize(357.529 + 0.98560028 * d)
        let q = normalize(280.459 + 0.98564736 * d)
        return normalize(q + 1.915 * sin(g) + 0.020 * sin(2 * g))
    }

    private static func eclipticToEquatorial(_ longitude: Double, _ latitude: Double, _ d: Double) -> (ra: Double, dec: Double) {
        let e = obliquity(d)
        let ra = atan2(sin(longitude) * cos(e) - tan(latitude * rad) * sin(e), cos(longitude)) / rad
        let dec = asin(sin(latitude) * cos(e) + cos(latitude) * sin(e) * sin(longitude)) / rad
        return (normalize(ra), dec)
    }

    private static func horizontal(_ ra: Double, _ dec: Double, _ d: Double, _ latitude: Double, _ longitude: Double) -> SkyPosition {
        let gmst = normalize(280.46061837 + 360.98564736629 * d)
        let hourAngle = normalize(gmst + longitude - ra)
        let altitude = asin(sin(latitude) * sin(dec) + cos(latitude) * cos(dec) * cos(hourAngle)) / rad
        let azimuth = atan2(-sin(hourAngle), tan(dec * rad) * cos(latitude) - sin(latitude) * cos(hourAngle)) / rad
        return SkyPosition(altitude: altitude, azimuth: normalize(azimuth))
    }

    public static func sun(_ date: Date, latitude: Double, longitude: Double) -> SkyPosition {
        let d = days(date)
        let (ra, dec) = eclipticToEquatorial(sunLongitude(d), 0, d)
        return horizontal(ra, dec, d, latitude, longitude)
    }

    /// Ayin ekliptik boylami (Meeus serisinin ana terimleri).
    public static func moonLongitude(_ d: Double) -> Double {
        let l = 218.316 + 13.176396 * d
        let m = 134.963 + 13.064993 * d
        let ms = 357.529 + 0.98560028 * d
        let dd = 297.850 + 12.190749 * d
        let f = 93.272 + 13.229350 * d
        var v = l + 6.289 * sin(m) - 1.274 * sin(m - 2 * dd) + 0.658 * sin(2 * dd) - 0.186 * sin(ms)
        v += -0.059 * sin(2 * m - 2 * dd) - 0.057 * sin(m - 2 * dd + ms) + 0.053 * sin(m + 2 * dd)
        v += 0.046 * sin(2 * dd - ms) + 0.041 * sin(m - ms) - 0.035 * sin(dd) - 0.031 * sin(m + ms)
        v += -0.015 * sin(2 * f - 2 * dd) + 0.011 * sin(m - 4 * dd)
        return normalize(v)
    }

    /// Ayin gunesten ekliptik boyunca uzakligi, 0-360 (0 yeni ay, 180 dolunay).
    public static func moonElongation(_ date: Date) -> Double {
        let d = days(date)
        return normalize(moonLongitude(d) - sunLongitude(d))
    }

    public static func moon(_ date: Date) -> MoonPhase {
        let e = moonElongation(date)
        return MoonPhase(age: e / 360, illumination: (1 - cos(e)) / 2)
    }

    /// `from` sonrasinda ayin gunesten `elongation` derece uzak oldugu ilk an (0 yeni ay, 180 dolunay).
    public static func nextMoonPhase(from: Date, elongation: Double) -> Date {
        func offset(_ t: Date) -> Double { normalize(moonElongation(t) - elongation) }
        let step: TimeInterval = 6 * 3600
        var a = from
        var previous = offset(a)
        for _ in 0..<(4 * 31) {
            var b = a.addingTimeInterval(step)
            let current = offset(b)
            if current < previous {
                for _ in 0..<30 {
                    let middle = a.addingTimeInterval(b.timeIntervalSince(a) / 2)
                    if offset(middle) < offset(a) { b = middle } else { a = middle }
                }
                return b
            }
            a = b
            previous = current
        }
        return a
    }

    /// Bir yerel gunde gunes: safak ve alacakaranlik (-6 derece), dogus ve batis (-0.833), altin saat (+6) ve oglen.
    public static func sunDay(year: Int, month: Int, day: Int, latitude: Double, longitude: Double,
                              timeZone: TimeZone = .current) -> SunDayTimes {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let start = calendar.date(from: DateComponents(year: year, month: month, day: day))!
        let end = calendar.date(byAdding: .day, value: 1, to: start)!
        func alt(_ t: Date) -> Double { sun(t, latitude: latitude, longitude: longitude).altitude }

        let step: TimeInterval = 600
        var noon = start
        var best = -Double.greatestFiniteMagnitude
        var t = start
        while t <= end {
            let a = alt(t)
            if a > best { best = a; noon = t }
            t = t.addingTimeInterval(step)
        }
        var window = step
        while window > 10 {
            if alt(noon.addingTimeInterval(-window / 2)) > alt(noon) { noon = noon.addingTimeInterval(-window / 2) }
            else if alt(noon.addingTimeInterval(window / 2)) > alt(noon) { noon = noon.addingTimeInterval(window / 2) }
            window /= 2
        }

        func cross(_ height: Double, rising: Bool) -> Date? {
            let (from, to) = rising ? (start, noon) : (noon, end)
            var previous = from
            var previousAlt = alt(from) - height
            var t = from.addingTimeInterval(step)
            while t <= to.addingTimeInterval(step) {
                let at = t > to ? to : t
                let a = alt(at) - height
                if rising ? (previousAlt < 0 && a >= 0) : (previousAlt >= 0 && a < 0) {
                    var lo = previous, hi = at
                    for _ in 0..<25 {
                        let middle = lo.addingTimeInterval(hi.timeIntervalSince(lo) / 2)
                        let above = alt(middle) - height >= 0
                        if above == rising { hi = middle } else { lo = middle }
                    }
                    return hi
                }
                previous = at
                previousAlt = a
                if at == to { break }
                t = t.addingTimeInterval(step)
            }
            return nil
        }

        let sunrise = cross(-0.833, rising: true)
        let sunset = cross(-0.833, rising: false)
        let length: TimeInterval
        if let r = sunrise, let s = sunset { length = s.timeIntervalSince(r) } else { length = best > 0 ? 86_400 : 0 }
        return SunDayTimes(dawn: cross(-6, rising: true), sunrise: sunrise, goldenMorningEnd: cross(6, rising: true), noon: noon,
                           goldenEveningStart: cross(6, rising: false), sunset: sunset, dusk: cross(-6, rising: false),
                           dayLength: length, noonAltitude: best)
    }

    // MARK: - Gezegenler

    /// JPL yaklasik Kepler ogeleri (E. M. Standish, 1800-2050): a, e, I, L, perihel boylami, dugum boylami; her biri ve yuzyillik degisimi.
    private static let elements: [[Double]] = [
        [0.38709927, 0.00000037, 0.20563593, 0.00001906, 7.00497902, -0.00594749, 252.25032350, 149472.67411175, 77.45779628, 0.16047689, 48.33076593, -0.12534081],
        [0.72333566, 0.00000390, 0.00677672, -0.00004107, 3.39467605, -0.00078890, 181.97909950, 58517.81538729, 131.60246718, 0.00268329, 76.67984255, -0.27769418],
        [1.52371034, 0.00001847, 0.09339410, 0.00007882, 1.84969142, -0.00813131, -4.55343205, 19140.30268499, -23.94362959, 0.44441088, 49.55953891, -0.29257343],
        [5.20288700, -0.00011607, 0.04838624, -0.00013253, 1.30439695, -0.00183714, 34.39644051, 3034.74612775, 14.72847983, 0.21252668, 100.47390909, 0.20469106],
        [9.53667594, -0.00125060, 0.05386179, -0.00050991, 2.48599187, 0.00193609, 49.95424423, 1222.49362201, 92.59887831, -0.41897216, 113.66242448, -0.28867794],
    ]

    private static let earthElements: [Double] =
        [1.00000261, 0.00000562, 0.01671123, -0.00004392, -0.00001531, -0.01294668, 100.46457166, 35999.37244981, 102.93768193, 0.32327364, 0, 0]

    private static func heliocentric(_ el: [Double], _ d: Double) -> (x: Double, y: Double, z: Double) {
        let t = d / 36525
        let a = el[0] + el[1] * t, e = el[2] + el[3] * t, i = el[4] + el[5] * t
        let l = el[6] + el[7] * t, perihelion = el[8] + el[9] * t, node = el[10] + el[11] * t
        let omega = perihelion - node
        var m = normalize(l - perihelion)
        if m > 180 { m -= 360 }
        let ecc = e / rad
        var big = m + ecc * sin(m)
        for _ in 0..<10 {
            let delta = (m - (big - ecc * sin(big))) / (1 - e * cos(big))
            big += delta
            if abs(delta) < 1e-7 { break }
        }
        let xp = a * (cos(big) - e), yp = a * (1 - e * e).squareRoot() * sin(big)
        let x = (cos(omega) * cos(node) - sin(omega) * sin(node) * cos(i)) * xp + (-sin(omega) * cos(node) - cos(omega) * sin(node) * cos(i)) * yp
        let y = (cos(omega) * sin(node) + sin(omega) * cos(node) * cos(i)) * xp + (-sin(omega) * sin(node) + cos(omega) * cos(node) * cos(i)) * yp
        let z = sin(omega) * sin(i) * xp + cos(omega) * sin(i) * yp
        return (x, y, z)
    }

    /// Bir gezegenin yer merkezli ekliptik boylami ve enlemi (derece).
    public static func planetEcliptic(_ planet: Planet, _ date: Date) -> (longitude: Double, latitude: Double) {
        let d = days(date)
        let p = heliocentric(elements[planet.rawValue], d)
        let earth = heliocentric(earthElements, d)
        let x = p.x - earth.x, y = p.y - earth.y, z = p.z - earth.z
        return (normalize(atan2(y, x) / rad), atan2(z, (x * x + y * y).squareRoot()) / rad)
    }

    /// Dunyadan bakinca gezegenle gunes arasindaki derece.
    public static func elongation(_ planet: Planet, _ date: Date) -> Double {
        let (lon, lat) = planetEcliptic(planet, date)
        let sunLon = sunLongitude(days(date))
        return acos(min(1, max(-1, cos(lat) * cos(lon - sunLon)))) / rad
    }

    public static func planetPosition(_ planet: Planet, _ date: Date, latitude: Double, longitude: Double) -> SkyPosition {
        let d = days(date)
        let (lon, lat) = planetEcliptic(planet, date)
        let (ra, dec) = eclipticToEquatorial(lon, lat, d)
        return horizontal(ra, dec, d, latitude, longitude)
    }

    /// Verilen gunun aksamindan sonraki gece, gok karanlikken (gunes -12 derecenin altinda) en az 10 derece yukselen gezegenler.
    public static func visiblePlanets(year: Int, month: Int, day: Int, latitude: Double, longitude: Double,
                                      timeZone: TimeZone = .current) -> [PlanetSighting] {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let start = calendar.date(from: DateComponents(year: year, month: month, day: day, hour: 12))!
        var sightings: [PlanetSighting] = []
        for planet in Planet.allCases {
            var best: PlanetSighting?
            var t = start
            while t < start.addingTimeInterval(86_400) {
                defer { t = t.addingTimeInterval(1200) }
                if sun(t, latitude: latitude, longitude: longitude).altitude > -12 { continue }
                let position = planetPosition(planet, t, latitude: latitude, longitude: longitude)
                if position.altitude < 10 { continue }
                if best == nil || position.altitude > best!.position.altitude {
                    best = PlanetSighting(planet: planet, best: t, position: position, elongation: elongation(planet, t))
                }
            }
            if let best { sightings.append(best) }
        }
        return sightings
    }

    /// Bir azimut icin "N", "NE"...
    public static func direction(_ azimuth: Double) -> String {
        ["N", "NE", "E", "SE", "S", "SW", "W", "NW"][Int((normalize(azimuth) / 45).rounded()) % 8]
    }

    // MARK: - Meteor yagmurlari ve tutulmalar

    private static let showers: [(month: Int, day: Int, name: String, rate: Int)] = [
        (1, 3, "Quadrantids", 110), (4, 22, "Lyrids", 18), (5, 6, "Eta Aquariids", 50), (7, 30, "Southern Delta Aquariids", 25),
        (8, 12, "Perseids", 100), (10, 8, "Draconids", 10), (10, 21, "Orionids", 20), (11, 17, "Leonids", 15),
        (12, 14, "Geminids", 150), (12, 22, "Ursids", 10),
    ]

    /// 2030'a kadar tutulmalar (en buyuk tutulmanin UTC gunu).
    private static let eclipses: [(date: String, kind: String)] = [
        ("2026-02-17", "Annular solar eclipse"), ("2026-03-03", "Total lunar eclipse"), ("2026-08-12", "Total solar eclipse"),
        ("2026-08-28", "Partial lunar eclipse"), ("2027-02-06", "Annular solar eclipse"), ("2027-02-20", "Penumbral lunar eclipse"),
        ("2027-07-18", "Penumbral lunar eclipse"), ("2027-08-02", "Total solar eclipse"), ("2027-08-17", "Penumbral lunar eclipse"),
        ("2028-01-12", "Partial lunar eclipse"), ("2028-01-26", "Annular solar eclipse"), ("2028-07-06", "Partial lunar eclipse"),
        ("2028-07-22", "Total solar eclipse"), ("2028-12-31", "Total lunar eclipse"), ("2029-01-14", "Partial solar eclipse"),
        ("2029-06-12", "Partial solar eclipse"), ("2029-06-26", "Total lunar eclipse"), ("2029-07-11", "Partial solar eclipse"),
        ("2029-12-05", "Partial solar eclipse"), ("2029-12-20", "Total lunar eclipse"), ("2030-06-01", "Annular solar eclipse"),
        ("2030-06-15", "Partial lunar eclipse"), ("2030-11-25", "Total solar eclipse"), ("2030-12-09", "Penumbral lunar eclipse"),
    ]

    /// Verilen gunden itibaren meteor yagmuru zirveleri ve tutulmalar, en yakin once.
    public static func upcomingEvents(year: Int, month: Int, day: Int, count: Int) -> [SkyEvent] {
        var events: [SkyEvent] = []
        for y in year...(year + 1) {
            for s in showers { events.append(SkyEvent(year: y, month: s.month, day: s.day, name: s.name, kind: "shower:\(s.rate)")) }
        }
        for e in eclipses {
            let parts = e.date.split(separator: "-").compactMap { Int($0) }
            events.append(SkyEvent(year: parts[0], month: parts[1], day: parts[2], name: e.kind, kind: "eclipse"))
        }
        func key(_ e: SkyEvent) -> Int { e.year * 10_000 + e.month * 100 + e.day }
        let from = year * 10_000 + month * 100 + day
        return Array(events.filter { key($0) >= from }.sorted { key($0) < key($1) }.prefix(count))
    }
}
