import Foundation
import XCTest
@testable import DockHubCore
import DockHubPlatform

// Windows tarafindaki AstronomyTests, PolarSkyTests, FeedParserTests, FeedEncodingTests, InfoMathTests, SportsTests ve
// WidgetMathTests'in aynasi: ayni girdiler, ayni beklenen degerler.

private func tzOffset(_ hours: Int) -> TimeZone { TimeZone(secondsFromGMT: hours * 3600)! }

private func at(_ y: Int, _ mo: Int, _ d: Int, _ h: Int = 0, _ mi: Int = 0, _ s: Int = 0, in tz: TimeZone = tzOffset(0)) -> Date {
    var calendar = Calendar(identifier: .gregorian)
    calendar.timeZone = tz
    return calendar.date(from: DateComponents(year: y, month: mo, day: d, hour: h, minute: mi, second: s))!
}

private func near(_ expected: Date, _ actual: Date?, minutes: Double, file: StaticString = #filePath, line: UInt = #line) {
    guard let actual else { return XCTFail("nil", file: file, line: line) }
    XCTAssertLessThanOrEqual(abs(actual.timeIntervalSince(expected)) / 60, minutes, "expected \(expected), got \(actual)", file: file, line: line)
}

private let repoRoot = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()

private func fixture(_ name: String) throws -> Data {
    try Data(contentsOf: repoRoot.appendingPathComponent("tests/CustomDock.Tests/Fixtures/\(name)"))
}

final class AstronomyTests: XCTestCase {
    func testSunriseAndSunsetMatchTheAlmanac() {
        let istanbul: TimeZone = tzOffset(3)
        let london: TimeZone = tzOffset(0)
        let summer = Astronomy.sunDay(year: 2026, month: 6, day: 21, latitude: 41.0138, longitude: 28.9497, timeZone: istanbul)
        near(at(2026, 6, 21, 5, 32, in: istanbul), summer.sunrise, minutes: 4)
        near(at(2026, 6, 21, 20, 39, in: istanbul), summer.sunset, minutes: 4)
        XCTAssert((15...15.3).contains(summer.dayLength / 3600))

        let winter = Astronomy.sunDay(year: 2026, month: 12, day: 21, latitude: 51.5074, longitude: -0.1278, timeZone: london)
        near(at(2026, 12, 21, 8, 4, in: london), winter.sunrise, minutes: 4)
        near(at(2026, 12, 21, 15, 53, in: london), winter.sunset, minutes: 4)
        let order: [Date?] = [winter.dawn, winter.sunrise, winter.goldenMorningEnd, winter.noon, winter.goldenEveningStart, winter.sunset, winter.dusk]
        let times = order.compactMap { $0 }
        XCTAssertEqual(times.count, 7)
        XCTAssertEqual(times, times.sorted())
    }

    func testPolarNightHasNoSunrise() {
        let night = Astronomy.sunDay(year: 2026, month: 12, day: 21, latitude: 69.65, longitude: 18.96, timeZone: tzOffset(1))
        XCTAssertNil(night.sunrise)
        XCTAssertNil(night.sunset)
        XCTAssertEqual(night.dayLength, 0)
        XCTAssert(night.noonAltitude < 0)
        XCTAssertNotNil(night.dawn)
        XCTAssertNotNil(night.dusk)
    }

    func testTromsoHasTheMidnightSunInJune() {
        let day = Astronomy.sunDay(year: 2026, month: 6, day: 21, latitude: 69.65, longitude: 18.96, timeZone: tzOffset(2))
        XCTAssertNil(day.sunrise)
        XCTAssertNil(day.sunset)
        XCTAssert(day.noonAltitude > 0)
        XCTAssertEqual(day.dayLength, 86_400)
    }

    func testSydneyHasLongDaysInDecember() {
        let day = Astronomy.sunDay(year: 2026, month: 12, day: 21, latitude: -33.8688, longitude: 151.2093, timeZone: tzOffset(10))
        XCTAssertNotNil(day.sunrise)
        XCTAssert((14.2...14.6).contains(day.dayLength / 3600))
    }

