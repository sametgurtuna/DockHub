import AppKit
import CryptoKit
import Security
import SwiftUI
import DockHubCore
import DockHubPlatform

/// Mac'te Windows gibi kendiliginden guncelleme: acilista, saatte bir ve uykudan uyaninca GitHub'a sorar,
/// yeni surumu centikte ve bildirimde duyurur; Guncelle denince DMG'yi indirir, ozetini dogrular,
/// uygulamayi yerinde degistirir ve yeniden baslatir. Yerinde degistirilemezse (salt okunur
/// konum, App Translocation) indirilen DMG acilir.
@MainActor
public final class Updater: ObservableObject {
    public static let shared = Updater()

    public enum State: Equatable {
        case idle
        case downloading(Double)
        case installing
        case failed(String)
    }

    @Published public private(set) var state: State = .idle
    @Published public private(set) var available: MacRelease?
    public var busy: Bool {
        switch state {
        case .downloading, .installing: true
        default: false
        }
    }
    private var timer: Timer?
    private var config: () -> AppConfig? = { nil }
    private let announcedKey = "DockHubAnnouncedUpdate"

    private init() {}

    public func start(config: @escaping () -> AppConfig?) {
        self.config = config
        // Oz-testlerde (--verify, --test-..., --snapshot-...) sorulmaz.
        guard timer == nil, !CommandLine.arguments.dropFirst().contains(where: { $0.hasPrefix("--") && $0 != "--settings" }) else { return }
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(20))
            _ = await self.check(announce: true)
        }
        timer = Timer.scheduledTimer(withTimeInterval: UpdateService.checkInterval, repeats: true) { _ in
            Task { @MainActor in _ = await Updater.shared.check(announce: true) }
        }
        // Uykudan uyaninca son kontrol bir saatten eskiyse ag gelsin diye biraz bekleyip yeniden sorar.
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { _ in
            Task { @MainActor in
                guard UpdateService.isCheckDue(lastCheck: Updater.shared.lastCheck, now: Date()) else { return }
                try? await Task.sleep(for: .seconds(30))
                _ = await Updater.shared.check(announce: true)
            }
        }
    }

    private var lastCheck: Date?

    /// Yeni surum varsa dondurur. `announce`: ayar aciksa ve bu surum daha once duyurulmadiysa haber verir.
    @discardableResult
    public func check(announce: Bool) async -> MacRelease? {
        if announce, config()?.checkForUpdates == false { return nil }
        lastCheck = Date()
        guard let release = try? await UpdateService.shared.checkLatestRelease(),
              UpdateService.compareVersions(release.version, UpdateService.currentVersion) > 0 else { return nil }
        available = release
        if announce, UserDefaults.standard.string(forKey: announcedKey) != release.version {
            UserDefaults.standard.set(release.version, forKey: announcedKey)
            NotchCenter.shared.show(NotchAlert(symbol: "arrow.down.circle.fill", title: L.t("DockHub {0} is out", release.version),
                                               detail: L.t("Install it now; DockHub restarts in a few seconds."),
                                               tint: .accentColor, duration: 14, actionTitle: L.t("Update"),
                                               action: { Updater.shared.install(release) }))
            Notifier.gonder(baslik: L.t("DockHub {0} is out", release.version), metin: L.t("Open DockHub's settings, About, to update."))
        }
        return release
    }

    public func install(_ release: MacRelease) {
        guard let dmgUrl = release.dmgUrl else {
            NSWorkspace.shared.open(release.pageUrl)
            return
        }
        if busy { return }
        state = .downloading(0)
        Task { @MainActor in
            do {
                let dmg = try await download(dmgUrl, size: release.dmgSize)
                if let sumUrl = release.checksumUrl {
                    let (data, _) = try await URLSession.shared.data(from: sumUrl)
                    if let expected = UpdateService.checksum(from: String(decoding: data, as: UTF8.self)) {
                        let actual = try SHA256.hash(data: Data(contentsOf: dmg)).map { String(format: "%02x", $0) }.joined()
                        guard actual == expected else { throw UpdateError.checksum }
                    }
                }
                state = .installing
                if try !replaceInPlace(dmg) {
                    // Yerinde olmuyor: DMG'yi ac, kullanici surukleyip birakir.
                    state = .idle
                    NSWorkspace.shared.open(dmg)
                }
            } catch UpdateError.signature {
                Log.info("Guncelleme baska bir sertifikayla imzali, kurulmadi")
                state = .failed(UpdateError.signature.localizedDescription)
                NotchCenter.shared.show(NotchAlert(symbol: "exclamationmark.triangle.fill", title: L.t("The update didn't finish"),
                                                   detail: UpdateError.signature.localizedDescription, tint: .orange,
                                                   duration: 14, actionTitle: L.t("Open the download page"),
                                                   action: { NSWorkspace.shared.open(release.pageUrl) }))
            } catch {
                Log.error("Guncelleme basarisiz", error)
                state = .failed(error.localizedDescription)
                NotchCenter.shared.show(NotchAlert(symbol: "exclamationmark.triangle.fill", title: L.t("The update didn't finish"),
                                                   detail: error.localizedDescription, tint: .orange))
            }
        }
    }

    enum UpdateError: LocalizedError {
        case checksum, download, signature
        var errorDescription: String? {
            switch self {
            case .checksum: L.t("The download is damaged. Try again.")
            case .download: L.t("The download failed.")
            case .signature: L.t("This version isn't signed the way your DockHub is, so it wasn't installed. Download it from the release page.")
            }
        }
    }

    private func download(_ url: URL, size: Int64) async throws -> URL {
        let (temp, response) = try await URLSession.shared.download(from: url)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw UpdateError.download }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("DockHubUpdate", isDirectory: true)
        try? FileManager.default.removeItem(at: folder)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appendingPathComponent("DockHub.dmg")
        try FileManager.default.moveItem(at: temp, to: file)
        return file
    }

    /// DMG'yi baglar, icindeki DockHub.app'i calisan uygulamanin yerine koyan kucuk bir betik baslatir ve cikar.
    private func replaceInPlace(_ dmg: URL) throws -> Bool {
        let app = Bundle.main.bundleURL
        let parent = app.deletingLastPathComponent()
        guard app.pathExtension == "app", !app.path.contains("/AppTranslocation/"), !app.path.hasPrefix("/Volumes/"),
              FileManager.default.isWritableFile(atPath: parent.path) else { return false }
        let mount = dmg.deletingLastPathComponent().appendingPathComponent("mount", isDirectory: true)
        let attach = Process()
        attach.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
        attach.arguments = ["attach", dmg.path, "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount.path]
        do {
            try attach.run()
            attach.waitUntilExit()
        } catch { return false }
        guard attach.terminationStatus == 0,
              let name = try? FileManager.default.contentsOfDirectory(atPath: mount.path).first(where: { $0.hasSuffix(".app") }) else { return false }
        let source = mount.appendingPathComponent(name)
        guard Self.signedLikeThisApp(source) else {
            let detach = Process()
            detach.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            detach.arguments = ["detach", mount.path, "-quiet"]
            try? detach.run()
            throw UpdateError.signature
        }
        let pid = ProcessInfo.processInfo.processIdentifier
        func q(_ s: String) -> String { "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'" }
        let script = """
        while kill -0 \(pid) 2>/dev/null; do sleep 0.3; done
        rm -rf \(q(app.path)).old
        mv \(q(app.path)) \(q(app.path)).old && /usr/bin/ditto \(q(source.path)) \(q(app.path)) || mv \(q(app.path)).old \(q(app.path))
        rm -rf \(q(app.path)).old
        /usr/bin/xattr -dr com.apple.quarantine \(q(app.path)) 2>/dev/null
        /usr/bin/hdiutil detach \(q(mount.path)) -quiet
        /usr/bin/open \(q(app.path))
        """
        let runner = Process()
        runner.executableURL = URL(fileURLWithPath: "/bin/sh")
        runner.arguments = ["-c", script]
        do { try runner.run() } catch { return false }
        Log.info("Guncelleme kuruluyor, DockHub yeniden baslayacak")
        NSApp.terminate(nil)
        return true
    }

    /// Yeni uygulama bu uygulamayla ayni sertifikayla mi imzali (1.7). macOS Erisilebilirlik iznini imzaya bagladigi
    /// icin baska bir imza izni sessizce dusururdu; o zaman kurulmaz. Calisan uygulama ad-hoc imzaliysa (1.6 ve
    /// oncesi) tutulacak bir sertifika yoktur: yeni uygulamanin imzasinin gecerli olmasi yeter.
    nonisolated static func signedLikeThisApp(_ app: URL) -> Bool {
        var newCode: SecStaticCode?
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &newCode) == errSecSuccess, let newCode else { return false }
        let all = SecCSFlags(rawValue: UInt32(kSecCSCheckAllArchitectures))
        var code: SecCode?
        var current: SecStaticCode?
        var info: CFDictionary?
        guard SecCodeCopySelf([], &code) == errSecSuccess, let code,
              SecCodeCopyStaticCode(code, [], &current) == errSecSuccess, let current,
              SecCodeCopySigningInformation(current, SecCSFlags(rawValue: UInt32(kSecCSSigningInformation)), &info) == errSecSuccess,
              let details = info as? [String: Any] else {
            return SecStaticCodeCheckValidity(newCode, all, nil) == errSecSuccess
        }
        let flags = (details[kSecCodeInfoFlags as String] as? NSNumber)?.uint32Value ?? 0
        let certificates = details[kSecCodeInfoCertificates as String] as? [Any] ?? []
        var requirement: SecRequirement?
        if flags & SecCodeSignatureFlags.adhoc.rawValue != 0 || certificates.isEmpty
            || SecCodeCopyDesignatedRequirement(current, [], &requirement) != errSecSuccess {
            return SecStaticCodeCheckValidity(newCode, all, nil) == errSecSuccess
        }
        return SecStaticCodeCheckValidity(newCode, all, requirement) == errSecSuccess
    }
}
