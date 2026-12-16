import Foundation

/// Hesap yontemi. Windows karsiligi: Core/PrayerTimes.cs (ham degerler config'teki adlarla ayni).
public enum PrayerMethod: String, CaseIterable, Sendable {
    case auto = "Auto", turkey = "Turkey", muslimWorldLeague = "MuslimWorldLeague", egyptian = "Egyptian", karachi = "Karachi"
    case ummAlQura = "UmmAlQura", dubai = "Dubai", qatar = "Qatar", kuwait = "Kuwait", northAmerica = "NorthAmerica"
    case singapore = "Singapore", tehran = "Tehran"
}

/// Ikindi: Standard (Safii, Maliki, Hanbeli) golge boyu kadar, Hanefi iki kati.
public enum AsrSchool: String, CaseIterable, Sendable { case auto = "Auto", standard = "Standard", hanafi = "Hanafi" }

public enum Prayer: Int, CaseIterable, Sendable { case fajr, sunrise, dhuhr, asr, maghrib, isha }

/// Bir gunun vakitleri.
public struct PrayerDay: Sendable, Equatable {
    public let fajr, sunrise, dhuhr, asr, maghrib, isha: Date

    public subscript(_ prayer: Prayer) -> Date {
        switch prayer {
        case .fajr: fajr
        case .sunrise: sunrise
        case .dhuhr: dhuhr
        case .asr: asr
        case .maghrib: maghrib
        case .isha: isha
        }
    }

    public var all: [(prayer: Prayer, time: Date)] { Prayer.allCases.map { ($0, self[$0]) } }
}

/// Yontemin acilari ve otoritenin vakitlere ekledigi dakikalar.
public struct PrayerMethodSpec: Sendable {
    public var fajrAngle: Double
    public var ishaAngle: Double
    public var ishaMinutes = 0
    public var maghribAngle: Double = 0
    public var sunriseAdjust = 0, dhuhrAdjust = 0, asrAdjust = 0, maghribAdjust = 0
}

/// Namaz vakitleri, gunesin konumundan bu Mac'te hesaplanir (ag yok). Windows'la ayni formuller ve ayni dakikalar.
public enum PrayerTimes {
    public static func spec(_ method: PrayerMethod) -> PrayerMethodSpec {
        switch method {
        case .turkey: PrayerMethodSpec(fajrAngle: 18, ishaAngle: 17, sunriseAdjust: -7, dhuhrAdjust: 5, asrAdjust: 4, maghribAdjust: 7)
        case .egyptian: PrayerMethodSpec(fajrAngle: 19.5, ishaAngle: 17.5, dhuhrAdjust: 1)
        case .karachi: PrayerMethodSpec(fajrAngle: 18, ishaAngle: 18, dhuhrAdjust: 1)
        case .ummAlQura: PrayerMethodSpec(fajrAngle: 18.5, ishaAngle: 0, ishaMinutes: 90)
        case .dubai: PrayerMethodSpec(fajrAngle: 18.2, ishaAngle: 18.2, sunriseAdjust: -3, dhuhrAdjust: 3, asrAdjust: 3, maghribAdjust: 3)
        case .qatar: PrayerMethodSpec(fajrAngle: 18, ishaAngle: 0, ishaMinutes: 90)
        case .kuwait: PrayerMethodSpec(fajrAngle: 18, ishaAngle: 17.5)
        case .northAmerica: PrayerMethodSpec(fajrAngle: 15, ishaAngle: 15, dhuhrAdjust: 1)
        case .singapore: PrayerMethodSpec(fajrAngle: 20, ishaAngle: 18, dhuhrAdjust: 1)
        case .tehran: PrayerMethodSpec(fajrAngle: 17.7, ishaAngle: 14, maghribAngle: 4.5)
        case .auto, .muslimWorldLeague: PrayerMethodSpec(fajrAngle: 18, ishaAngle: 17, dhuhrAdjust: 1)
        }
    }

