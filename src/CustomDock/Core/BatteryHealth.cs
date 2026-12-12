using System.Globalization;
using System.Xml.Linq;

namespace CustomDock.Core;

/// <summary>The battery level at one moment, and whether the charger was in.</summary>
public sealed record BatterySample(DateTime Time, int Percent, bool Charging);

/// <summary>The battery's full charge against what it was built for, at one point in its life.</summary>
public sealed record CapacityPoint(DateTime Date, long FullChargeCapacity, long DesignCapacity);

/// <summary>
/// What Windows knows about the laptop's battery: capacities in mWh, charge cycles, the capacity over the months
/// (from <c>powercfg /batteryreport</c>) and the charge level over the last days.
/// </summary>
public sealed record BatteryReport(
    string? Name,
    string? Manufacturer,
    string? Chemistry,
    long? DesignCapacity,
    long? FullChargeCapacity,
    int? CycleCount,
    IReadOnlyList<CapacityPoint> History,
    IReadOnlyList<BatterySample> Usage)
{
    public static BatteryReport Empty { get; } = new(null, null, null, null, null, null, Array.Empty<CapacityPoint>(), Array.Empty<BatterySample>());

    /// <summary>Full charge as a share of the design capacity (87 for 87%); null when either is unknown.</summary>
    public double? HealthPercent => BatteryHealth.Health(FullChargeCapacity, DesignCapacity);

    public bool HasCapacity => HealthPercent is not null;

    /// <summary>Fills what this report lacks from <paramref name="other"/> (WMI values under the powercfg report).</summary>
    public BatteryReport Merge(BatteryReport other) => new(
        Name ?? other.Name, Manufacturer ?? other.Manufacturer, Chemistry ?? other.Chemistry,
        Positive(DesignCapacity) ?? Positive(other.DesignCapacity), Positive(FullChargeCapacity) ?? Positive(other.FullChargeCapacity),
        CycleCount is > 0 ? CycleCount : other.CycleCount is > 0 ? other.CycleCount : null,
        History.Count > 0 ? History : other.History,
        Usage.Count > 0 ? Usage : other.Usage);

    private static long? Positive(long? value) => value is > 0 ? value : null;
}

/// <summary>The battery health report's arithmetic and its reading of Windows' battery report.</summary>
public static class BatteryHealth
{
    /// <summary>How long the charge chart looks back.</summary>
    public const int HistoryDays = 30;

    /// <summary>Samples further apart than this mean the PC was off or asleep: the chart's line breaks there.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(45);

    public static double? Health(long? full, long? design)
        => full is > 0 && design is > 0 ? Math.Round(100.0 * full.Value / design.Value, 1) : null;

    /// <summary>A plain word for a health percentage.</summary>
    public static string Rating(double health) => health switch
    {
        >= 80 => "Good",
        >= 60 => "Fair",
        _ => "Worn",
    };

    /// <summary>
    /// The samples of the last <paramref name="days"/> days, oldest first, one per minute at most (a later sample in
    /// the same minute wins), with levels kept between 0 and 100.
    /// </summary>
    public static List<BatterySample> Prune(IEnumerable<BatterySample> samples, DateTime now, int days = HistoryDays)
    {
        var since = now - TimeSpan.FromDays(days);
        return samples
            .Where(s => s.Time >= since && s.Time <= now + TimeSpan.FromMinutes(5))
            .GroupBy(s => new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, s.Time.Minute, 0, s.Time.Kind))
            .Select(g => g.Last() with { Percent = Math.Clamp(g.Last().Percent, 0, 100) })
            .OrderBy(s => s.Time)
            .ToList();
    }

    /// <summary>Joins two sets of samples (DockHub's own and the battery report's) into one pruned list.</summary>
    public static List<BatterySample> Combine(IEnumerable<BatterySample> own, IEnumerable<BatterySample> report, DateTime now)
        => Prune(report.Concat(own), now);

    /// <summary>Runs of samples without a gap longer than <paramref name="maxGap"/>: one line each on the chart.</summary>
    public static List<List<BatterySample>> Segments(IReadOnlyList<BatterySample> samples, TimeSpan maxGap)
    {
        var segments = new List<List<BatterySample>>();
        List<BatterySample>? current = null;
        BatterySample? previous = null;
        foreach (var sample in samples)
        {
            if (current is null || previous is null || sample.Time - previous.Time > maxGap)
            {
                current = new List<BatterySample>();
                segments.Add(current);
            }
            current.Add(sample);
            previous = sample;
        }
        return segments;
    }

    /// <summary>
    /// Reads the XML of <c>powercfg /batteryreport /xml</c>: the first battery's design and full charge capacity and
    /// cycle count, the capacity history and the recent usage as charge levels. Missing parts stay empty.
    /// </summary>
    public static BatteryReport ParseReport(string xml)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return BatteryReport.Empty;
        }

        static string? Child(XElement? parent, string name)
            => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value is { } value && value.Trim().Length > 0 ? value.Trim() : null;
        static string? Attr(XElement element, string name)
            => element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        static long? Long(string? text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;
        static DateTime? Date(string? text)
            => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Local) : null;

        var all = doc.Descendants().ToList();
        var battery = all.FirstOrDefault(e => e.Name.LocalName == "Battery" && e.Parent?.Name.LocalName == "Batteries");

        var history = new List<CapacityPoint>();
        foreach (var entry in all.Where(e => e.Name.LocalName == "HistoryEntry"))
        {
            var date = Date(Attr(entry, "LocalStartDate") ?? Attr(entry, "StartDate"));
            long? full = Long(Attr(entry, "FullChargeCapacity")), design = Long(Attr(entry, "DesignCapacity"));
            if (date is { } d && full is > 0 && design is > 0) history.Add(new CapacityPoint(d, full.Value, design.Value));
        }

        var usage = new List<BatterySample>();
        foreach (var entry in all.Where(e => e.Name.LocalName == "UsageEntry"))
        {
            var time = Date(Attr(entry, "LocalTimestamp") ?? Attr(entry, "Timestamp"));
            long? charge = Long(Attr(entry, "ChargeCapacity")), full = Long(Attr(entry, "FullChargeCapacity"));
            if (time is not { } t || charge is not { } c || full is not > 0) continue;
            int percent = (int)Math.Round(100.0 * c / full.Value);
            usage.Add(new BatterySample(t, Math.Clamp(percent, 0, 100), Attr(entry, "Ac") == "1"));
        }

        long? cycles = Long(Child(battery, "CycleCount"));
        return new BatteryReport(
            Child(battery, "Id"), Child(battery, "Manufacturer"), Child(battery, "Chemistry"),
            Long(Child(battery, "DesignCapacity")), Long(Child(battery, "FullChargeCapacity")),
            cycles is { } n and >= 0 and <= int.MaxValue ? (int)n : null,
            history.OrderBy(h => h.Date).ToList(), usage.OrderBy(u => u.Time).ToList());
    }
}
