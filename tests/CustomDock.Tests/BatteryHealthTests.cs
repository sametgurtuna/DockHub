using CustomDock.Core;

namespace CustomDock.Tests;

public class BatteryHealthTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Local);

    [Theory]
    [InlineData(50000L, 57000L, 87.7)]
    [InlineData(57000L, 57000L, 100.0)]
    [InlineData(0L, 57000L, null)]
    [InlineData(50000L, null, null)]
    public void Health_is_full_charge_against_design(long? full, long? design, double? expected)
        => Assert.Equal(expected, BatteryHealth.Health(full, design));

    [Theory]
    [InlineData(95, "Good")]
    [InlineData(80, "Good")]
    [InlineData(70, "Fair")]
    [InlineData(40, "Worn")]
    public void Health_has_a_plain_rating(double health, string expected) => Assert.Equal(expected, BatteryHealth.Rating(health));

    [Fact]
    public void Old_samples_are_dropped_and_one_per_minute_is_kept()
    {
        var samples = new[]
        {
            new BatterySample(Now.AddDays(-31), 50, false),
            new BatterySample(Now.AddMinutes(-20), 80, true),
            new BatterySample(Now.AddMinutes(-10).AddSeconds(5), 70, false),
            new BatterySample(Now.AddMinutes(-10).AddSeconds(40), 71, false),
            new BatterySample(Now.AddMinutes(-30), 120, true),
        };
        var pruned = BatteryHealth.Prune(samples, Now);
        Assert.Equal(new[] { 100, 80, 71 }, pruned.Select(s => s.Percent));
        Assert.True(pruned.Zip(pruned.Skip(1)).All(p => p.First.Time < p.Second.Time));
    }

    [Fact]
    public void A_gap_breaks_the_line()
    {
        var samples = new[]
        {
            new BatterySample(Now.AddHours(-5), 90, false),
            new BatterySample(Now.AddHours(-5).AddMinutes(10), 88, false),
            new BatterySample(Now.AddHours(-1), 60, true),
            new BatterySample(Now.AddHours(-1).AddMinutes(10), 65, true),
        };
        var segments = BatteryHealth.Segments(samples, BatteryHealth.MaxGap);
        Assert.Equal(new[] { 2, 2 }, segments.Select(s => s.Count));
        Assert.Empty(BatteryHealth.Segments(Array.Empty<BatterySample>(), BatteryHealth.MaxGap));
    }

    private const string Report = """
        <?xml version="1.0" encoding="utf-8"?>
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <Batteries>
            <Battery>
              <Id>5B10W13930</Id>
              <Manufacturer>SMP</Manufacturer>
              <Chemistry>LiP</Chemistry>
              <DesignCapacity>57000</DesignCapacity>
              <FullChargeCapacity>49020</FullChargeCapacity>
              <CycleCount>312</CycleCount>
            </Battery>
          </Batteries>
          <RecentUsage>
            <UsageEntry Timestamp="2026-12-11T08:00:00" LocalTimestamp="2026-12-11T11:00:00" Ac="1" ChargeCapacity="24510" FullChargeCapacity="49020" />
            <UsageEntry Timestamp="2026-12-11T09:00:00" LocalTimestamp="2026-12-11T12:00:00" Ac="0" ChargeCapacity="49020" FullChargeCapacity="49020" />
            <UsageEntry Timestamp="2026-12-11T09:30:00" Ac="0" ChargeCapacity="0" FullChargeCapacity="0" />
          </RecentUsage>
          <History>
            <HistoryEntry LocalStartDate="2026-06-01T00:00:00" DesignCapacity="57000" FullChargeCapacity="55000" CycleCount="120" />
            <HistoryEntry LocalStartDate="2026-12-01T00:00:00" DesignCapacity="57000" FullChargeCapacity="49020" CycleCount="300" />
          </History>
        </BatteryReport>
        """;

    [Fact]
    public void The_windows_battery_report_is_read()
    {
        var report = BatteryHealth.ParseReport(Report);
        Assert.Equal("SMP", report.Manufacturer);
        Assert.Equal("LiP", report.Chemistry);
        Assert.Equal(57000, report.DesignCapacity);
        Assert.Equal(49020, report.FullChargeCapacity);
        Assert.Equal(312, report.CycleCount);
        Assert.Equal(86.0, report.HealthPercent);
        Assert.Equal(2, report.History.Count);
        Assert.Equal(new[] { 50, 100 }, report.Usage.Select(u => u.Percent));
        Assert.True(report.Usage[0].Charging);
        Assert.Equal(11, report.Usage[0].Time.Hour);
    }

    [Fact]
    public void A_broken_report_reads_as_empty_and_wmi_fills_the_gaps()
    {
        var broken = BatteryHealth.ParseReport("<not xml");
        Assert.False(broken.HasCapacity);
        var wmi = BatteryReport.Empty with { DesignCapacity = 60000, FullChargeCapacity = 54000, CycleCount = 5 };
        var merged = broken.Merge(wmi);
        Assert.Equal(90.0, merged.HealthPercent);
        Assert.Equal(5, merged.CycleCount);
        Assert.Equal(312, BatteryHealth.ParseReport(Report).Merge(wmi).CycleCount);
    }
}
