import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/DesktopCellsTests.cs, StackRulesTests.cs ve SmallPolishTests.cs
/// icindeki DesktopLayoutTests (ayni ornekler).
final class DesktopLayoutTests: XCTestCase {
    func testSizesFollowTheCellGrid() {
        let cases: [(DesktopSize, Double, Double)] = [(.small, 160, 160), (.medium, 336, 160), (.large, 336, 336)]
        for (size, width, height) in cases {
            let (w, h) = DesktopCells.size(of: size)
            XCTAssertEqual(w, width)
            XCTAssertEqual(h, height)
            XCTAssertEqual(w.truncatingRemainder(dividingBy: DesktopLayout.grid), 0)
            XCTAssertEqual(h.truncatingRemainder(dividingBy: DesktopLayout.grid), 0)
        }
        XCTAssertTrue(DesktopCells.size(of: .natural).width.isNaN)
    }

    func testStoredSizesParseAndRoundTrip() {
        let cases: [(String?, DesktopSize)] = [(nil, .natural), ("small", .small), ("Medium", .medium), ("large", .large), ("huge", .natural)]
        for (stored, expected) in cases { XCTAssertEqual(DesktopCells.parse(stored), expected, stored ?? "nil") }
        XCTAssertNil(DesktopCells.format(.natural))
        for size in [DesktopSize.small, .medium, .large] { XCTAssertEqual(DesktopCells.parse(DesktopCells.format(size)), size) }
    }

    func testFitScalesUpToTheLimit() {
        XCTAssertEqual(DesktopCells.fit(contentWidth: 200, contentHeight: 46, areaWidth: 336, areaHeight: 160), 336.0 / 200, accuracy: 0.001)
        XCTAssertEqual(DesktopCells.fit(contentWidth: 40, contentHeight: 20, areaWidth: 336, areaHeight: 160), DesktopCells.maxScale)
        XCTAssertEqual(DesktopCells.fit(contentWidth: 672, contentHeight: 100, areaWidth: 336, areaHeight: 160), 0.5, accuracy: 0.001)
    }

    func testCornerDragPicksTheNearestSize() {
        let cases: [(Double, Double, Bool, DesktopSize)] = [(150, 170, true, .small), (330, 150, true, .medium), (340, 330, true, .large),
                                                            (340, 330, false, .medium), (20, 20, true, .small)]
        for (w, h, large, expected) in cases {
            XCTAssertEqual(DesktopCells.nearest(width: w, height: h, largeOffered: large), expected, "\(w)x\(h)")
        }
    }

    func testNearestFree() {
        XCTAssertTrue(DesktopLayout.nearestFree(x: 400, y: 200, width: 160, height: 160, areaWidth: 1600, areaHeight: 900,
                                                taken: [DesktopRect(0, 0, 80, 90)]) == (400, 200))
        let moved = DesktopLayout.nearestFree(x: 16, y: 16, width: 160, height: 160, areaWidth: 1600, areaHeight: 900,
                                              taken: [DesktopRect(0, 0, 80, 90), DesktopRect(0, 90, 80, 90)])
        XCTAssertTrue(moved.x >= 80 || moved.y >= 180)
        XCTAssertLessThanOrEqual(moved.x, 96)
        XCTAssertTrue(DesktopLayout.nearestFree(x: 32, y: 32, width: 160, height: 160, areaWidth: 200, areaHeight: 200,
                                                taken: [DesktopRect(0, 0, 200, 200)]) == (32, 32))
    }

    private let one = [DesktopRect(100, 100, 200, 100)]

    func testACardLinesUpWithANearEdge() {
        let a = DesktopLayout.align(x: 104, y: 400, width: 160, height: 80, areaWidth: 1600, areaHeight: 900, others: one)
        XCTAssertEqual(a, DesktopAlignment(x: 100, y: 400, guideX: 100, guideY: nil))
    }

    func testACardLinesUpItsRightEdgeAndItsMiddle() {
        XCTAssertEqual(DesktopLayout.align(x: 95, y: 600, width: 200, height: 80, areaWidth: 1600, areaHeight: 900, others: one).x, 100)
        let middle = DesktopLayout.align(x: 698, y: 600, width: 200, height: 80, areaWidth: 1600, areaHeight: 900, others: [])
        XCTAssertEqual(middle.x, 700)
        XCTAssertEqual(middle.guideX, 800)
    }

    func testNothingLinesUpOutOfReach() {
        XCTAssertEqual(DesktopLayout.align(x: 130, y: 260, width: 160, height: 80, areaWidth: 1600, areaHeight: 900, others: one),
                       DesktopAlignment(x: 130, y: 260, guideX: nil, guideY: nil))
    }

