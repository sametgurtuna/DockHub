import AppKit
import AVFoundation
import SwiftUI
import DockHubCore
import DockHubPlatform

@MainActor
extension AppConfig {
    /// Animasyonlar azaltilmis mi: ayar ya da (Sistem'de) macOS'un "Hareketi azalt"i.
    var reducesMotion: Bool {
        switch motion {
        case .full: false
        case .reduced, .off: true
        case .system: NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        }
    }

    /// Kullanilan buyume (0 kapali). Windows karsiligi: DockWindow.UpdateMagnifier.
    var magnificationAmount: Double { DockMagnification.effective(magnification, reducedMotion: reducesMotion) }
}

/// Dock'un kisa sesleri (DockSoundSynth): yalniz Ayarlar › Gorunum › Dock sesleri aciksa, ayni anda bir tane.
/// Windows karsiligi: Services/DockSounds.cs.
@MainActor
enum DockSoundPlayer {
    private static var cache: [DockSound: Data] = [:]
    private static var player: AVAudioPlayer?
    private static var lastPlayed = Date.distantPast
    /// En son kurulan dock'un ayarlari (panellerin acilis sesi icin).
    static var config: AppConfig?

    static func play(_ sound: DockSound, config: AppConfig) {
        guard config.dockSounds else { return }
        // Bir kerede eklenen birkac oge tek ses.
        guard Date().timeIntervalSince(lastPlayed) > 0.12 else { return }
        lastPlayed = Date()
        preview(sound)
    }

    /// Ayardan bagimsiz calar (ayarlar sayfasindaki Dinle).
    static func preview(_ sound: DockSound) {
        let data = cache[sound] ?? DockSoundSynth.wav(sound)
        cache[sound] = data
        do {
            let p = try AVAudioPlayer(data: data)
            p.play()
            player = p
        } catch {
            Log.error("Dock sesi calinamadi", error)
        }
    }
}

/// Ikon paketi: uygulama adlariyla adlandirilmis resimler. Windows karsiligi: Services/IconPackService.cs.
@MainActor
enum IconPackStore {
    static let extensions = [".png", ".icns", ".jpg", ".jpeg", ".tiff"]
    private static var folder = ""
    private static var files: [String] = []
    private static var manifest: IconPack.Manifest?
    private static var images: [String: NSImage] = [:]

    static var packsDir: URL { AppPaths.dataDir.appendingPathComponent("iconpacks", isDirectory: true) }

    private static func load(_ path: String) {
        guard path != folder else { return }
        folder = path
        images = [:]
        manifest = nil
        files = path.isEmpty ? [] : ((try? FileManager.default.contentsOfDirectory(atPath: path)) ?? [])
        if let data = FileManager.default.contents(atPath: (path as NSString).appendingPathComponent(IconPack.manifestName)) {
            manifest = IconPack.parseManifest(data)
        }
    }

    static func count(_ path: String) -> Int {
        load(path)
        return files.filter { f in extensions.contains { f.lowercased().hasSuffix($0) } }.count
    }

    static func name(_ path: String) -> String {
        if let data = FileManager.default.contents(atPath: (path as NSString).appendingPathComponent(IconPack.manifestName)),
           case let name = IconPack.parseManifest(data).name, !name.isEmpty { return name }
        return (path as NSString).lastPathComponent
    }

    /// Paketin resmi, yoksa uygulamanin kendi ikonu.
    static func icon(forAppAt path: String, pack: String) -> NSImage? {
        if !pack.isEmpty {
            load(pack)
            let keys: [String?] = [AppCatalog.bundleIdentifier(forAppAt: path), (path as NSString).lastPathComponent,
                                   AppCatalog.displayName(forAppAt: path)]
            if let file = IconPack.resolve(files: files, manifest: manifest, keys: keys, extensions: extensions) {
                if let cached = images[file] { return cached }
                if let image = NSImage(contentsOfFile: (pack as NSString).appendingPathComponent(file)) {
                    images[file] = image
                    return image
                }
            }
        }
        return AppCatalog.icon(forAppAt: path)
    }

