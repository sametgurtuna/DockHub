import Foundation

/// Dock'un uzerine gelince buyumesi: imlecin altindaki ikon en cok, komsulari daha az buyur.
/// Windows karsiligi: Core/DockEffects.cs (DockMagnification).
public enum DockMagnification {
    public static let defaultPercent = 16.0
    public static let maxPercent = 40.0
    public static let reach = 1.7

    public static func clamp(_ percent: Double) -> Double {
        percent.isNaN ? defaultPercent : min(max(percent.rounded(), 0), maxPercent)
    }

    /// Hareket azaltmada ya da animasyonlar kapaliyken buyume yok.
    public static func effective(_ percent: Double, reducedMotion: Bool) -> Double {
        reducedMotion ? 0 : clamp(percent) / 100
    }

    public static func scale(distance: Double, itemSize: Double, amount: Double) -> Double {
        guard amount > 0, itemSize > 0 else { return 1 }
        let closeness = min(max(1 - abs(distance) / (itemSize * reach), 0), 1)
        return 1 + amount * closeness * closeness
    }
}

public enum DockSound: String, CaseIterable, Sendable { case launch, add, remove, open }

/// Dock'un kisa sesleri, kodla uretilir (ses dosyasi, lisans yok): yumusak sinus tonlari, 16 bit mono PCM.
/// Windows karsiligi: Core/DockEffects.cs (DockSoundSynth); ornekler iki platformda ayni.
public enum DockSoundSynth {
    public static let sampleRate = 44100
    static let volume = 0.22

    struct Tone { let start, length, from, to, decay: Double }

    static func tones(_ sound: DockSound) -> [Tone] {
        switch sound {
        case .launch: [Tone(start: 0, length: 0.11, from: 520, to: 880, decay: 0.035)]
        case .add: [Tone(start: 0, length: 0.06, from: 660, to: 660, decay: 0.025),
                    Tone(start: 0.05, length: 0.09, from: 990, to: 990, decay: 0.035)]
        case .remove: [Tone(start: 0, length: 0.16, from: 720, to: 300, decay: 0.06)]
        case .open: [Tone(start: 0, length: 0.03, from: 1250, to: 1250, decay: 0.01)]
        }
    }

    public static func duration(_ sound: DockSound) -> Double { tones(sound).map { $0.start + $0.length }.max() ?? 0 }

    public static func samples(_ sound: DockSound) -> [Int16] {
        let rate = Double(sampleRate)
        let count = Int((duration(sound) * rate).rounded())
        var mix = [Double](repeating: 0, count: count)
        for tone in tones(sound) {
            let start = Int((tone.start * rate).rounded())
            let length = Int((tone.length * rate).rounded())
            var phase = 0.0
            var i = 0
            while i < length && start + i < count {
                let t = Double(i) / rate
                let frequency = tone.from + (tone.to - tone.from) * (Double(i) / Double(length))
                let attack = min(1, t / 0.004)
                let release = min(1, Double(length - i) / (0.005 * rate))
                mix[start + i] += sin(phase) * attack * release * exp(-t / tone.decay)
                phase += 2 * Double.pi * frequency / rate
                i += 1
            }
        }
        return mix.map { Int16((min(max($0 * volume, -1), 1) * Double(Int16.max)).rounded()) }
    }

    public static func wav(_ sound: DockSound) -> Data {
        let s = samples(sound)
        var data = Data()
        func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
        func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
        let bytes = UInt32(s.count * 2)
        data.append(contentsOf: Array("RIFF".utf8)); u32(36 + bytes)
        data.append(contentsOf: Array("WAVE".utf8))
        data.append(contentsOf: Array("fmt ".utf8)); u32(16); u16(1); u16(1)
        u32(UInt32(sampleRate)); u32(UInt32(sampleRate * 2)); u16(2); u16(16)
        data.append(contentsOf: Array("data".utf8)); u32(bytes)
        for v in s { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
        return data
    }
}
