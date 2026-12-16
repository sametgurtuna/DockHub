import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/IconPackTests.cs.
final class IconPackTests: XCTestCase {
    let files = ["chrome.png", "Visual Studio Code.ico", "browser.png", "com.apple.Safari.png", "notes.icns", "icons.json"]

    func testKeysAreNormalized() {
        XCTAssertEqual(IconPack.normalizeKey("Google Chrome.lnk"), "googlechrome")
        XCTAssertEqual(IconPack.normalizeKey("chrome.exe"), "chrome")
        XCTAssertEqual(IconPack.normalizeKey("com.google.Chrome"), "com.google.chrome")
        XCTAssertEqual(IconPack.normalizeKey("  Visual_Studio-Code.app "), "visualstudiocode")
        XCTAssertEqual(IconPack.normalizeKey(nil), "")
    }

    func testFilesMatchByNameAndExtensionOrder() {
        let windows = [".png", ".ico"]
        XCTAssertEqual(IconPack.resolve(files: files, manifest: nil, keys: ["chrome.exe"], extensions: windows), "chrome.png")
        XCTAssertEqual(IconPack.resolve(files: files, manifest: nil, keys: ["Code.exe", "Visual Studio Code"], extensions: windows), "Visual Studio Code.ico")
        XCTAssertNil(IconPack.resolve(files: files, manifest: nil, keys: ["notes"], extensions: windows))
        XCTAssertEqual(IconPack.resolve(files: files, manifest: nil, keys: ["Notes"], extensions: [".png", ".icns"]), "notes.icns")
        XCTAssertEqual(IconPack.resolve(files: files, manifest: nil, keys: ["com.apple.safari"], extensions: [".png", ".icns"]), "com.apple.Safari.png")
        XCTAssertNil(IconPack.resolve(files: files, manifest: nil, keys: [nil, ""], extensions: windows))
    }

    func testTheManifestMapsOtherNames() {
        let manifest = IconPack.parseManifest(Data(#"{"name":"Pastel","icons":{"msedge.exe":"browser.png","Firefox":"missing.png"}}"#.utf8))
        XCTAssertEqual(manifest.name, "Pastel")
        XCTAssertEqual(IconPack.resolve(files: files, manifest: manifest, keys: ["msedge"], extensions: [".png"]), "browser.png")
        XCTAssertNil(IconPack.resolve(files: files, manifest: manifest, keys: ["firefox"], extensions: [".png"]))
        XCTAssertTrue(IconPack.parseManifest(Data("not json".utf8)).icons.isEmpty)
        XCTAssertEqual(IconPack.parseManifest(Data("[]".utf8)).name, "")
    }

    func testEntriesStayInsideThePack() {
        XCTAssertEqual(IconPack.safeEntryPath("chrome.png"), "chrome.png")
        XCTAssertEqual(IconPack.safeEntryPath("pack\\apps\\code.png"), "pack/apps/code.png")
        for bad in ["../evil.png", "a/../../evil.png", "/etc/passwd", "C:/Windows/x.png", "folder/", "a//b.png"] {
            XCTAssertNil(IconPack.safeEntryPath(bad), bad)
        }
    }

    func testFolderNamesAreSafe() {
        XCTAssertEqual(IconPack.folderName("Pastel"), "Pastel")
        XCTAssertEqual(IconPack.folderName("My/Pack:2"), "My-Pack-2")
        XCTAssertEqual(IconPack.folderName("  ...  "), "Icon pack")
    }
}
