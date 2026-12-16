import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/PrayerTimesTests.cs; iki DockHub ayni dakikalari verir.
final class PrayerTimesTests: XCTestCase {
    private let plus3 = TimeZone(secondsFromGMT: 3 * 3600)!
    private let plus2 = TimeZone(secondsFromGMT: 2 * 3600)!

    private func times(_ d: PrayerDay, _ zone: TimeZone) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = zone
        f.dateFormat = "HH:mm"
        return d.all.map { f.string(from: $0.time) }.joined(separator: " ")
    }

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int, _ zone: TimeZone) -> Date {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = zone
        return c.date(from: DateComponents(year: y, month: m, day: d, hour: h))!
    }

    func testIstanbulMatchesDiyanet() {
        let day = PrayerTimes.day(year: 2026, month: 12, day: 16, latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard)
        XCTAssertEqual(times(day, plus3), "06:43 08:15 13:05 15:23 17:44 19:11")
    }

    func testMakkahMatchesUmmAlQura() {
        let day = PrayerTimes.day(year: 2026, month: 12, day: 16, latitude: 21.4225, longitude: 39.8262, method: .ummAlQura, school: .standard)
        XCTAssertEqual(times(day, plus3), "05:29 06:51 12:16 15:20 17:41 19:11")
        XCTAssertEqual(day.isha.timeIntervalSince(day.maghrib), 90 * 60)
    }

    func testDiyanetAddsItsMinutes() {
        let plain = PrayerTimes.day(year: 2026, month: 12, day: 16, latitude: 41.0082, longitude: 28.9784, method: .kuwait, school: .standard)
        let turkey = PrayerTimes.day(year: 2026, month: 12, day: 16, latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard)
        XCTAssertEqual(turkey.sunrise.timeIntervalSince(plain.sunrise), -7 * 60)
        XCTAssertEqual(turkey.dhuhr.timeIntervalSince(plain.dhuhr), 5 * 60)
        XCTAssertEqual(turkey.asr.timeIntervalSince(plain.asr), 4 * 60)
        XCTAssertEqual(turkey.maghrib.timeIntervalSince(plain.maghrib), 7 * 60)
    }

    func testHanafiAsrIsLater() {
        let standard = PrayerTimes.day(year: 2026, month: 6, day: 21, latitude: 24.86, longitude: 67.01, method: .karachi, school: .standard)
        let hanafi = PrayerTimes.day(year: 2026, month: 6, day: 21, latitude: 24.86, longitude: 67.01, method: .karachi, school: .hanafi)
        let minutes = hanafi.asr.timeIntervalSince(standard.asr) / 60
        XCTAssertTrue((45...90).contains(minutes), "\(minutes)")
    }

    func testShortNorthernNightsKeepTheOrder() {
        let day = PrayerTimes.day(year: 2026, month: 6, day: 21, latitude: 59.91, longitude: 10.75, method: .muslimWorldLeague, school: .standard)
        let list = day.all.map(\.time)
        for i in 1..<list.count { XCTAssertGreaterThan(list[i], list[i - 1], times(day, plus2)) }
        XCTAssertLessThan(day.isha.timeIntervalSince(day.maghrib), 2 * 3600)
    }

    func testNextRollsOverToTomorrow() {
        let day = PrayerTimes.day(year: 2026, month: 12, day: 16, latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard)
        let noon = PrayerTimes.next(date(2026, 12, 16, 12, plus3), latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard, timeZone: plus3)
        XCTAssertEqual(noon.prayer, .dhuhr)
        XCTAssertEqual(noon.time, day.dhuhr)
        let late = PrayerTimes.next(date(2026, 12, 16, 23, plus3), latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard, timeZone: plus3)
        XCTAssertEqual(late.prayer, .fajr)
        let tomorrow = PrayerTimes.day(year: 2026, month: 12, day: 17, latitude: 41.0082, longitude: 28.9784, method: .turkey, school: .standard)
        XCTAssertEqual(late.time, tomorrow.fajr)
        XCTAssertEqual(PrayerTimes.current(date(2026, 12, 16, 3, plus3), day), .isha)
        XCTAssertEqual(PrayerTimes.current(date(2026, 12, 16, 14, plus3), day), .dhuhr)
    }

    func testCountdown() {
        XCTAssertEqual(PrayerTimes.countdown(61 * 60), "1:01")
        XCTAssertEqual(PrayerTimes.countdown(12), "0:01")
        XCTAssertEqual(PrayerTimes.countdown(-300), "0:00")
        XCTAssertEqual(PrayerTimes.countdown(600 * 60), "10:00")
    }

    func testMethodFollowsCountry() {
        XCTAssertEqual(PrayerTimes.forCountry("TR"), .turkey)
        XCTAssertEqual(PrayerTimes.forCountry("sa"), .ummAlQura)
        XCTAssertEqual(PrayerTimes.forCountry("PK"), .karachi)
        XCTAssertEqual(PrayerTimes.forCountry("US"), .northAmerica)
        XCTAssertEqual(PrayerTimes.forCountry("DE"), .muslimWorldLeague)
        XCTAssertEqual(PrayerTimes.forCountry(nil), .muslimWorldLeague)
        XCTAssertEqual(PrayerTimes.resolve(.auto, country: "TR"), .turkey)
        XCTAssertEqual(PrayerTimes.resolve(.egyptian, country: "TR"), .egyptian)
        XCTAssertEqual(PrayerTimes.resolve(AsrSchool.auto, country: "PK"), .hanafi)
        XCTAssertEqual(PrayerTimes.resolve(AsrSchool.auto, country: "TR"), .standard)
        XCTAssertEqual(PrayerMethod(rawValue: "UmmAlQura"), .ummAlQura)
    }
}
