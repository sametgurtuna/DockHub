import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/LauncherTests.cs ve LauncherSourcesTests.cs (ayni ornekler).
final class LauncherTests: XCTestCase {
    func testMathExpressionsAreEvaluated() {
        let cases: [(String, Double)] = [("2+3*4", 14), ("(2+3)*4", 20), ("3,5*2", 7), ("3.5*2", 7), ("2^3^2", 512),
                                         ("200*15%", 30), ("-4+10", 6), ("sqrt(16)+1", 5), ("= 10/4", 2.5), ("6x7", 42)]
        for (input, expected) in cases {
            guard let result = LauncherMath.evaluate(input) else { return XCTFail(input) }
            XCTAssertEqual(result, expected, accuracy: 1e-6, input)
        }
    }

    func testNonCalculationsAreIgnored() {
        for input in ["chrome", "42", "Windows 11", "1/0", "(2+3", ""] {
            XCTAssertNil(LauncherMath.evaluate(input), input)
        }
    }

    func testPrefixBeatsWordStartBeatsContains() {
        let prefix = LauncherMatch.score("Visual Studio Code", query: "vis")
        let word = LauncherMatch.score("Visual Studio Code", query: "stu")
        let inside = LauncherMatch.score("Visual Studio Code", query: "tud")
        let acronym = LauncherMatch.score("Visual Studio Code", query: "vsc")
        XCTAssertTrue(prefix > word && word > inside && inside > acronym && acronym > 0)
        XCTAssertEqual(LauncherMatch.score("Müzik", query: "muz"), 100)
    }

    func testKeywordsAndMisses() {
        XCTAssertEqual(LauncherMatch.score("Sound", keywords: "audio volume", query: "volume"), 45)
        XCTAssertEqual(LauncherMatch.score("Sound", keywords: "audio volume", query: "zzz"), 0)
    }

    func testConvertsInEveryLanguage() {
        let cases: [(String, Double)] = [
            ("10 km to mi", 6.21371), ("10 km in mi", 6.21371), ("10 km kaç mil", 6.21371), ("10 km kaç mil eder?", 6.21371),
            ("10 km in Meilen", 6.21371), ("10 km a millas", 6.21371), ("10km to mi", 6.21371), ("5 in in cm", 12.7),
            ("6 ft to m", 1.8288), ("1 nautical mile in km", 1.852), ("2,5 kg to lb", 5.51156), ("100 g kaç ons", 3.52740),
            ("1 gal to l", 3.78541), ("100 km/h to mph", 62.1371), ("1 GB to MB", 1000), ("1 GiB in MiB", 1024),
            ("100 mbps to MB", 12.5),
        ]
        for (text, expected) in cases {
            guard let result = LauncherUnits.convert(text) else { return XCTFail(text) }
            XCTAssertEqual(result.value, expected, accuracy: 1e-3, text)
        }
    }

    func testConvertsTemperatures() {
        let cases: [(String, Double)] = [("100 c to f", 212), ("32 °F in °C", 0), ("0 celsius in kelvin", 273.15), ("-40 f to c", -40)]
        for (text, expected) in cases {
            XCTAssertEqual(LauncherUnits.convert(text)?.value ?? .nan, expected, accuracy: 1e-6, text)
        }
    }

    func testAnythingElseIsNotAConversion() {
        for text in ["10 km to kg", "10 km to", "km to mi", "10 bananas to mi", "hello world", "", "200*15%"] {
            XCTAssertNil(LauncherUnits.convert(text), text)
        }
    }

    func testResultsHaveSixSignificantDigits() {
        let us = Locale(identifier: "en_US")
        XCTAssertEqual(LauncherUnits.format(6.2137119224, locale: us), "6.21371")
        XCTAssertEqual(LauncherUnits.format(1609.344, locale: us), "1,609.34")
        XCTAssertEqual(LauncherUnits.format(1000, locale: us), "1,000")
        XCTAssertEqual(LauncherUnits.format(0.000125, locale: us), "0.000125")
        XCTAssertEqual(LauncherMath.format(2.5, locale: us), "2.5")
    }

    func testAssistantQuestion() {
        XCTAssertEqual(LauncherAssistant.question("? move the dock left "), "move the dock left")
        XCTAssertEqual(LauncherAssistant.question("?"), "")
        XCTAssertNil(LauncherAssistant.question("safari"))
    }
}
