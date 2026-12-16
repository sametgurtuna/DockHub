import Foundation

public enum HealthLevel: Int, Sendable, Comparable {
    case good, fair, poor
    public static func < (a: HealthLevel, b: HealthLevel) -> Bool { a.rawValue < b.rawValue }
}

/// Bakilmaya deger bir sey; widget sozlerle anlatir (value: yuzde ya da gun).
public enum HealthIssueKind: Sendable { case busyProcessor, memoryFull, diskFull, wornBattery, longUptime }

public struct HealthIssue: Sendable, Equatable {
    public let kind: HealthIssueKind
    public let value: Int
    public let level: HealthLevel
}

public struct HealthInput: Sendable {
    public var cpuPercent: Double
    public var memoryPercent: Double
    public var diskPercent: Double
    public var batteryHealth: Double?
    public var uptimeDays: Double
    public init(cpuPercent: Double, memoryPercent: Double, diskPercent: Double, batteryHealth: Double?, uptimeDays: Double) {
        self.cpuPercent = cpuPercent; self.memoryPercent = memoryPercent; self.diskPercent = diskPercent
        self.batteryHealth = batteryHealth; self.uptimeDays = uptimeDays
    }
}

/// Bilgisayarin durumu tek sayida (100 iyi). Windows karsiligi: Core/SystemHealth.cs (ayni esikler ve puanlar).
public enum SystemHealth {
    public static func score(_ i: HealthInput) -> Int {
        var penalty = 0.0
        penalty += min(20, max(0, i.cpuPercent - 60) * 0.5)
        penalty += min(30, max(0, i.memoryPercent - 70))
        penalty += min(40, max(0, i.diskPercent - 80) * 2)
        if let battery = i.batteryHealth { penalty += min(30, max(0, 85 - battery)) }
        if i.uptimeDays >= 14 { penalty += 10 } else if i.uptimeDays >= 7 { penalty += 5 }
        // C#'in Math.Round'u gibi: yarim degerde cift sayiya.
        return Int(min(100, max(0, (100 - penalty).rounded(.toNearestOrEven))))
    }

    public static func level(_ score: Int) -> HealthLevel { score >= 80 ? .good : score >= 50 ? .fair : .poor }

    /// Bakilacaklar, en kotusu once.
    public static func issues(_ i: HealthInput) -> [HealthIssue] {
        var list: [HealthIssue] = []
        func round(_ v: Double) -> Int { Int(v.rounded(.toNearestOrEven)) }
        if i.diskPercent >= 90 { list.append(HealthIssue(kind: .diskFull, value: round(i.diskPercent), level: i.diskPercent >= 97 ? .poor : .fair)) }
        if i.memoryPercent >= 90 { list.append(HealthIssue(kind: .memoryFull, value: round(i.memoryPercent), level: i.memoryPercent >= 97 ? .poor : .fair)) }
        if i.cpuPercent >= 85 { list.append(HealthIssue(kind: .busyProcessor, value: round(i.cpuPercent), level: .fair)) }
        if let battery = i.batteryHealth, battery < 80 {
            list.append(HealthIssue(kind: .wornBattery, value: round(battery), level: battery < 60 ? .poor : .fair))
        }
        if i.uptimeDays >= 7 { list.append(HealthIssue(kind: .longUptime, value: Int(i.uptimeDays), level: .fair)) }
        // Kararli siralama: ayni seviyede ekleme sirasi korunur (C# OrderByDescending de kararli).
        return list.enumerated().sorted { a, b in a.element.level != b.element.level ? a.element.level > b.element.level : a.offset < b.offset }
            .map(\.element)
    }

    /// Son `window` icindeki okumalarin ortalamasi (islemcininki: tek bir sicrama korkutmasin).
    public static func average(_ samples: [(at: Date, value: Double)], now: Date, window: TimeInterval) -> Double {
        let recent = samples.filter { now.timeIntervalSince($0.at) <= window }.map(\.value)
        return recent.isEmpty ? 0 : recent.reduce(0, +) / Double(recent.count)
    }
}
