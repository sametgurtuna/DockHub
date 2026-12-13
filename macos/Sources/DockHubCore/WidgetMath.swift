import Foundation

// Sistem widget'larinin hesaplari. Windows karsiligi: src/CustomDock/Core/WidgetMath.cs.

/// Disk alani widget'i: surucu boyutlari ve doluluk.
public enum DiskMath {
    /// Surucunun dolu kismi, 0-100.
    public static func usedPercent(total: Int64, free: Int64) -> Double {
        guard total > 0 else { return 0 }
        let f = min(max(free, 0), total)
        return min(max(Double(total - f) * 100 / Double(total), 0), 100)
    }

    /// Renk: yesil, %75'ten turuncu, %90'dan kirmizi. Ad Windows'taki firca adlariyla ayni.
    public static func brush(forUsed usedPercent: Double) -> String {
        usedPercent >= 90 ? "AccentRedBrush" : usedPercent >= 75 ? "AccentOrangeBrush" : "AccentGreenBrush"
    }

    /// 1024 tabanli boyut: "512 GB", "1.8 TB", "740 MB".
    public static func size(_ bytes: Int64) -> (value: Double, unit: String) {
        let units = ["B", "KB", "MB", "GB", "TB", "PB"]
        var value = Double(max(0, bytes))
        var unit = 0
        while value >= 1024 && unit < units.count - 1 {
            value /= 1024
            unit += 1
        }
        // 10'un altinda tek ondalik (1.8 TB), ustunde hic (512 GB). .NET Math.Round gibi yarimlar ciftlere.
        let rounded = value < 10 && unit > 0 ? (value * 10).rounded(.toNearestOrEven) / 10 : value.rounded(.toNearestOrEven)
        return (rounded, units[unit])
    }

    /// Dock'ta gosterilecek surucu: secilen, yoksa en dolu.
    public static func pick<T>(_ drives: [T], name: (T) -> String, used: (T) -> Double, chosen: String?) -> T? {
        if let chosen, !chosen.isEmpty, let match = drives.first(where: { name($0).caseInsensitiveCompare(chosen) == .orderedSame }) {
            return match
        }
        return drives.enumerated().max { a, b in used(a.element) != used(b.element) ? used(a.element) < used(b.element) : a.offset > b.offset }?.element
    }
}

/// Sicaklik widget'i. Mac'te ayrintili sensor yok; yalniz ProcessInfo.thermalState okunur.
public enum TemperatureMath {
    public static func kelvinToCelsius(_ kelvin: Double) -> Double { kelvin - 273.15 }

    /// Isil bolgeler soyleyecek seyleri yokken tuhaf degerler verir (0 K ya da gercek disi yuksek).
    public static func plausible(_ celsius: Double) -> Bool { celsius > 5 && celsius < 125 }

    /// 60 °C altinda yesil, 80 °C altinda turuncu, ustunde kirmizi.
    public static func brush(forCelsius celsius: Double) -> String {
        celsius >= 80 ? "AccentRedBrush" : celsius >= 60 ? "AccentOrangeBrush" : "AccentGreenBrush"
    }

    public static func toFahrenheit(_ celsius: Double) -> Double { celsius * 9 / 5 + 32 }

    /// ProcessInfo.ThermalState ham degeri (0 nominal, 1 fair, 2 serious, 3 critical) icin renk.
    public static func brush(forThermalState state: Int) -> String {
        state >= 2 ? "AccentRedBrush" : state == 1 ? "AccentOrangeBrush" : "AccentGreenBrush"
    }
}

/// Bilgisayar ne zamandir acik.
public enum UptimeMath {
    public static func parts(_ uptime: TimeInterval) -> (days: Int, hours: Int, minutes: Int) {
        let total = Int(max(0, uptime))
        return (total / 86_400, total % 86_400 / 3600, total % 3600 / 60)
    }

    /// Yeniden baslatmadan bir hafta, yeniden baslatmayi onermek icin yeter.
    public static func isLong(_ uptime: TimeInterval) -> Bool { uptime >= 7 * 86_400 }
}

/// Internet hiz testinin sayilari.
public enum SpeedTestMath {
    /// `seconds` saniyede tasinan `bytes` icin megabit/saniye.
    public static func mbps(bytes: Int64, seconds: Double) -> Double { seconds <= 0 ? 0 : Double(bytes) * 8 / seconds / 1_000_000 }

    public static func median(_ values: [Double]) -> Double {
        guard !values.isEmpty else { return 0 }
        let sorted = values.sorted()
        let middle = sorted.count / 2
        return sorted.count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2
    }

    /// Bir ping ile sonraki arasindaki ortalama degisim.
    public static func jitter(_ pings: [Double]) -> Double {
        guard pings.count >= 2 else { return 0 }
        var sum = 0.0
        for i in 1..<pings.count { sum += abs(pings[i] - pings[i - 1]) }
        return sum / Double(pings.count - 1)
    }

