import Foundation

/// GitHub Releases varlik modeli.
public struct ReleaseAsset: Codable, Sendable {
    public let name: String
    public let size: Int64
    public let browserDownloadUrl: String

    enum CodingKeys: String, CodingKey {
        case name
        case size
        case browserDownloadUrl = "browser_download_url"
    }
}

/// GitHub Releases API yanit modeli.
public struct GitHubReleaseInfo: Codable, Sendable {
    public let tagName: String
    public let name: String?
    public let body: String?
    public let htmlUrl: String
    public let draft: Bool
    public let prerelease: Bool
    public let assets: [ReleaseAsset]

    enum CodingKeys: String, CodingKey {
        case tagName = "tag_name"
        case name
        case body
        case htmlUrl = "html_url"
        case draft
        case prerelease
        case assets
    }
}

/// DockHub macOS surum bilgisi.
public struct MacRelease: Sendable {
    public let version: String
    public let tagName: String
    public let name: String
    public let notes: String
    public let pageUrl: URL
    public let dmgUrl: URL?
    public let dmgSize: Int64
    /// DMG'nin yanindaki .sha256 dosyasi (varsa indirme dogrulanir).
    public let checksumUrl: URL?

    public var hasDmg: Bool { dmgUrl != nil }

    public init(version: String, tagName: String, name: String, notes: String, pageUrl: URL, dmgUrl: URL?, dmgSize: Int64, checksumUrl: URL? = nil) {
        self.version = version
        self.tagName = tagName
        self.name = name
        self.notes = notes
        self.pageUrl = pageUrl
        self.dmgUrl = dmgUrl
        self.dmgSize = dmgSize
        self.checksumUrl = checksumUrl
    }
}

/// GitHub uzerinden macOS guncellemelerini denetler.
/// Windows karsiligi: Services/UpdateService.cs
public final class UpdateService: @unchecked Sendable {
    public static let shared = UpdateService()

    public static let latestReleaseURL = URL(string: "https://api.github.com/repos/sametgurtuna/DockHub/releases/latest")!

    public static var currentVersion: String {
        let b = Bundle.main
        return b.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.10.0"
    }

    public init() {}

    /// Son surumlerin listesi: 2.0 yalniz Windows icin, "latest" ucunun gosterdigi surumde DMG olmayabilir.
    public static let recentReleasesURL = URL(string: "https://api.github.com/repos/sametgurtuna/DockHub/releases?per_page=20")!

    /// DMG'si olan en yeni kararli surum; Mac'e kurulamayan surumler onerilmez.
    public static func newestForMac(_ releases: [GitHubReleaseInfo]) -> GitHubReleaseInfo? {
        releases
            .filter { r in !r.draft && !r.prerelease && r.assets.contains { $0.name.lowercased().hasSuffix(".dmg") } }
            .max { compareVersions(number($0.tagName), number($1.tagName)) < 0 }
    }

    private static func number(_ tag: String) -> String { tag.hasPrefix("v") ? String(tag.dropFirst()) : tag }

    /// GitHub'dan Mac icin en son yayinlanan surumu sorgular.
    public func checkLatestRelease() async throws -> MacRelease? {
        var req = URLRequest(url: Self.recentReleasesURL)
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        req.setValue("DockHub-macOS", forHTTPHeaderField: "User-Agent")
        req.timeoutInterval = 15

        let (data, response) = try await URLSession.shared.data(for: req)
        guard let http = response as? HTTPURLResponse, http.statusCode == 200 else {
            return nil
        }

        guard let release = Self.newestForMac(try JSONDecoder().decode([GitHubReleaseInfo].self, from: data)) else { return nil }

        let version = Self.number(release.tagName)
        let dmgAsset = release.assets.first { $0.name.lowercased().hasSuffix(".dmg") }
        let sumAsset = release.assets.first { $0.name.lowercased().hasSuffix(".dmg.sha256") }

        let macRelease = MacRelease(
            version: version,
            tagName: release.tagName,
            name: release.name ?? release.tagName,
            notes: release.body ?? "",
            pageUrl: URL(string: release.htmlUrl) ?? Self.latestReleaseURL,
            dmgUrl: dmgAsset.flatMap { URL(string: $0.browserDownloadUrl) },
            dmgSize: dmgAsset?.size ?? 0,
            checksumUrl: sumAsset.flatMap { URL(string: $0.browserDownloadUrl) }
        )

        return macRelease
    }

    /// .sha256 dosyasindaki ozet ("<hex>  <ad>" ya da yalniz hex); bulunamazsa nil.
    /// Saatte bir: GitHub kimliksiz istekte adres basina saatte 60 istek veriyor.
    public static let checkInterval: TimeInterval = 3600

    /// Hic kontrol yapilmadiysa ya da sonuncusu `interval`dan eskiyse (veya saat geri alindiysa) kontrol zamani gelmistir.
    public static func isCheckDue(lastCheck: Date?, now: Date, interval: TimeInterval = checkInterval) -> Bool {
        guard let lastCheck else { return true }
        return lastCheck > now || now.timeIntervalSince(lastCheck) >= interval
    }

    public static func checksum(from text: String) -> String? {
        let first = text.split(whereSeparator: { $0 == " " || $0 == "\t" || $0 == "\n" || $0 == "\r" }).first.map(String.init) ?? ""
        let hex = first.lowercased()
        return hex.count == 64 && hex.allSatisfy({ $0.isHexDigit }) ? hex : nil
    }

    /// Iki surum numarasini karsilastirir (orn. "1.0.0" vs "0.10.0").
    /// v1 > v2 ise pozitif, esitse 0, v1 < v2 ise negatif.
    public static func compareVersions(_ v1: String, _ v2: String) -> Int {
        let p1 = v1.split(separator: ".").compactMap { Int($0) }
        let p2 = v2.split(separator: ".").compactMap { Int($0) }
        let count = max(p1.count, p2.count)
        for i in 0..<count {
            let n1 = i < p1.count ? p1[i] : 0
            let n2 = i < p2.count ? p2[i] : 0
            if n1 != n2 { return n1 < n2 ? -1 : 1 }
        }
        return 0
    }
}