    public static func forCountry(_ country: String?) -> PrayerMethod {
        switch (country ?? "").uppercased() {
        case "TR", "CY", "AZ": .turkey
        case "SA", "YE": .ummAlQura
        case "AE", "OM", "BH": .dubai
        case "QA": .qatar
        case "KW": .kuwait
        case "EG", "SD", "LY", "SY", "LB", "JO", "IQ", "PS": .egyptian
        case "PK", "IN", "BD", "AF": .karachi
        case "US", "CA": .northAmerica
        case "SG", "MY", "ID", "BN": .singapore
        case "IR": .tehran
        default: .muslimWorldLeague
        }
    }

    public static func schoolForCountry(_ country: String?) -> AsrSchool {
        switch (country ?? "").uppercased() {
        case "PK", "IN", "BD", "AF": .hanafi
        default: .standard
        }
    }

    public static func resolve(_ method: PrayerMethod, country: String?) -> PrayerMethod { method == .auto ? forCountry(country) : method }
    public static func resolve(_ school: AsrSchool, country: String?) -> AsrSchool { school == .auto ? schoolForCountry(country) : school }

    // MARK: - Gunes

    private static func rad(_ d: Double) -> Double { d * .pi / 180 }
    private static func deg(_ r: Double) -> Double { r * 180 / .pi }
    private static func fixAngle(_ a: Double) -> Double { a - 360 * (a / 360).rounded(.down) }
    private static func fixHour(_ h: Double) -> Double { h - 24 * (h / 24).rounded(.down) }

    private static func julian(_ year: Int, _ month: Int, _ day: Int) -> Double {
        var y = Double(year), m = Double(month)
        if m <= 2 { y -= 1; m += 12 }
        let a = (y / 100).rounded(.down)
        let b = 2 - a + (a / 4).rounded(.down)
        return (365.25 * (y + 4716)).rounded(.down) + (30.6001 * (m + 1)).rounded(.down) + Double(day) + b - 1524.5
    }

    private static func sun(_ jd: Double) -> (declination: Double, equation: Double) {
        let d = jd - 2451545.0
        let g = fixAngle(357.529 + 0.98560028 * d)
        let q = fixAngle(280.459 + 0.98564736 * d)
        let l = fixAngle(q + 1.915 * sin(rad(g)) + 0.020 * sin(rad(2 * g)))
        let e = 23.439 - 0.00000036 * d
        let ra = deg(atan2(cos(rad(e)) * sin(rad(l)), cos(rad(l)))) / 15
        return (deg(asin(sin(rad(e)) * sin(rad(l)))), q / 15 - fixHour(ra))
    }

    // MARK: - Bir gun