    /// Aktarimlarin hizi: olculecek kadar uzun surenler (kisalar cogunlukla kurulum suresidir), hic yoksa hepsi.
    /// Cloudflare'in kendi sayfasi gibi yuzde 90'lik dilim.
    public static func speed(_ transfers: [(bytes: Int64, seconds: Double)], minSeconds: Double = 0.25) -> Double {
        var measured = transfers.filter { $0.seconds >= minSeconds }
        if measured.isEmpty { measured = transfers }
        if measured.isEmpty { return 0 }
        let speeds = measured.map { mbps(bytes: $0.bytes, seconds: $0.seconds) }.sorted()
        let index = Int((Double(speeds.count) * 0.9).rounded(.up)) - 1
        return speeds[min(max(index, 0), speeds.count - 1)]
    }

    /// Denenecek sonraki boyut: her aktarim olmasi gereken sureden kisa kaldikca buyur.
    public static func nextSize(last: Int64, seconds: Double, max maxSize: Int64, target: Double = 1.0) -> Int64 {
        if seconds <= 0 { return min(maxSize, last * 4) }
        // Aktarim basina yaklasik bir saniye hedeflenir.
        let factor = min(max(target / seconds, 1), 8)
        return min(maxSize, Int64(Double(last) * factor))
    }
}

/// Aliskanliklar widget'inin serileri ve yil izgarasi.
public enum HabitMath {
    /// Bugune kadar ust uste gunler; bugun henuz yapilmamissa seri bozulmaz.
    public static func streak(_ done: Set<LocalDay>, today: LocalDay) -> Int {
        var day = done.contains(today) ? today : today.adding(days: -1)
        var streak = 0
        while done.contains(day) {
            streak += 1
            day = day.adding(days: -1)
        }
        return streak
    }

    public static func longest(_ done: Set<LocalDay>) -> Int {
        var longest = 0
        for day in done where !done.contains(day.adding(days: -1)) {
            var length = 0
            var d = day
            while done.contains(d) {
                length += 1
                d = d.adding(days: 1)
            }
            longest = max(longest, length)
        }
        return longest
    }

    /// Yil izgarasinin ilk gunu: `today`in haftasiyla biten, pazartesiden pazara `weeks` sutun.
    public static func gridStart(today: LocalDay, weeks: Int) -> LocalDay {
        let sinceMonday = (today.weekday + 6) % 7
        return today.adding(days: -sinceMonday - 7 * (weeks - 1))
    }

    /// 0-4: gunun aliskanliklarinin ne kadari yapildi (0 hic, 4 hepsi).
    public static func level(done: Int, total: Int) -> Int {
        if total <= 0 || done <= 0 { return 0 }
        if done >= total { return 4 }
        return min(max(Int((Double(done) * 3 / Double(total)).rounded(.up)), 1), 3)
    }
}

/// Toplantilar widget'i hangi toplantiyi gosterir ve ne kadari gecti.
public enum MeetingMath {
    /// Simdi suren toplanti (birkac tane varsa ilk biten), yoksa baslayacak ilk toplanti; tum gun olaylari sayilmaz.
    public static func current<T>(_ events: [T], now: Date, start: (T) -> Date, end: (T) -> Date, allDay: (T) -> Bool) -> T? {
        let timed = events.filter { !allDay($0) && end($0) > now }
        if let running = timed.filter({ start($0) <= now }).min(by: { end($0) < end($1) }) { return running }
        return timed.filter { start($0) > now }.min { start($0) < start($1) }
    }

    /// Halka: suren toplantinin biten kismi; gelecek bir toplanti icin son bir saatte ne kadar yaklasildigi
    /// (bir saat ya da daha once 0, basladiginda 1).
    public static func progress(start: Date, end: Date, now: Date) -> Double {
        if now >= start {
            let length = end.timeIntervalSince(start)
            return length <= 0 ? 1 : min(max(now.timeIntervalSince(start) / length, 0), 1)
        }
        return min(max(1 - start.timeIntervalSince(now) / 3600, 0), 1)
    }
}

/// Evcil hayvanin yuruyus kurallari. Windows karsiligi: src/CustomDock/Core/PetMath.cs.
public enum PetMath {
    /// Yuruyus yalniz ekranda duran yatay bir dock'ta olur; galeride, azaltilmis harekette ve tam ekranda asla.
    public static func canWalk(isPreview: Bool, walksOn: Bool, reducedMotion: Bool, alreadyWalking: Bool, panelOpen: Bool,
                               horizontal: Bool, dockShown: Bool, fullscreen: Bool) -> Bool {
        !isPreview && walksOn && !reducedMotion && !alreadyWalking && !panelOpen && horizontal && dockShown && !fullscreen
    }

    /// Suren yuruyus dock gizlenince, tam ekran baslayinca ya da hareket azaltilinca hemen biter.
    public static func mustStop(dockShown: Bool, fullscreen: Bool, reducedMotion: Bool) -> Bool { !dockShown || fullscreen || reducedMotion }

    /// Oturulacak simge: merkezi `x`e en yakin, merkezi `min` ile `max` arasinda ve en fazla `reach` uzakta olan.
    public static func sitSpot(x: Double, icons: [(left: Double, right: Double)], min lo: Double, max hi: Double, reach: Double) -> Double? {
        var best: Double?
        for icon in icons where icon.right > icon.left {
            let center = (icon.left + icon.right) / 2
            if center < lo || center > hi || abs(center - x) > reach { continue }
            if best == nil || abs(center - x) < abs(best! - x) { best = center }
        }
        return best
    }
}
