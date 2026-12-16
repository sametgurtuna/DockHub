import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/SystemHealthTests.cs.
final class SystemHealthTests: XCTestCase {
    private func input(_ cpu: Double, _ memory: Double, _ disk: Double, _ battery: Double?, _ days: Double) -> HealthInput {
        HealthInput(cpuPercent: cpu, memoryPercent: memory, diskPercent: disk, batteryHealth: battery, uptimeDays: days)
    }

    func testQuietComputerScoresFull() {
        let i = input(20, 50, 40, 95, 1)
        XCTAssertEqual(SystemHealth.score(i), 100)
        XCTAssertEqual(SystemHealth.level(100), .good)
        XCTAssertTrue(SystemHealth.issues(i).isEmpty)
    }

    func testEachPartTakesPointsOff() {
        XCTAssertEqual(SystemHealth.score(input(80, 0, 0, nil, 0)), 90)
        XCTAssertEqual(SystemHealth.score(input(100, 0, 0, nil, 0)), 80)
        XCTAssertEqual(SystemHealth.score(input(0, 85, 0, nil, 0)), 85)
        XCTAssertEqual(SystemHealth.score(input(0, 0, 90, nil, 0)), 80)
        XCTAssertEqual(SystemHealth.score(input(0, 0, 100, nil, 0)), 60)
        XCTAssertEqual(SystemHealth.score(input(0, 0, 0, 70, 0)), 85)
        XCTAssertEqual(SystemHealth.score(input(0, 0, 0, nil, 8)), 95)
        XCTAssertEqual(SystemHealth.score(input(0, 0, 0, nil, 20)), 90)
        XCTAssertEqual(SystemHealth.score(input(100, 100, 100, 10, 30)), 0)
    }

    func testLevels() {
        XCTAssertEqual(SystemHealth.level(80), .good)
        XCTAssertEqual(SystemHealth.level(79), .fair)
        XCTAssertEqual(SystemHealth.level(50), .fair)
        XCTAssertEqual(SystemHealth.level(49), .poor)
    }

    func testIssuesComeWorstFirst() {
        let issues = SystemHealth.issues(input(90, 92, 98, 75, 9))
        XCTAssertEqual(issues.map(\.kind), [.diskFull, .memoryFull, .busyProcessor, .wornBattery, .longUptime])
        XCTAssertEqual(issues[0].level, .poor)
        XCTAssertEqual(issues[0].value, 98)
        XCTAssertEqual(issues.last?.value, 9)
    }

    func testProcessorIsAveraged() {
        let now = Date()
        let samples: [(at: Date, value: Double)] = [(now.addingTimeInterval(-90), 100), (now.addingTimeInterval(-30), 20), (now, 40)]
        XCTAssertEqual(SystemHealth.average(samples, now: now, window: 60), 30)
        XCTAssertEqual(SystemHealth.average([], now: now, window: 60), 0)
    }
}
