import XCTest
@testable import DockHubCore

final class UpdateServiceTests: XCTestCase {

    func testCompareVersions() {
        XCTAssertEqual(UpdateService.compareVersions("1.0.0", "0.10.0"), 1)
        XCTAssertEqual(UpdateService.compareVersions("0.10.0", "0.10.0"), 0)
        XCTAssertEqual(UpdateService.compareVersions("0.9.5", "0.10.0"), -1)
        XCTAssertEqual(UpdateService.compareVersions("1.0.1", "1.0.0"), 1)
        XCTAssertEqual(UpdateService.compareVersions("1.0.0", "1.0"), 0)
        XCTAssertEqual(UpdateService.compareVersions("1.0", "1.0.0"), 0)
        XCTAssertEqual(UpdateService.compareVersions("2.0.0", "1.9.9"), 1)
    }

    func testDecodeGitHubRelease() throws {
        let json = """
        {
            "tag_name": "v1.0.0",
            "name": "DockHub 1.0.0",
            "body": "First stable release for Windows and macOS.",
            "html_url": "https://github.com/sametgurtuna/DockHub/releases/tag/v1.0.0",
            "draft": false,
            "prerelease": false,
            "assets": [
                {
                    "name": "DockHub-Setup-1.0.0-x64.exe",
                    "size": 65000000,
                    "browser_download_url": "https://github.com/sametgurtuna/DockHub/releases/download/v1.0.0/DockHub-Setup-1.0.0-x64.exe"
                },
                {
                    "name": "DockHub-1.0.0.dmg",
                    "size": 45000000,
                    "browser_download_url": "https://github.com/sametgurtuna/DockHub/releases/download/v1.0.0/DockHub-1.0.0.dmg"
                }
            ]
        }
        """

        let data = json.data(using: .utf8)!
        let info = try JSONDecoder().decode(GitHubReleaseInfo.self, from: data)

        XCTAssertEqual(info.tagName, "v1.0.0")
        XCTAssertFalse(info.draft)
        XCTAssertEqual(info.assets.count, 2)

        let dmgAsset = info.assets.first { $0.name.lowercased().hasSuffix(".dmg") }
        XCTAssertNotNil(dmgAsset)
        XCTAssertEqual(dmgAsset?.name, "DockHub-1.0.0.dmg")
        XCTAssertEqual(dmgAsset?.size, 45000000)
    }

    func testChecksumFile() {
        let hex = String(repeating: "ab", count: 32)
        XCTAssertEqual(UpdateService.checksum(from: "\(hex)  DockHub-1.5.0.dmg\n"), hex)
        XCTAssertEqual(UpdateService.checksum(from: hex.uppercased()), hex)
        XCTAssertNil(UpdateService.checksum(from: "not a checksum"))
        XCTAssertNil(UpdateService.checksum(from: ""))
    }

    func testMediaNotchIsWrittenOnlyWhenOn() throws {
        var config = AppConfig()
        XCTAssertFalse(String(decoding: try JSONStore.encoder.encode(config), as: UTF8.self).contains("mediaNotch"))
        config.mediaNotch = true
        let data = try JSONStore.encoder.encode(config)
        XCTAssertTrue(String(decoding: data, as: UTF8.self).contains("\"mediaNotch\""))
        XCTAssertTrue(try JSONStore.decoder.decode(AppConfig.self, from: data).mediaNotch)
    }

    func testUpdatesAreCheckedEveryHour() {
        XCTAssertEqual(UpdateService.checkInterval, 3600)
    }

    func testCheckAfterWakingRunsOnlyWhenDue() {
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        XCTAssertTrue(UpdateService.isCheckDue(lastCheck: nil, now: now))
        XCTAssertFalse(UpdateService.isCheckDue(lastCheck: now.addingTimeInterval(-30 * 60), now: now))
        XCTAssertTrue(UpdateService.isCheckDue(lastCheck: now.addingTimeInterval(-60 * 60), now: now))
        XCTAssertTrue(UpdateService.isCheckDue(lastCheck: now.addingTimeInterval(5 * 60), now: now))
    }

    func testNewestForMacNeedsADmg() throws {
        let json = """
        [{"tag_name":"v2.0.0","html_url":"https://x","draft":false,"prerelease":false,"assets":[{"name":"DockHub-Setup-2.0.0-x64.exe","size":1,"browser_download_url":"https://x"}]},
         {"tag_name":"v1.7.0","html_url":"https://x","draft":false,"prerelease":false,"assets":[{"name":"DockHub-1.7.0.dmg","size":1,"browser_download_url":"https://x"}]},
         {"tag_name":"v1.10.0","html_url":"https://x","draft":false,"prerelease":false,"assets":[{"name":"DockHub-1.10.0.dmg","size":1,"browser_download_url":"https://x"}]}]
        """
        let releases = try JSONDecoder().decode([GitHubReleaseInfo].self, from: Data(json.utf8))
        XCTAssertEqual(UpdateService.newestForMac(releases)?.tagName, "v1.10.0")
        XCTAssertNil(UpdateService.newestForMac([releases[0]]))
    }
}