    func testFullAndNewMoonsFallOnTheRightDays() {
        near(at(2026, 3, 3, 11, 38), Astronomy.nextMoonPhase(from: at(2026, 2, 25), elongation: 180), minutes: 180)
        near(at(2026, 8, 12, 17, 37), Astronomy.nextMoonPhase(from: at(2026, 8, 1), elongation: 0), minutes: 180)
        XCTAssert((0.99...1.0).contains(Astronomy.moon(at(2026, 3, 3, 11, 38)).illumination))
        XCTAssertEqual(Astronomy.moon(at(2026, 3, 3, 11, 38)).name, .full)
        XCTAssertEqual(Astronomy.moon(at(2026, 8, 12, 17, 37)).name, .new)
        let waxing = Astronomy.moon(at(2026, 8, 16))
        XCTAssert(waxing.waxing)
        XCTAssertEqual(waxing.name, .waxingCrescent)
    }

    func testOuterPlanetsAreOppositeTheSunAtOpposition() {
        XCTAssertGreaterThan(Astronomy.elongation(.jupiter, at(2026, 1, 10)), 175)
        XCTAssertGreaterThan(Astronomy.elongation(.saturn, at(2025, 9, 21)), 175)
        XCTAssertGreaterThan(Astronomy.elongation(.mars, at(2025, 1, 16)), 172)
        for day in stride(from: 0, to: 365, by: 15) {
            let t = at(2026, 1, 1).addingTimeInterval(Double(day) * 86_400)
            XCTAssertLessThan(Astronomy.elongation(.venus, t), 48)
            XCTAssertLessThan(Astronomy.elongation(.mercury, t), 29)
        }
    }

    func testAPlanetAtOppositionIsUpTonight() {
        let planets = Astronomy.visiblePlanets(year: 2026, month: 1, day: 10, latitude: 41.0138, longitude: 28.9497, timeZone: tzOffset(3))
        let jupiter = planets.filter { $0.planet == .jupiter }
        XCTAssertEqual(jupiter.count, 1)
        XCTAssertGreaterThan(jupiter[0].position.altitude, 40)
    }

    func testDirectionsAndSkyEvents() {
        XCTAssertEqual(Astronomy.direction(359), "N")
        XCTAssertEqual(Astronomy.direction(91), "E")
        XCTAssertEqual(Astronomy.direction(225), "SW")
        let events = Astronomy.upcomingEvents(year: 2026, month: 12, day: 12, count: 3)
        XCTAssertEqual([events[0].year, events[0].month, events[0].day], [2026, 12, 14])
        XCTAssertEqual(events[0].name, "Geminids")
        for (a, b) in zip(events, events.dropFirst()) {
            XCTAssertLessThanOrEqual(LocalDay(a.year, a.month, a.day), LocalDay(b.year, b.month, b.day))
        }
    }
}

final class FeedParserTests: XCTestCase {
    func testReadsRssNewestFirst() throws {
        let xml = """
            <?xml version="1.0"?>
            <rss version="2.0"><channel><title>Tech &amp; more</title>
              <item><title>Old</title><link>https://example.com/old</link><pubDate>Fri, 11 Dec 2026 08:00:00 GMT</pubDate></item>
              <item><title><![CDATA[New <b>story</b>]]></title><link>https://example.com/new</link><pubDate>Sat, 12 Dec 2026 15:04:05 +0300</pubDate>
                <description>&lt;p&gt;Hello&lt;/p&gt;</description></item>
              <item><title>No link</title></item>
              <item><title>Bad link</title><link>javascript:alert(1)</link></item>
            </channel></rss>
            """
        let feed = try XCTUnwrap(FeedParser.parse(xml))
        XCTAssertEqual(feed.title, "Tech & more")
        XCTAssertEqual(feed.items.map(\.title), ["New story", "Old"])
        XCTAssertEqual(feed.items[0].published, at(2026, 12, 12, 12, 4, 5))
        XCTAssertEqual(feed.items[0].summary, "Hello")
        XCTAssertEqual(feed.items[0].source, "Tech & more")
    }