    func testArrowKeysMoveOneOrTen() {
        XCTAssertTrue(DesktopLayout.nudge(x: 50, y: 40, dx: 1, dy: 0, large: false, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (51, 40))
        XCTAssertTrue(DesktopLayout.nudge(x: 50, y: 40, dx: 0, dy: -1, large: true, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (50, 30))
        XCTAssertTrue(DesktopLayout.nudge(x: 5, y: 40, dx: -1, dy: 0, large: true, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (0, 40))
    }

    func testPositionsAreFreeAndStayInside() {
        XCTAssertTrue(DesktopLayout.clamp(x: 37, y: 41, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (37, 41))
        XCTAssertTrue(DesktopLayout.clamp(x: 990, y: 790, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (900, 700))
        XCTAssertTrue(DesktopLayout.clamp(x: -50, y: -50, width: 100, height: 100, areaWidth: 1000, areaHeight: 800) == (0, 0))
    }

    func testNewWidgetsLineUpFromTheTopRight() {
        let first = DesktopLayout.firstFree(width: 200, height: 100, areaWidth: 1600, areaHeight: 900, taken: [])
        XCTAssertTrue(first == (1376, 24))
        let second = DesktopLayout.firstFree(width: 200, height: 100, areaWidth: 1600, areaHeight: 900,
                                             taken: [DesktopRect(first.x, first.y, 200, 100)])
        XCTAssertEqual(second.x, first.x)
        XCTAssertGreaterThanOrEqual(second.y, first.y + 100 + DesktopLayout.grid / 2)
    }

    // MARK: - Yiginlar

    private func date(_ day: Int, _ hour: Int, _ minute: Int = 0) -> Date {
        Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour, minute: minute))!
    }

    func testCalendarLeadsOnAWorkdayMorning() {
        let morning = date(14, 8, 30), evening = date(14, 21)
        XCTAssertGreaterThan(StackRules.timeScore("calendar", morning), StackRules.timeScore("sky", morning))
        XCTAssertGreaterThan(StackRules.timeScore("sky", evening), StackRules.timeScore("calendar", evening))
        let saturday = date(13, 8, 30)
        XCTAssertLessThan(StackRules.timeScore("calendar", saturday), StackRules.timeScore("weather", saturday))
    }

    func testPickFront() {
        let morning = date(14, 8, 30)
        XCTAssertEqual(StackRules.pickFront([10, 20, 60], current: 0, now: morning, turnedByHand: nil), 2)
        XCTAssertEqual(StackRules.pickFront([30, 35], current: 0, now: morning, turnedByHand: nil), 0)
        XCTAssertEqual(StackRules.pickFront([10, 90], current: 0, now: morning, turnedByHand: morning.addingTimeInterval(-20 * 60)), 0)
        XCTAssertEqual(StackRules.pickFront([10, 90], current: 0, now: morning, turnedByHand: morning.addingTimeInterval(-61 * 60)), 1)
        XCTAssertEqual(StackRules.pickFront([10, 50], current: 7, now: morning, turnedByHand: nil), 1)
    }

    func testTurnWrapsAround() {
        XCTAssertEqual(StackRules.turn(0, count: 3, direction: 1), 1)
        XCTAssertEqual(StackRules.turn(2, count: 3, direction: 1), 0)
        XCTAssertEqual(StackRules.turn(0, count: 3, direction: -1), 2)
        XCTAssertEqual(StackRules.turn(0, count: 0, direction: 1), 0)
    }

    // MARK: - Ayar dosyasi

    func testDesktopFieldsReadAndWriteLikeWindows() throws {
        let json = #"{"id":"a1","kind":"Widget","widget":"weather","surface":"desktop","display":"Built-in Retina Display","desktopX":120.5,"desktopY":64,"desktopSize":"medium","stackId":"s1","stackFront":true,"stackSmart":true}"#
        let item = try JSONDecoder().decode(DockItem.self, from: Data(json.utf8))
        XCTAssertTrue(item.isOnDesktop)
        XCTAssertEqual(item.desktopX, 120.5)
        XCTAssertEqual(item.desktopY, 64)
        XCTAssertEqual(DesktopCells.parse(item.desktopSize), .medium)
        XCTAssertEqual(item.stackId, "s1")
        XCTAssertTrue(item.stackFront && item.stackSmart)
        XCTAssertTrue(item.extras.isEmpty)
        let again = try JSONDecoder().decode(DockItem.self, from: JSONEncoder().encode(item))
        XCTAssertEqual(again, item)

        let plain = try JSONSerialization.jsonObject(with: JSONEncoder().encode(DockItem.widget("clock"))) as? [String: Any]
        for key in ["desktopX", "desktopY", "desktopSize", "stackId", "stackFront", "stackSmart"] { XCTAssertNil(plain?[key], key) }
    }

    // MARK: - Yigin islemleri (Windows: DesktopStacks)

    private func desktop(_ id: String, _ widget: String, x: Double? = 100, y: Double? = 100) -> DockItem {
        var item = DockItem.widget(widget)
        item.id = id
        item.surface = DockItem.desktopSurface
        item.desktopX = x
        item.desktopY = y
        return item
    }

    func testJoiningSharesTheCardWithTheNewOneInFront() {
        var items = [desktop("a", "weather"), desktop("b", "calendar", x: 500, y: 300), DockItem.widget("clock")]
        DesktopStacks.join(&items, item: "b", target: "a")
        XCTAssertNotNil(items[0].stackId)
        XCTAssertEqual(items[0].stackId, items[1].stackId)
        XCTAssertTrue(items[1].stackFront)
        XCTAssertFalse(items[0].stackFront)
        XCTAssertEqual(items[1].desktopX, 100)
        XCTAssertEqual(DesktopCells.parse(items[0].desktopSize), .medium)
        XCTAssertEqual(DesktopStacks.cards(items).count, 1)
        XCTAssertEqual(DesktopStacks.cards(items).first?.members.count, 2)
    }

    func testLeavingAStackOfTwoEndsTheStack() {
        var items = [desktop("a", "weather"), desktop("b", "calendar"), desktop("c", "news")]
        DesktopStacks.join(&items, item: "b", target: "a")
        DesktopStacks.join(&items, item: "c", target: "a")
        DesktopStacks.setSmart(&items, items[0].stackId!, true)
        XCTAssertTrue(items.allSatisfy(\.stackSmart))
        DesktopStacks.leave(&items, "c")
        XCTAssertNil(items[2].stackId)
        XCTAssertNil(items[2].desktopX)
        XCTAssertTrue(items[0].stackFront || items[1].stackFront)
        DesktopStacks.leave(&items, "b")
        XCTAssertTrue(items.allSatisfy { $0.stackId == nil && !$0.stackFront && !$0.stackSmart })
        XCTAssertEqual(DesktopStacks.cards(items).count, 3)
    }

    func testMovingBetweenTheDockAndTheDesktop() {
        var items = [DockItem.widget("clock")]
        items[0].pinnedEnd = true
        let id = items[0].id
        DesktopStacks.toDesktop(&items, id, display: "Studio Display")
        XCTAssertTrue(items[0].isOnDesktop)
        XCTAssertFalse(items[0].pinnedEnd)
        XCTAssertEqual(items[0].display, "Studio Display")
        XCTAssertEqual(DesktopCells.parse(items[0].desktopSize), .medium)
        DesktopStacks.toDock(&items, id)
        XCTAssertFalse(items[0].isOnDesktop)
        XCTAssertNil(items[0].display)
        XCTAssertEqual(DesktopCells.parse(items[0].desktopSize), .medium)
    }

    func testMovingADesktopWidgetDoesNotRebuildTheDock() {
        var config = AppConfig()
        config.items = [DockItem.app("/Applications/Safari.app"), desktop("a", "weather")]
        let before = config.layoutSignature()
        config.items[1].desktopX = 640
        XCTAssertEqual(config.layoutSignature(), before)
        config.items[1].surface = nil
        XCTAssertNotEqual(config.layoutSignature(), before)
    }

    func testMovingToTheMenuBarLeavesTheStackAndTheDesktop() {
        var items = [desktop("a", "weather"), desktop("b", "clock")]
        DesktopStacks.join(&items, item: "b", target: "a")
        DesktopStacks.toMenuBar(&items, "b")
        XCTAssertTrue(items[1].isOnMenuBar)
        XCTAssertFalse(items[1].isOnDesktop)
        XCTAssertNil(items[1].stackId)
        XCTAssertNil(items[1].desktopX)
        XCTAssertEqual(items[1].surface, "bar", "Windows'un ust cubugu ile ayni deger")
        DesktopStacks.toDock(&items, "b")
        XCTAssertFalse(items[1].isOnMenuBar)
        // Uygulamalar menu cubuguna gitmez.
        var apps = [DockItem.app("/Applications/Safari.app")]
        DesktopStacks.toMenuBar(&apps, apps[0].id)
        XCTAssertNil(apps[0].surface)
    }
}
