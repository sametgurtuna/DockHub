import XCTest
@testable import DockHubCore

/// Windows'taki WindowLayoutTests ve SceneTests'in aynisi (ayni sayilar): iki platform ayni yerleri hesaplar.
final class WindowLayoutTests: XCTestCase {
    // 1920x1080 bir ekran, altta 48'lik dock.
    private let work = WindowBox(0, 0, 1920, 1032)

    func testLeftAndRightStepFromAHalfToAThirdToTwoThirds() {
        XCTAssertEqual(WindowBox(0, 0, 960, 1032), WindowLayout.target(.left, work))
        XCTAssertEqual(WindowBox(0, 0, 640, 1032), WindowLayout.target(.left, work, step: 1))
        XCTAssertEqual(WindowBox(0, 0, 1280, 1032), WindowLayout.target(.left, work, step: 2))
        XCTAssertEqual(WindowBox(0, 0, 960, 1032), WindowLayout.target(.left, work, step: 3))
        XCTAssertEqual(WindowBox(960, 0, 960, 1032), WindowLayout.target(.right, work))
        XCTAssertEqual(WindowBox(1280, 0, 640, 1032), WindowLayout.target(.right, work, step: 1))
    }

    func testCornersCoverTheWorkAreaWithoutGaps() {
        let odd = WindowBox(-1921, 10, 1921, 1033)
        let corners = [SnapAction.topLeft, .topRight, .bottomLeft, .bottomRight].map { WindowLayout.target($0, odd) }
        XCTAssertEqual(odd.width * odd.height, corners.reduce(0) { $0 + $1.width * $1.height })
        XCTAssertEqual(corners[0].right, corners[1].x)
        XCTAssertEqual(corners[0].bottom, corners[2].y)
        XCTAssertEqual(odd.right, corners[3].right)
        XCTAssertEqual(odd.bottom, corners[3].bottom)
    }

    func testCenterIsInTheMiddleAndMaximizeIsTheWorkArea() {
        let center = WindowLayout.target(.center, work)
        XCTAssertEqual(1152, center.width)
        XCTAssertEqual(774, center.height)
        XCTAssertEqual(work.width - center.right, center.x)
        XCTAssertEqual(work, WindowLayout.target(.maximize, work))
    }

    func testAnotherDisplayKeepsTheShareOfTheWorkArea() {
        let from = WindowBox(0, 0, 1920, 1080)
        let to = WindowBox(1920, 0, 2560, 1440)
        XCTAssertEqual(WindowBox(1920, 0, 1280, 1440), WindowLayout.moveToWork(WindowBox(0, 0, 960, 1080), from: from, to: to))
        let big = WindowLayout.moveToWork(WindowBox(-50, -50, 4000, 3000), from: from, to: WindowBox(0, 0, 1280, 720))
        XCTAssertTrue(big.x >= 0 && big.y >= 0 && big.right <= 1280 && big.bottom <= 720)
    }

    func testZonesTileTheWorkArea() {
        for (layout, count) in [(ZoneLayout.halves, 2), (.thirds, 3), (.quarters, 4), (.wide, 3)] {
            let zones = WindowLayout.zones(layout, work)
            XCTAssertEqual(count, zones.count)
            XCTAssertEqual(work.width * work.height, zones.reduce(0) { $0 + $1.width * $1.height })
            XCTAssertTrue(zones.allSatisfy { $0.x >= work.x && $0.right <= work.right && $0.y >= work.y && $0.bottom <= work.bottom })
        }
    }

    func testNearAllowsTheRoundingAppsDo() {
        XCTAssertTrue(WindowBox(0, 0, 960, 1032).near(WindowBox(3, 0, 955, 1030)))
        XCTAssertFalse(WindowBox(0, 0, 960, 1032).near(WindowBox(0, 0, 640, 1032)))
    }
}

final class SceneTests: XCTestCase {
    private let work = WindowBox(0, 0, 1920, 1032)

    func testNamedPlacesResolveToTheirPartOfTheScreen() {
        XCTAssertNil(SceneMath.resolve(SceneApp(place: .maximized), work))
        XCTAssertEqual(WindowBox(0, 0, 960, 1032), SceneMath.resolve(SceneApp(place: .leftHalf), work))
        XCTAssertEqual(WindowBox(640, 0, 640, 1032), SceneMath.resolve(SceneApp(place: .middleThird), work))
        XCTAssertEqual(WindowBox(640, 0, 1280, 1032), SceneMath.resolve(SceneApp(place: .rightTwoThirds), work))
        XCTAssertEqual(WindowBox(960, 516, 960, 516), SceneMath.resolve(SceneApp(place: .bottomRight), work))
    }

    func testASavedPlaceScalesWithTheScreenAndStaysOnIt() {
        var app = SceneApp(place: .saved)
        app.x = 0.25; app.y = 0.1; app.width = 0.5; app.height = 0.5
        XCTAssertEqual(WindowBox(480, 103, 960, 516), SceneMath.resolve(app, work))
        XCTAssertEqual(WindowBox(1920 + 640, 144, 1280, 720), SceneMath.resolve(app, WindowBox(1920, 0, 2560, 1440)))
        var wild = SceneApp(place: .saved)
        wild.x = 0.9; wild.y = -1; wild.width = 3; wild.height = 0.5
        let box = SceneMath.resolve(wild, work)!
        XCTAssertTrue(box.x >= 0 && box.y >= 0 && box.right <= work.right && box.bottom <= work.bottom)
    }