    func testReadsAtomAndRdf() throws {
        let atom = """
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Blog</title>
              <entry><title>Post</title><link rel="alternate" href="https://blog.example/post"/><updated>2026-12-10T10:00:00Z</updated></entry>
            </feed>
            """
        let parsed = try XCTUnwrap(FeedParser.parse(atom))
        XCTAssertEqual(parsed.items.map(\.title), ["Post"])
        XCTAssertEqual(parsed.items[0].link, "https://blog.example/post")
        XCTAssertEqual(parsed.items[0].published, at(2026, 12, 10, 10))

        let rdf = """
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <channel><title>Old school</title></channel>
              <item><title>Item</title><link>https://old.example/1</link><dc:date>2026-12-01T00:00:00Z</dc:date></item>
            </rdf:RDF>
            """
        let old = try XCTUnwrap(FeedParser.parse(rdf))
        XCTAssertEqual(old.title, "Old school")
        XCTAssertEqual(old.items.first?.published, at(2026, 12, 1))
        XCTAssertNil(FeedParser.parse("<html><body>not a feed</body></html>"))
        XCTAssertNil(FeedParser.parse("not xml at all"))
    }

    func testFindsTheFeedOfAPage() {
        let html = """
            <html><head><link rel="stylesheet" href="/a.css">
            <link rel="alternate" type="application/rss+xml" title="RSS" href="/feed.xml">
            <link type='application/atom+xml' rel='alternate' href='https://cdn.example/atom'>
            </head></html>
            """
        let feeds = FeedParser.discover(html, page: URL(string: "https://news.example/section/")!)
        XCTAssertEqual(feeds, ["https://news.example/feed.xml", "https://cdn.example/atom"])
        XCTAssert(FeedParser.looksLikeFeed("<?xml version=\"1.0\"?><rss>"))
        XCTAssertFalse(FeedParser.looksLikeFeed("<!doctype html><html>"))
    }

    func testMergesFeedsWithoutDuplicates() {
        let a = [FeedItem(title: "A", link: "https://x/1", published: at(2026, 1, 2), source: "X", summary: nil),
                 FeedItem(title: "B", link: "https://x/2", published: at(2026, 1, 1), source: "X", summary: nil)]
        let b = [FeedItem(title: "A again", link: "https://X/1", published: at(2026, 1, 3), source: "Y", summary: nil),
                 FeedItem(title: "C", link: "https://y/3", published: nil, source: "Y", summary: nil)]
        let merged = FeedParser.merge([a, b], count: 10)
        XCTAssertEqual(merged.count, 3)
        XCTAssertEqual(merged.last?.title, "C")
        XCTAssert(FeedParser.suggestions(for: "tr").contains { $0.language == "tr" })
        XCTAssert(FeedParser.suggestions(for: "tr").contains { $0.language == "en" })
        XCTAssertEqual(Set(FeedParser.suggestions.map(\.url)).count, FeedParser.suggestions.count)
    }

    func testATurkishFeedInIso88599KeepsItsLetters() throws {
        for header in [nil, "utf-8"] as [String?] {
            let text = FeedParser.decode(try fixture("feed-iso-8859-9.xml"), headerCharset: header, host: "ornek.com.tr")
            let feed = try XCTUnwrap(FeedParser.parse(text))
            XCTAssertEqual(feed.title, "Örnek Haber")
            XCTAssertEqual(feed.items.map(\.title), ["Doğu Karadeniz'de şiddetli yağış uyarısı"])
            XCTAssert(feed.items[0].summary?.contains("Işık, ğ, ü, ş, ı, ö, ç ve İ") == true)
        }
    }

    func testEncodingFallbacks() {
        let bom = Data([0xEF, 0xBB, 0xBF] + Array("<rss><channel><title>Ağ</title></channel></rss>".utf8))
        XCTAssertEqual(FeedParser.decode(bom, headerCharset: nil), "<rss><channel><title>Ağ</title></channel></rss>")

        let latin1 = Data("<rss><channel><title>Größe</title></channel></rss>".unicodeScalars.map { UInt8($0.value) })
        XCTAssert(FeedParser.decode(latin1, headerCharset: "ISO-8859-1").contains("Größe"))

        XCTAssert(FeedParser.decode(Data("<rss><title>çiçek</title></rss>".utf8), headerCharset: nil, host: "site.com.tr").contains("çiçek"))
        // windows-1254: s 0xFE, i (noktasiz) 0xFD, g 0xF0.
        let turkish = Data(Array("<rss><title>".utf8) + [0xFE, 0x69, 0xFE, 0x65, 0x20, 0xFD, 0xF0, 0x64, 0xFD, 0x72] + Array("</title></rss>".utf8))
        XCTAssert(FeedParser.decode(turkish, headerCharset: nil, host: "site.com.tr").contains("şişe ığdır"))
    }
}