    /// .dockicons dosyasini data/iconpacks altina acar (yalniz resimler ve icons.json; disari cikan girdiler atlanir).
    static func importPack(_ file: URL) throws -> String {
        let fm = FileManager.default
        let temp = fm.temporaryDirectory.appendingPathComponent("dockicons-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: temp, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: temp) }
        // Listeyi once okuyup guvenli olmayan girdileri reddet, sonra ac.
        let list = Process()
        list.executableURL = URL(fileURLWithPath: "/usr/bin/zipinfo")
        list.arguments = ["-1", file.path]
        let pipe = Pipe()
        list.standardOutput = pipe
        try list.run()
        let names = String(decoding: pipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
            .split(separator: "\n").map(String.init)
        list.waitUntilExit()
        guard list.terminationStatus == 0 else { throw CocoaError(.fileReadCorruptFile) }
        if names.count > 4000 { throw CocoaError(.fileReadTooLarge) }
        let wanted = names.filter { name in
            guard let safe = IconPack.safeEntryPath(name) else { return false }
            let base = (safe as NSString).lastPathComponent.lowercased()
            return base == IconPack.manifestName || extensions.contains { base.hasSuffix($0) }
        }
        guard !wanted.isEmpty else { throw CocoaError(.fileReadCorruptFile) }
        let unzip = Process()
        unzip.executableURL = URL(fileURLWithPath: "/usr/bin/unzip")
        unzip.arguments = ["-qq", "-o", "-j", file.path] + wanted + ["-d", temp.path]
        try unzip.run()
        unzip.waitUntilExit()
        guard unzip.terminationStatus == 0 else { throw CocoaError(.fileReadCorruptFile) }

        var name = file.deletingPathExtension().lastPathComponent
        if let data = fm.contents(atPath: temp.appendingPathComponent(IconPack.manifestName).path),
           case let own = IconPack.parseManifest(data).name, !own.isEmpty { name = own }
        try fm.createDirectory(at: packsDir, withIntermediateDirectories: true)
        var target = packsDir.appendingPathComponent(IconPack.folderName(name), isDirectory: true)
        var i = 2
        while fm.fileExists(atPath: target.path) {
            target = packsDir.appendingPathComponent(IconPack.folderName("\(name) \(i)"), isDirectory: true)
            i += 1
        }
        try fm.moveItem(at: temp, to: target)
        return target.path
    }
}

/// Imlecin dock'taki konumu; ikonlar buna gore dalga gibi buyur.
@MainActor
final class DockPointer: ObservableObject {
    nonisolated static let space = "dockItems"
    @Published var location: CGPoint?
}

/// Bir uygulama ikonunun dalgadaki buyumesi: merkezinin imlece uzakligina gore.
struct MagnifiedIcon: ViewModifier {
    let amount: Double
    let itemSize: CGFloat
    let edge: DockEdge
    @EnvironmentObject private var pointer: DockPointer
    @State private var frame: CGRect = .zero

    func body(content: Content) -> some View {
        content
            .background(GeometryReader { g in
                Color.clear
                    .onAppear { frame = g.frame(in: .named(DockPointer.space)) }
                    .onChange(of: g.frame(in: .named(DockPointer.space))) { _, new in frame = new }
            })
            .scaleEffect(scale, anchor: anchor)
            .animation(.easeOut(duration: 0.09), value: scale)
            .zIndex(scale > 1.001 ? 1 : 0)
    }

    private var scale: CGFloat {
        guard amount > 0, let location = pointer.location, frame != .zero else { return 1 }
        let distance = edge.isVertical ? location.y - frame.midY : location.x - frame.midX
        // Imlec dock'tan uzaklastiysa (dikey eksende) dalga yok.
        let across = edge.isVertical ? abs(location.x - frame.midX) : abs(location.y - frame.midY)
        guard across < itemSize else { return 1 }
        return CGFloat(DockMagnification.scale(distance: Double(distance), itemSize: Double(itemSize), amount: amount))
    }

    private var anchor: UnitPoint {
        switch edge {
        case .bottom: .bottom
        case .top: .top
        case .left: .leading
        case .right: .trailing
        }
    }
}