    func testCapturingFindsNamedPlacesAndKeepsTheRestAsShares() {
        var half = SceneApp()
        SceneMath.capture(&half, frame: WindowBox(0, 0, 958, 1030), work: work, maximized: false)
        XCTAssertEqual(.leftHalf, half.place)

        var max = SceneApp()
        SceneMath.capture(&max, frame: work, work: work, maximized: true)
        XCTAssertEqual(.maximized, max.place)

        var free = SceneApp()
        SceneMath.capture(&free, frame: WindowBox(300, 200, 700, 500), work: work, maximized: false)
        XCTAssertEqual(.saved, free.place)
        XCTAssertEqual(WindowBox(300, 200, 700, 500), SceneMath.resolve(free, work))
    }

    func testEachAppTakesItsOwnWindowAndMissingOnesAreStarted() {
        let apps = [
            SceneApp(path: "/Applications/Visual Studio Code.app"),
            SceneApp(path: "/Applications/Visual Studio Code.app"),
            SceneApp(path: "/Applications/Spotify.app"),
            SceneApp(path: "/Applications/Slack.app"),
        ]
        let windows: [String?] = ["/applications/visual studio code.app/", nil, "/Applications/Spotify.app", "/Applications/Visual Studio Code.app"]
        XCTAssertEqual([0, 3, 2, -1], SceneMath.assign(apps, windows))
        // Windows'un yazdigi yollar da ayni kurala uyar.
        XCTAssertTrue(SceneMath.samePath(#"C:\Program Files\Code\Code.exe"#, "c:/program files/code/code.exe"))
    }

    func testTheLauncherFindsScenesByName() {
        let scenes = [DesktopScene(name: "Ders (work)"), DesktopScene(name: "Oyun")]
        for (query, count) in [("", 2), ("scene", 2), ("sahne ders", 1), ("Scene: oyun", 1), ("work", 1), ("nothing", 0)] {
            XCTAssertEqual(count, SceneMath.find(scenes, query).count, query)
        }
    }

    func testASceneSurvivesTheConfigFileAndReadsWindowsScenes() throws {
        var scene = DesktopScene(name: "Work", apps: [SceneApp(path: "/Applications/Safari.app", place: .rightHalf, display: "Studio Display")],
                          others: .minimize)
        scene.hotkey = "Ctrl+Alt+1"
        let json = String(decoding: try JSONStore.encoder.encode(scene), as: UTF8.self)
        XCTAssertTrue(json.contains("\"others\":\"Minimize\"") || json.contains("\"others\" : \"Minimize\""), json)
        XCTAssertFalse(json.contains("arguments"))
        let back = try JSONDecoder().decode(DesktopScene.self, from: Data(json.utf8))
        XCTAssertEqual(scene, back)

        // Windows'un yazdigi bir sahne (bilinmeyen alan korunur, kucuk harfli enum da okunur).
        let windows = #"{"id":"ab12cd34","name":"Ders","apps":[{"path":"C:\\a.exe","place":"leftThird","x":0,"y":0,"width":0.5,"height":1,"future":1}],"others":"Close"}"#
        let read = try JSONDecoder().decode(DesktopScene.self, from: Data(windows.utf8))
        XCTAssertEqual(.leftThird, read.apps[0].place)
        XCTAssertEqual(.close, read.others)
        XCTAssertNil(read.widgets)
        XCTAssertTrue(String(decoding: try JSONStore.encoder.encode(read), as: UTF8.self).contains("future"))
    }

    func testEmptyScenesAreNotWritten() throws {
        var config = AppConfig()
        config.scenes = []
        XCTAssertNil(config.scenes)
        let json = String(decoding: try JSONStore.encoder.encode(config), as: UTF8.self)
        XCTAssertFalse(json.contains("\"scenes\""))
    }
}

final class SceneWidgetTests: XCTestCase {
    private func desktop(_ id: String, _ x: Double, _ y: Double, size: String? = "medium") -> DockItem {
        var item = DockItem.widget("clock")
        item.id = id
        item.surface = DockItem.desktopSurface
        item.desktopX = x
        item.desktopY = y
        item.desktopSize = size
        return item
    }

    func testCapturesOnlyPlacedDesktopWidgets() {
        var unplaced = DockItem.widget("clock")
        unplaced.surface = DockItem.desktopSurface
        let captured = SceneMath.captureWidgets([desktop("a", 10, 20), .widget("clock"), unplaced])
        XCTAssertEqual(1, captured.count)
        XCTAssertEqual("a", captured[0].itemId)
        XCTAssertEqual("medium", captured[0].size)
    }

    func testApplyingPutsWidgetsBackAndSkipsRemovedOnes() {
        var items = [desktop("a", 10, 20)]
        var saved = SceneMath.captureWidgets(items)
        items[0].desktopX = 500
        items[0].desktopSize = "large"
        saved.append(SceneWidget(itemId: "gone", x: 1, y: 1))
        XCTAssertTrue(SceneMath.applyWidgets(saved, &items))
        XCTAssertEqual(10, items[0].desktopX)
        XCTAssertEqual("medium", items[0].desktopSize)
        XCTAssertFalse(SceneMath.applyWidgets(saved, &items))
    }
}