final class InfoMathTests: XCTestCase {
    func testAirQualityBands() {
        XCTAssertEqual(AirMath.europeanBand(12), 0)
        XCTAssertEqual(AirMath.europeanBand(45), 2)
        XCTAssertEqual(AirMath.europeanBand(130), 5)
        XCTAssertEqual(AirMath.usBand(50), 0)
        XCTAssertEqual(AirMath.usBand(120), 2)
        XCTAssertEqual(AirMath.pollenBand(150), 3)
        XCTAssertEqual(AirMath.europeanName(2), "Moderate")
    }

    func testPriceAlarmRingsOnceWhenCrossed() {
        XCTAssertFalse(PriceAlarm.crossed(previous: nil, current: 110, threshold: 100, above: true))
        XCTAssertTrue(PriceAlarm.crossed(previous: 99, current: 101, threshold: 100, above: true))
        XCTAssertFalse(PriceAlarm.crossed(previous: 101, current: 105, threshold: 100, above: true))
        XCTAssertTrue(PriceAlarm.crossed(previous: 101, current: 99, threshold: 100, above: false))
        XCTAssertFalse(PriceAlarm.crossed(previous: 99, current: 98, threshold: 100, above: false))
    }

    func testYearlyDaysAndCountdowns() {
        let today = LocalDay(2026, 12, 12)
        XCTAssertEqual(DayMath.nextYearly(today, month: 12, day: 12), LocalDay(2026, 12, 12))
        XCTAssertEqual(DayMath.nextYearly(today, month: 3, day: 1), LocalDay(2027, 3, 1))
        XCTAssertEqual(DayMath.nextYearly(today, month: 2, day: 29), LocalDay(2027, 2, 28))
        XCTAssertEqual(DayMath.daysUntil(today, LocalDay(2026, 12, 31)), 19)
        XCTAssertEqual(DayMath.turns(1997, LocalDay(2027, 3, 1)), 30)
        XCTAssertNil(DayMath.turns(nil, LocalDay(2027, 3, 1)))
    }

    func testDiceAndWheel() {
        var random = SystemRandomNumberGenerator()
        let dice = Chance.dice(3, using: &random)
        XCTAssertEqual(dice.count, 3)
        XCTAssert(dice.allSatisfy { (1...6).contains($0) })
        XCTAssertEqual(Chance.options("Pizza, Sushi\n\nKebab"), ["Pizza", "Sushi", "Kebab"])
        for count in 2...8 {
            for index in 0..<count {
                XCTAssertEqual(Chance.sliceAt(angle: Chance.wheelAngle(index: index, count: count, turns: 5, jitter: 0.3), count: count), index)
            }
        }
    }

    func testReadsAnEspnScoreboard() {
        let json = """
            {"events":[
              {"id":"1","date":"2026-12-12T17:00Z","status":{"type":{"state":"in","shortDetail":"63'"}},
               "competitions":[{"competitors":[
                 {"homeAway":"home","score":"2","team":{"displayName":"Galatasaray","abbreviation":"GAL"}},
                 {"homeAway":"away","score":"1","team":{"displayName":"Fenerbahçe","abbreviation":"FEN"}}]}]},
              {"id":"2","date":"2026-12-13T19:45Z","status":{"type":{"state":"pre","shortDetail":"Sun 7:45 PM"}},
               "competitions":[{"competitors":[
                 {"homeAway":"away","score":"0","team":{"displayName":"Beşiktaş","abbreviation":"BJK"}},
                 {"homeAway":"home","score":"0","team":{"displayName":"Trabzonspor","abbreviation":"TS"}}]}]}
            ]}
            """
        let matches = SportsParser.scoreboard(Data(json.utf8), league: "tur.1")
        XCTAssertEqual(matches.count, 2)
        XCTAssertEqual(matches[0].state, .live)
        XCTAssertEqual(matches[0].homeScore, 2)
        XCTAssertEqual(matches[0].awayScore, 1)
        XCTAssertNil(matches[1].homeScore)
        XCTAssertEqual(matches[1].home, "Trabzonspor")
        XCTAssert(matches[0].involves(["fenerbahce"]))
        XCTAssert(matches[1].involves(["BJK"]))
        XCTAssertFalse(matches[1].involves(["Galatasaray"]))
        var before = matches[0]
        before.homeScore = 1
        XCTAssert(SportsParser.scored(before: before, now: matches[0]))
        XCTAssertFalse(SportsParser.scored(before: nil, now: matches[0]))
    }

