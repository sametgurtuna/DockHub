import Foundation

/// Saatsiz bir takvim gunu (yil, ay, gun). Windows karsiligi: .NET DateOnly.
public struct LocalDay: Sendable, Hashable, Comparable, CustomStringConvertible {
    public let year: Int
    public let month: Int
    public let day: Int

    public init(_ year: Int, _ month: Int, _ day: Int) {
        self.year = year
        self.month = month
        self.day = day
    }

    /// Bir anin verilen saat dilimindeki gunu.
    public init(_ date: Date, timeZone: TimeZone = .current) {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        self.init(c.year!, c.month!, c.day!)
    }

    /// 1 Ocak 1970'ten beri gecen gun (proleptik Gregoryen; H. Hinnant'in days_from_civil algoritmasi).
    public var dayNumber: Int {
        let y = month <= 2 ? year - 1 : year
        let era = (y >= 0 ? y : y - 399) / 400
        let yoe = y - era * 400
        let mp = (month + 9) % 12
        let doy = (153 * mp + 2) / 5 + day - 1
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
        return era * 146_097 + doe - 719_468
    }

    public init(dayNumber: Int) {
        let z = dayNumber + 719_468
        let era = (z >= 0 ? z : z - 146_096) / 146_097
        let doe = z - era * 146_097
        let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146_096) / 365
        let doy = doe - (365 * yoe + yoe / 4 - yoe / 100)
        let mp = (5 * doy + 2) / 153
        let d = doy - (153 * mp + 2) / 5 + 1
        let m = mp < 10 ? mp + 3 : mp - 9
        self.init(yoe + era * 400 + (m <= 2 ? 1 : 0), m, d)
    }

    public func adding(days: Int) -> LocalDay { LocalDay(dayNumber: dayNumber + days) }

    /// 0 pazar ... 6 cumartesi (.NET DayOfWeek gibi).
    public var weekday: Int { ((dayNumber % 7) + 7 + 4) % 7 }

    public static func daysInMonth(_ year: Int, _ month: Int) -> Int {
        switch month {
        case 2: return year % 4 == 0 && (year % 100 != 0 || year % 400 == 0) ? 29 : 28
        case 4, 6, 9, 11: return 30
        default: return 31
        }
    }

    /// Gunun basladigi an, verilen saat diliminde.
    public func start(in timeZone: TimeZone = .current) -> Date {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        return calendar.date(from: DateComponents(year: year, month: month, day: day))!
    }

    public static func < (a: LocalDay, b: LocalDay) -> Bool { a.dayNumber < b.dayNumber }

    public var description: String { String(format: "%04d-%02d-%02d", year, month, day) }
}

/// Metinden tarih: ISO 8601 ("2026-12-12T17:00Z", "2026-03-07T04:00:00Z", "2026-12-01") ve RSS'in RFC 822 bicimi.
public enum DateText {
    /// ISO 8601; saat dilimi yazilmamissa UTC sayilir (.NET AssumeUniversal gibi).
    public static func iso(_ text: String) -> Date? {
        let s = Array(text.trimmingCharacters(in: .whitespaces).utf8)
        var i = 0
        func number(_ count: Int) -> Int? {
            guard i + count <= s.count else { return nil }
            var v = 0
            for k in i..<(i + count) {
                guard s[k] >= 48 && s[k] <= 57 else { return nil }
                v = v * 10 + Int(s[k] - 48)
            }
            i += count
            return v
        }
        func take(_ c: UInt8) -> Bool {
            if i < s.count && s[i] == c { i += 1; return true }
            return false
        }
        guard let year = number(4), take(45), let month = number(2), take(45), let day = number(2),
              (1...12).contains(month), (1...LocalDay.daysInMonth(year, month)).contains(day) else { return nil }
        var hour = 0, minute = 0, second = 0.0
        if take(84) || take(116) || take(32) {
            guard let h = number(2), take(58), let m = number(2), h < 24, m < 60 else { return nil }
            hour = h
            minute = m
            if take(58) {
                guard let sec = number(2), sec < 61 else { return nil }
                second = Double(sec)
                if take(46) || take(44) {
                    var fraction = 0.0, scale = 0.1
                    while i < s.count, s[i] >= 48, s[i] <= 57 {
                        fraction += Double(s[i] - 48) * scale
                        scale /= 10
                        i += 1
                    }
                    second += fraction
                }
            }
        }
        var offset = 0
        if take(90) || take(122) {
            offset = 0
        } else if i < s.count, s[i] == 43 || s[i] == 45 {
            let sign = s[i] == 45 ? -1 : 1
            i += 1
            guard let h = number(2) else { return nil }
            _ = take(58)
            let m = number(2) ?? 0
            offset = sign * (h * 3600 + m * 60)
        }
        guard i == s.count else { return nil }
        let days = LocalDay(year, month, day).dayNumber
        let seconds = Double(days * 86_400 + hour * 3600 + minute * 60 - offset) + second
        return Date(timeIntervalSince1970: seconds)
    }
}
