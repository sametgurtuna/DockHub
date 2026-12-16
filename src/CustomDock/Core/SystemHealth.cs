namespace CustomDock.Core;

public enum HealthLevel { Good, Fair, Poor }

/// <summary>Something worth a look; the widget words it (Value: the percent or the days).</summary>
public enum HealthIssueKind { BusyProcessor, MemoryFull, DiskFull, WornBattery, LongUptime }

public sealed record HealthIssue(HealthIssueKind Kind, int Value, HealthLevel Level);

/// <summary>What the system health widget weighs: the processor averaged over the last minute, not one spike.</summary>
public readonly record struct HealthInput(double CpuPercent, double MemoryPercent, double DiskPercent, double? BatteryHealth, double UptimeDays);

/// <summary>
/// One number for how the computer is doing (100 is fine): the processor, memory, the fullest system drive, the
/// battery's wear and how long since a restart, each taking points off past a threshold. Mirrors
/// macos/Sources/DockHubCore/SystemHealth.swift.
/// </summary>
public static class SystemHealth
{
    public static int Score(HealthInput i)
    {
        double penalty = 0;
        penalty += Math.Min(20, Math.Max(0, i.CpuPercent - 60) * 0.5);
        penalty += Math.Min(30, Math.Max(0, i.MemoryPercent - 70));
        penalty += Math.Min(40, Math.Max(0, i.DiskPercent - 80) * 2);
        if (i.BatteryHealth is { } battery) penalty += Math.Min(30, Math.Max(0, 85 - battery));
        if (i.UptimeDays >= 14) penalty += 10;
        else if (i.UptimeDays >= 7) penalty += 5;
        return (int)Math.Clamp(Math.Round(100 - penalty), 0, 100);
    }

    public static HealthLevel Level(int score) => score >= 80 ? HealthLevel.Good : score >= 50 ? HealthLevel.Fair : HealthLevel.Poor;

    /// <summary>What to look at, worst first.</summary>
    public static IReadOnlyList<HealthIssue> Issues(HealthInput i)
    {
        var list = new List<HealthIssue>();
        if (i.DiskPercent >= 90) list.Add(new(HealthIssueKind.DiskFull, (int)Math.Round(i.DiskPercent), i.DiskPercent >= 97 ? HealthLevel.Poor : HealthLevel.Fair));
        if (i.MemoryPercent >= 90) list.Add(new(HealthIssueKind.MemoryFull, (int)Math.Round(i.MemoryPercent), i.MemoryPercent >= 97 ? HealthLevel.Poor : HealthLevel.Fair));
        if (i.CpuPercent >= 85) list.Add(new(HealthIssueKind.BusyProcessor, (int)Math.Round(i.CpuPercent), HealthLevel.Fair));
        if (i.BatteryHealth is { } battery && battery < 80)
            list.Add(new(HealthIssueKind.WornBattery, (int)Math.Round(battery), battery < 60 ? HealthLevel.Poor : HealthLevel.Fair));
        if (i.UptimeDays >= 7) list.Add(new(HealthIssueKind.LongUptime, (int)i.UptimeDays, HealthLevel.Fair));
        return list.OrderByDescending(x => x.Level).ToList();
    }

    /// <summary>The average of the readings of the last <paramref name="window"/> (the processor's, so a spike doesn't scare).</summary>
    public static double Average(IEnumerable<(DateTime At, double Value)> samples, DateTime now, TimeSpan window)
    {
        var recent = samples.Where(s => now - s.At <= window).Select(s => s.Value).ToList();
        return recent.Count == 0 ? 0 : recent.Average();
    }
}