    func testReadsFormulaOneData() throws {
        let schedule = """
            {"MRData":{"RaceTable":{"Races":[
              {"round":"2","raceName":"Saudi Arabian Grand Prix","date":"2027-03-14","time":"17:00:00Z","Circuit":{"circuitName":"Jeddah","Location":{"country":"Saudi Arabia"}}},
              {"round":"1","raceName":"Australian Grand Prix","date":"2027-03-07","time":"04:00:00Z","Circuit":{"circuitName":"Albert Park","Location":{"country":"Australia"}}}]}}}
            """
        let races = SportsParser.schedule(Data(schedule.utf8))
        XCTAssertEqual(races[0].name, "Australian Grand Prix")
        XCTAssertEqual(races[0].start, at(2027, 3, 7, 4))
        XCTAssertEqual(races[0].country, "Australia")

        let results = """
            {"MRData":{"RaceTable":{"Races":[{"raceName":"Abu Dhabi Grand Prix","Results":[
              {"Driver":{"givenName":"Lando","familyName":"Norris"}},{"Driver":{"givenName":"Max","familyName":"Verstappen"}},
              {"Driver":{"givenName":"Oscar","familyName":"Piastri"}},{"Driver":{"givenName":"Charles","familyName":"Leclerc"}}]}]}}}
            """
        XCTAssertEqual(try XCTUnwrap(SportsParser.lastResult(Data(results.utf8))).podium, ["Lando Norris", "Max Verstappen", "Oscar Piastri"])

        let standings = """
            {"MRData":{"StandingsTable":{"StandingsLists":[{"DriverStandings":[
              {"position":"1","points":"423","Driver":{"givenName":"Lando","familyName":"Norris"},"Constructors":[{"name":"McLaren"}]}]}]}}}
            """
        let leader = SportsParser.standings(Data(standings.utf8))
        XCTAssertEqual(leader, [DriverStanding(position: 1, driver: "Lando Norris", team: "McLaren", points: 423)])
    }

    func testReadsTheRecordedTurkishLeagueDay() throws {
        let matches = SportsParser.scoreboard(try fixture("espn-tur1-2026-12-13.json"), league: "soccer/tur.1")
        XCTAssertEqual(matches.count, 2)
        let derby = try XCTUnwrap(matches.first { $0.id == "401888223" })
        XCTAssertEqual([derby.home, derby.away], ["Fenerbahce", "Trabzonspor"])
        XCTAssertEqual(derby.homeScore, 3)
        XCTAssertEqual(derby.awayScore, 1)
        XCTAssertEqual(derby.state, .finished)
        XCTAssertEqual([derby.homeShort, derby.awayShort], ["FEN", "TRAB"])
        XCTAssertEqual(derby.start, at(2026, 12, 13, 16))
        XCTAssert(derby.involves(["Fenerbahçe"]))
        XCTAssert(derby.involves(["FB"]))
        XCTAssert(derby.involves(["ts"]))
        let early = try XCTUnwrap(matches.first { $0.id == "401888222" })
        XCTAssertEqual(early.awayNick, "Genclerbirli")
        XCTAssert(early.involves(["Gençlerbirliği"]))
        XCTAssertFalse(early.involves(["Galatasaray", "Beşiktaş"]))
    }

    func testTeamNamesMatchTheWayPeopleTypeThem() {
        let same = [("Beşiktaş", "Besiktas"), ("Başakşehir", "Istanbul Basaksehir"), ("Kasımpaşa", "Kasimpasa"), ("Çorum FK", "Çorum FK"),
                    ("GS", "Galatasaray"), ("Man Utd", "Manchester United"), ("Man City", "Manchester City"), ("Köln", "FC Cologne"),
                    ("Bayern München", "Bayern Munich"), ("PSG", "Paris Saint-Germain"), ("Atlético", "Atlético Madrid"), ("Barça", "Barcelona")]
        for (typed, espn) in same { XCTAssert(SportsParser.same(typed, espn), "\(typed) ~ \(espn)") }
        for (typed, espn) in [("Galatasaray", "Fenerbahce"), ("Man Utd", "Manchester City"), ("FB", "Besiktas")] {
            XCTAssertFalse(SportsParser.same(typed, espn), "\(typed) !~ \(espn)")
        }
    }