    /// Takvim gununun vakitleri (mutlak Date; gosterirken yerel saate cevrilir).
    public static func day(year: Int, month: Int, day: Int, latitude: Double, longitude: Double, method: PrayerMethod,
                           school: AsrSchool) -> PrayerDay {
        let spec = spec(method)
        let asrFactor = school == .hanafi ? 2.0 : 1.0
        let jd = julian(year, month, day) - longitude / (15 * 24)

        func midDay(_ t: Double) -> Double { fixHour(12 - sun(jd + t).equation) }

        func angleTime(_ angle: Double, _ t: Double, before: Bool) -> Double {
            let decl = sun(jd + t).declination
            let noon = midDay(t)
            let c = (-sin(rad(angle)) - sin(rad(decl)) * sin(rad(latitude))) / (cos(rad(decl)) * cos(rad(latitude)))
            if c < -1 || c > 1 { return .nan }
            let span = deg(acos(c)) / 15
            return noon + (before ? -span : span)
        }

        func asrTime(_ t: Double) -> Double {
            let decl = sun(jd + t).declination
            let angle = -deg(atan(1 / (asrFactor + tan(rad(abs(latitude - decl))))))
            return angleTime(angle, t, before: false)
        }

        var fajr = angleTime(spec.fajrAngle, 5 / 24, before: true)
        var sunrise = angleTime(0.833, 6 / 24, before: true)
        let dhuhr = midDay(12 / 24)
        var asr = asrTime(13 / 24)
        var sunset = angleTime(0.833, 18 / 24, before: false)
        var maghrib = spec.maghribAngle > 0 ? angleTime(spec.maghribAngle, 18 / 24, before: false) : sunset
        var isha = spec.ishaMinutes > 0 ? maghrib + Double(spec.ishaMinutes) / 60 : angleTime(spec.ishaAngle, 18 / 24, before: false)

        if !sunrise.isNaN && !sunset.isNaN {
            let night = fixHour(sunrise - sunset)
            let fajrMax = spec.fajrAngle / 60 * night
            if fajr.isNaN || sunrise - fajr > fajrMax { fajr = sunrise - fajrMax }
            if spec.ishaMinutes == 0 {
                let ishaMax = spec.ishaAngle / 60 * night
                if isha.isNaN || isha - sunset > ishaMax { isha = sunset + ishaMax }
            }
            if spec.maghribAngle > 0 && (maghrib.isNaN || maghrib - sunset > spec.maghribAngle / 60 * night) {
                maghrib = sunset + spec.maghribAngle / 60 * night
            }
        }
        if sunrise.isNaN { sunrise = dhuhr - 6 }
        if sunset.isNaN { sunset = dhuhr + 6 }
        if maghrib.isNaN { maghrib = sunset }
        if fajr.isNaN { fajr = sunrise - 1.5 }
        if isha.isNaN { isha = maghrib + 1.5 }
        if asr.isNaN { asr = dhuhr + 3 }

        var utc = Calendar(identifier: .gregorian)
        utc.timeZone = TimeZone(identifier: "UTC")!
        let midnight = utc.date(from: DateComponents(year: year, month: month, day: day))!
        func at(_ hours: Double, _ minutes: Int) -> Date {
            let utcHours = hours - longitude / 15 + Double(minutes) / 60
            return midnight.addingTimeInterval((utcHours * 60).rounded() * 60)
        }
        return PrayerDay(fajr: at(fajr, 0), sunrise: at(sunrise, spec.sunriseAdjust), dhuhr: at(dhuhr, spec.dhuhrAdjust),
                         asr: at(asr, spec.asrAdjust), maghrib: at(maghrib, spec.maghribAdjust), isha: at(isha, 0))
    }

    /// `date`in takvim gunu (verilen saat diliminde).
    public static func day(for date: Date, latitude: Double, longitude: Double, method: PrayerMethod, school: AsrSchool,
                           timeZone: TimeZone = .current) -> PrayerDay {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        return day(year: c.year!, month: c.month!, day: c.day!, latitude: latitude, longitude: longitude, method: method, school: school)
    }

    /// `now`dan sonraki ilk vakit (yatsidan sonra yarinin imsaki). Gunes de sayilir: imsak vaktini bitirir.
    public static func next(_ now: Date, latitude: Double, longitude: Double, method: PrayerMethod, school: AsrSchool,
                            timeZone: TimeZone = .current) -> (prayer: Prayer, time: Date) {
        let today = day(for: now, latitude: latitude, longitude: longitude, method: method, school: school, timeZone: timeZone)
        if let next = today.all.first(where: { $0.time > now }) { return next }
        let tomorrow = day(for: now.addingTimeInterval(86_400), latitude: latitude, longitude: longitude, method: method, school: school,
                           timeZone: timeZone)
        return (.fajr, tomorrow.fajr)
    }

    /// Simdi hangi vaktin icindeyiz; bugunun imsakindan once dun gecenin yatsisi.
    public static func current(_ now: Date, _ day: PrayerDay) -> Prayer {
        day.all.last(where: { $0.time <= now })?.prayer ?? .isha
    }

    /// "1:05" ya da "0:42": sonraki vakte kalan saat ve dakika (dakikaya yukari yuvarlanir).
    public static func countdown(_ left: TimeInterval) -> String {
        let minutes = max(0, Int((left / 60).rounded(.up)))
        return "\(minutes / 60):" + String(format: "%02d", minutes % 60)
    }
}
