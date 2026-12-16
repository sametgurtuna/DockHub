import Foundation

/// Ikon paketleri: uygulama adlariyla adlandirilmis resimlerden olusan bir klasor (ya da onun zip'i olan .dockicons),
/// istege bagli icons.json eslemesiyle. Windows karsiligi: Core/IconPack.cs.
public enum IconPack {
    public static let fileExtension = "dockicons"
    public static let manifestName = "icons.json"

    public static func normalizeKey(_ key: String?) -> String {
        var text = (key ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        for ext in [".exe", ".lnk", ".app", ".url", ".appref-ms"] where text.lowercased().hasSuffix(ext) {
            text.removeLast(ext.count)
            break
        }
        return String(text.lowercased().filter { $0 != " " && $0 != "-" && $0 != "_" })
    }

    public struct Manifest: Sendable, Equatable {
        public let name: String
        public let icons: [String: String]
        public init(name: String, icons: [String: String]) {
            self.name = name
            self.icons = icons
        }
    }

    public static func parseManifest(_ data: Data) -> Manifest {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return Manifest(name: "", icons: [:]) }
        var icons: [String: String] = [:]
        for (key, value) in root["icons"] as? [String: Any] ?? [:] {
            if let file = value as? String, !file.isEmpty { icons[normalizeKey(key)] = file }
        }
        return Manifest(name: root["name"] as? String ?? "", icons: icons)
    }

    public static func resolve(files: [String], manifest: Manifest?, keys: [String?], extensions: [String]) -> String? {
        var byName: [String: String] = [:]
        for f in files where byName[f.lowercased()] == nil { byName[f.lowercased()] = f }
        for raw in keys {
            let key = normalizeKey(raw)
            if key.isEmpty { continue }
            if let mapped = manifest?.icons[key], let real = byName[mapped.lowercased()] { return real }
            for ext in extensions {
                if let match = files.first(where: { f in
                    f.lowercased().hasSuffix(ext.lowercased()) && normalizeKey(String(f.dropLast(ext.count))) == key
                }) { return match }
            }
        }
        return nil
    }

    public static func safeEntryPath(_ entry: String) -> String? {
        let text = entry.replacingOccurrences(of: "\\", with: "/")
        if text.isEmpty || text.hasSuffix("/") || text.hasPrefix("/") || text.contains(":") { return nil }
        let parts = text.split(separator: "/", omittingEmptySubsequences: false).map(String.init)
        if parts.contains(where: { $0.isEmpty || $0 == "." || $0 == ".." }) { return nil }
        return parts.joined(separator: "/")
    }

    public static func folderName(_ name: String) -> String {
        let mapped = String(name.trimmingCharacters(in: .whitespaces).map { c -> Character in
            c.isLetter || c.isNumber || " -_.".contains(c) ? c : "-"
        })
        let clean = mapped.trimmingCharacters(in: CharacterSet(charactersIn: " ."))
        return clean.isEmpty ? "Icon pack" : String(clean.prefix(60))
    }
}