    func testDaysOfTheWeekAreRefreshedAsOftenAsTheyChange() {
        let today = LocalDay(2026, 12, 13)
        let now = at(2026, 12, 13, 12)
        let keep: TimeInterval = 600
        XCTAssertEqual(SportsParser.dayKeep(day: today, today: today, matches: nil, now: now, keep: keep), keep)
        XCTAssertEqual(SportsParser.dayKeep(day: today.adding(days: -2), today: today, matches: [], now: now, keep: keep), 12 * 3600)
        XCTAssertEqual(SportsParser.dayKeep(day: today.adding(days: 4), today: today, matches: [], now: now, keep: keep), 3 * 3600)
        var live = MatchInfo(id: "1", league: "soccer/tur.1", start: now.addingTimeInterval(-3600), state: .live, detail: "80'",
                             home: "A", away: "B", homeScore: 1, awayScore: 0, homeShort: nil, awayShort: nil)
        XCTAssertEqual(SportsParser.dayKeep(day: today.adding(days: -1), today: today, matches: [live], now: now, keep: keep), keep)
        live.state = .scheduled
        live.start = now.addingTimeInterval(7200)
        XCTAssertEqual(SportsParser.dayKeep(day: today.adding(days: 1), today: today, matches: [live], now: now, keep: keep), keep)
    }
}

final class WidgetMathTests: XCTestCase {
    func testDisk() {
        XCTAssertEqual(DiskMath.usedPercent(total: 1000, free: 100), 90, accuracy: 0.001)
        XCTAssertEqual(DiskMath.usedPercent(total: 1000, free: 1000), 0)
        XCTAssertEqual(DiskMath.usedPercent(total: 0, free: 0), 0)
        XCTAssertEqual(DiskMath.usedPercent(total: 1000, free: -5), 100)
        XCTAssertEqual(DiskMath.brush(forUsed: 50), "AccentGreenBrush")
        XCTAssertEqual(DiskMath.brush(forUsed: 75), "AccentOrangeBrush")
        XCTAssertEqual(DiskMath.brush(forUsed: 90), "AccentRedBrush")
        for (bytes, value, unit) in [(Int64(512) * 1024 * 1024 * 1024, 512.0, "GB"), (1_979_120_929_996, 1.8, "TB"),
                                     (740 * 1024 * 1024, 740, "MB"), (500, 500, "B")] as [(Int64, Double, String)] {
            let size = DiskMath.size(bytes)
            XCTAssertEqual(size.value, value)
            XCTAssertEqual(size.unit, unit)
        }
        let drives = [("C:", 60.0), ("D:", 95.0)]
        XCTAssertEqual(DiskMath.pick(drives, name: { $0.0 }, used: { $0.1 }, chosen: nil)?.0, "D:")
        XCTAssertEqual(DiskMath.pick(drives, name: { $0.0 }, used: { $0.1 }, chosen: "c:")?.0, "C:")
        XCTAssertEqual(DiskMath.pick(drives, name: { $0.0 }, used: { $0.1 }, chosen: "E:")?.0, "D:")
    }

    func testTemperatureAndUptime() {
        XCTAssertEqual(TemperatureMath.kelvinToCelsius(320), 46.85, accuracy: 0.01)
        XCTAssertFalse(TemperatureMath.plausible(TemperatureMath.kelvinToCelsius(0)))
        XCTAssert(TemperatureMath.plausible(55))
        XCTAssertEqual(TemperatureMath.brush(forCelsius: 85), "AccentRedBrush")
        XCTAssertEqual(TemperatureMath.toFahrenheit(100), 212, accuracy: 0.001)
        XCTAssertEqual(TemperatureMath.brush(forThermalState: 2), "AccentRedBrush")
        let parts = UptimeMath.parts(TimeInterval(273_906))
        XCTAssertEqual([parts.days, parts.hours, parts.minutes], [3, 4, 5])
        XCTAssert(UptimeMath.isLong(8 * 86_400))
        XCTAssertFalse(UptimeMath.isLong(30 * 3600))
    }

