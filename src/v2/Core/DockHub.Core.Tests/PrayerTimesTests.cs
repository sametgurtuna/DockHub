using DockHub.Core.Sky;

namespace DockHub.Core.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/PrayerTimesTests.swift: both DockHubs give the same minutes.</summary>
public class PrayerTimesTests
{
    private static readonly TimeZoneInfo Plus3 = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
    private static readonly TimeZoneInfo Plus2 = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");

    private static string Times(PrayerDay d) =>
        string.Join(" ", d.All.Select(t => t.Time.ToString("HH:mm")));

    [Fact]
    public void Istanbul_matches_the_Diyanet_timetable()
    {
        var day = PrayerTimes.Day(new DateOnly(2026, 12, 16), 41.0082, 28.9784, PrayerMethod.Turkey, AsrSchool.Standard, Plus3);
        Assert.Equal("06:43 08:15 13:05 15:23 17:44 19:11", Times(day));
    }

    [Fact]
    public void Makkah_matches_Umm_al_Qura()
    {
        var day = PrayerTimes.Day(new DateOnly(2026, 12, 16), 21.4225, 39.8262, PrayerMethod.UmmAlQura, AsrSchool.Standard, Plus3);
        Assert.Equal("05:29 06:51 12:16 15:20 17:41 19:11", Times(day));
        Assert.Equal(TimeSpan.FromMinutes(90), day.Isha - day.Maghrib);
    }

    [Fact]
    public void Sunrise_and_noon_agree_with_the_sky_widget()
    {
        var date = new DateOnly(2026, 3, 20);
        var day = PrayerTimes.Day(date, 41.0082, 28.9784, PrayerMethod.MuslimWorldLeague, AsrSchool.Standard, Plus3);
        var sun = Astronomy.SunDay(date, 41.0082, 28.9784, Plus3);
        Assert.InRange(Math.Abs((day.Sunrise - sun.Sunrise!.Value).TotalMinutes), 0, 2);
        Assert.InRange(Math.Abs((day.Maghrib - sun.Sunset!.Value).TotalMinutes), 0, 2);
        Assert.InRange(Math.Abs((day.Dhuhr.AddMinutes(-1) - sun.Noon!.Value).TotalMinutes), 0, 2);
    }

    [Fact]
    public void Diyanet_adds_its_safety_minutes()
    {
        var date = new DateOnly(2026, 12, 16);
        var plain = PrayerTimes.Day(date, 41.0082, 28.9784, PrayerMethod.Kuwait, AsrSchool.Standard, Plus3);  // 18°, no minutes
        var turkey = PrayerTimes.Day(date, 41.0082, 28.9784, PrayerMethod.Turkey, AsrSchool.Standard, Plus3);
        Assert.Equal(-7, (turkey.Sunrise - plain.Sunrise).TotalMinutes);
        Assert.Equal(5, (turkey.Dhuhr - plain.Dhuhr).TotalMinutes);
        Assert.Equal(4, (turkey.Asr - plain.Asr).TotalMinutes);
        Assert.Equal(7, (turkey.Maghrib - plain.Maghrib).TotalMinutes);
    }

    [Fact]
    public void Hanafi_asr_comes_later()
    {
        var date = new DateOnly(2026, 6, 21);
        var standard = PrayerTimes.Day(date, 24.86, 67.01, PrayerMethod.Karachi, AsrSchool.Standard, Plus3);
        var hanafi = PrayerTimes.Day(date, 24.86, 67.01, PrayerMethod.Karachi, AsrSchool.Hanafi, Plus3);
        Assert.InRange((hanafi.Asr - standard.Asr).TotalMinutes, 45, 90);
    }

    [Fact]
    public void Short_northern_nights_keep_the_order()
    {
        var day = PrayerTimes.Day(new DateOnly(2026, 6, 21), 59.91, 10.75, PrayerMethod.MuslimWorldLeague, AsrSchool.Standard, Plus2);
        var times = day.All.Select(t => t.Time).ToList();
        for (int i = 1; i < times.Count; i++) Assert.True(times[i] > times[i - 1], Times(day));
        Assert.True(day.Isha - day.Maghrib < TimeSpan.FromHours(2));
    }

    [Fact]
    public void The_next_time_rolls_over_to_tomorrow()
    {
        var date = new DateOnly(2026, 12, 16);
        var day = PrayerTimes.Day(date, 41.0082, 28.9784, PrayerMethod.Turkey, AsrSchool.Standard, Plus3);
        var noon = new DateTime(2026, 12, 16, 12, 0, 0);
        Assert.Equal((Prayer.Dhuhr, day.Dhuhr), PrayerTimes.Next(noon, 41.0082, 28.9784, PrayerMethod.Turkey, AsrSchool.Standard, Plus3));
        var late = new DateTime(2026, 12, 16, 23, 0, 0);
        var next = PrayerTimes.Next(late, 41.0082, 28.9784, PrayerMethod.Turkey, AsrSchool.Standard, Plus3);
        Assert.Equal(Prayer.Fajr, next.Prayer);
        Assert.Equal(new DateOnly(2026, 12, 17), DateOnly.FromDateTime(next.Time));
        Assert.Equal(Prayer.Isha, PrayerTimes.Current(new DateTime(2026, 12, 16, 3, 0, 0), day));
        Assert.Equal(Prayer.Dhuhr, PrayerTimes.Current(new DateTime(2026, 12, 16, 14, 0, 0), day));
    }

    [Theory]
    [InlineData(61, "1:01")]
    [InlineData(0.2, "0:01")]
    [InlineData(-5, "0:00")]
    [InlineData(600, "10:00")]
    public void Countdowns_read_hours_and_minutes(double minutes, string text) =>
        Assert.Equal(text, PrayerTimes.Countdown(TimeSpan.FromMinutes(minutes)));

    [Theory]
    [InlineData("TR", PrayerMethod.Turkey)]
    [InlineData("sa", PrayerMethod.UmmAlQura)]
    [InlineData("PK", PrayerMethod.Karachi)]
    [InlineData("US", PrayerMethod.NorthAmerica)]
    [InlineData("DE", PrayerMethod.MuslimWorldLeague)]
    [InlineData(null, PrayerMethod.MuslimWorldLeague)]
    public void The_method_follows_the_country(string? country, PrayerMethod method)
    {
        Assert.Equal(method, PrayerTimes.ForCountry(country));
        Assert.Equal(method, PrayerTimes.Resolve(PrayerMethod.Auto, country));
        Assert.Equal(PrayerMethod.Egyptian, PrayerTimes.Resolve(PrayerMethod.Egyptian, country));
    }

    [Fact]
    public void South_Asia_uses_the_Hanafi_asr()
    {
        Assert.Equal(AsrSchool.Hanafi, PrayerTimes.Resolve(AsrSchool.Auto, "PK"));
        Assert.Equal(AsrSchool.Standard, PrayerTimes.Resolve(AsrSchool.Auto, "TR"));
        Assert.Equal(AsrSchool.Hanafi, PrayerTimes.Resolve(AsrSchool.Hanafi, "TR"));
    }
}