    func testSpeedTest() {
        XCTAssertEqual(SpeedTestMath.mbps(bytes: 10_000_000, seconds: 1), 80, accuracy: 0.001)
        XCTAssertEqual(SpeedTestMath.median([30, 10, 15]), 15)
        XCTAssertEqual(SpeedTestMath.median([10, 15, 30, 5]), 12.5)
        XCTAssertEqual(SpeedTestMath.jitter([10, 20, 10]), 10)
        XCTAssertEqual(SpeedTestMath.jitter([10]), 0)
        XCTAssertEqual(SpeedTestMath.speed([(100_000, 0.1), (10_000_000, 0.8), (25_000_000, 2.0)]), 100, accuracy: 0.001)
        XCTAssertEqual(SpeedTestMath.speed([(100_000, 0.1)]), 8, accuracy: 0.001)
        XCTAssertEqual(SpeedTestMath.speed([]), 0)
        XCTAssertEqual(SpeedTestMath.nextSize(last: 100_000, seconds: 0.01, max: 50_000_000), 800_000)
        XCTAssertEqual(SpeedTestMath.nextSize(last: 100_000, seconds: 0.5, max: 50_000_000), 200_000)
        XCTAssertEqual(SpeedTestMath.nextSize(last: 100_000, seconds: 2, max: 50_000_000), 100_000)
        XCTAssertEqual(SpeedTestMath.nextSize(last: 40_000_000, seconds: 0.1, max: 50_000_000), 50_000_000)
    }

    func testHabits() {
        let today = LocalDay(2026, 12, 12)
        var done: Set<LocalDay> = [today.adding(days: -1), today.adding(days: -2), today.adding(days: -4)]
        XCTAssertEqual(HabitMath.streak(done, today: today), 2)
        done.insert(today)
        XCTAssertEqual(HabitMath.streak(done, today: today), 3)
        XCTAssertEqual(HabitMath.streak([today.adding(days: -3)], today: today), 0)
        XCTAssertEqual(HabitMath.longest(done), 3)
        XCTAssertEqual(HabitMath.gridStart(today: today, weeks: 1), LocalDay(2026, 12, 7))
        XCTAssertEqual(HabitMath.gridStart(today: today, weeks: 2), LocalDay(2026, 11, 30))
        XCTAssertEqual(HabitMath.gridStart(today: today, weeks: 53).weekday, 1)
        for (d, t, level) in [(0, 3, 0), (1, 3, 1), (2, 3, 2), (3, 3, 4), (1, 5, 1), (4, 5, 3), (1, 0, 0)] {
            XCTAssertEqual(HabitMath.level(done: d, total: t), level)
        }
    }

    func testMeetings() {
        let now = at(2026, 12, 12, 10)
        typealias Ev = (name: String, start: Date, end: Date, allDay: Bool)
        let events: [Ev] = [("all day", at(2026, 12, 12), at(2026, 12, 13), true),
                            ("later", now + 7200, now + 10_800, false),
                            ("soon", now + 1200, now + 3000, false),
                            ("over", now - 7200, now - 3600, false)]
        func current(_ list: [Ev]) -> String? {
            MeetingMath.current(list, now: now, start: { $0.start }, end: { $0.end }, allDay: { $0.allDay })?.name
        }
        XCTAssertEqual(current(events), "soon")
        XCTAssertEqual(current(events + [("now", now - 600, now + 1200, false)]), "now")
        XCTAssertNil(current([events[0]]))

        XCTAssertEqual(MeetingMath.progress(start: now, end: now + 3600, now: now + 1800), 0.5, accuracy: 0.001)
        XCTAssertEqual(MeetingMath.progress(start: now, end: now + 3600, now: now - 900), 0.75, accuracy: 0.001)
        XCTAssertEqual(MeetingMath.progress(start: now, end: now + 3600, now: now - 3 * 3600), 0, accuracy: 0.001)
        XCTAssertEqual(MeetingMath.progress(start: now, end: now, now: now), 1, accuracy: 0.001)
    }

    func testLocalDayAndIsoDates() {
        XCTAssertEqual(LocalDay(1970, 1, 1).dayNumber, 0)
        XCTAssertEqual(LocalDay(dayNumber: LocalDay(2028, 2, 29).dayNumber), LocalDay(2028, 2, 29))
        XCTAssertEqual(LocalDay(2026, 12, 12).weekday, 6)
        XCTAssertEqual(DateText.iso("2026-12-12T17:00Z"), at(2026, 12, 12, 17))
        XCTAssertEqual(DateText.iso("2026-12-12T20:00:00+03:00"), at(2026, 12, 12, 17))
        XCTAssertEqual(DateText.iso("2026-12-01"), at(2026, 12, 1))
        XCTAssertNil(DateText.iso("2026-13-01"))
        XCTAssertNil(DateText.iso("yesterday"))
    }
}

final class AirQualityParseTests: XCTestCase {
    // Windows: Air_quality_reads_the_current_values_pollen_and_the_next_hours
    func testReadsCurrentValuesPollenAndNextHours() throws {
        let json = """
            {"current":{"time":"2026-05-10T14:00","european_aqi":34,"us_aqi":61,"pm2_5":9.5,"pm10":17.2,"ozone":88,"nitrogen_dioxide":12.1,
                        "grass_pollen":24.5,"birch_pollen":0.4,"olive_pollen":null},
             "hourly":{"time":["2026-05-10T12:00","2026-05-10T13:00","2026-05-10T14:00","2026-05-10T15:00"],
                       "european_aqi":[30,31,34,null],"us_aqi":[55,58,61,63]}}
            """
        let r = try AirQualityService.parse(Data(json.utf8), now: at(2026, 5, 10, 14))
        XCTAssertEqual(r.european, 34)
        XCTAssertEqual(r.us, 61)
        XCTAssertEqual(r.pm25, 9.5)
        XCTAssertEqual(r.ozone, 88)
        XCTAssertEqual(r.pollen.first { $0.name == "Grass" }?.grains, 24.5)
        XCTAssertNil(r.pollen.first { $0.name == "Olive" })
        // Bir saat oncesinden itibaren; bos deger nil kalir.
        XCTAssertEqual(r.hours.map(\.european), [34, nil])
        XCTAssertEqual(r.hours.count, 2)
    }
}

final class AirQualityEmptyTests: XCTestCase {
    // Windows: An_answer_with_every_value_zero_is_no_reading
    func testEveryValueZeroIsNoReading() throws {
        let zeros = #"{"current":{"european_aqi":0,"us_aqi":0,"pm2_5":0.0,"pm10":0.0,"ozone":0.0,"nitrogen_dioxide":0.0}}"#
        XCTAssertTrue(try AirQualityService.parse(Data(zeros.utf8), now: Date()).isEmpty)
        XCTAssertTrue(try AirQualityService.parse(Data(#"{"current":{}}"#.utf8), now: Date()).isEmpty)
        let clean = #"{"current":{"european_aqi":3,"pm2_5":0.0,"ozone":5.0}}"#
        XCTAssertFalse(try AirQualityService.parse(Data(clean.utf8), now: Date()).isEmpty)
    }
}

final class HolidayNameTests: XCTestCase {
    // Windows: Holiday_names_follow_the_interface_language
    func testNamesFollowTheInterfaceLanguage() {
        let day = PublicHoliday(day: LocalDay(2026, 1, 1), name: "New Year's Day", localName: "Yılbaşı")
        XCTAssertEqual(day.name(country: "TR", uiLanguage: "tr"), "Yılbaşı")
        XCTAssertEqual(day.name(country: "TR", uiLanguage: "en"), "New Year's Day")
        XCTAssertEqual(day.name(country: "TR", uiLanguage: "de"), "New Year's Day")
        XCTAssertEqual(PublicHoliday(day: LocalDay(2026, 7, 14), name: "Bastille Day", localName: "Fête nationale").name(country: "FR", uiLanguage: "en"), "Bastille Day")
        XCTAssertEqual(PublicHoliday(day: LocalDay(2026, 7, 14), name: "", localName: "Fête nationale").name(country: "FR", uiLanguage: "en"), "Fête nationale")
        XCTAssertEqual(PublicHoliday(day: LocalDay(2026, 1, 1), name: "New Year's Day", localName: "Neujahr").name(country: "AT", uiLanguage: "de"), "Neujahr")
    }
}
