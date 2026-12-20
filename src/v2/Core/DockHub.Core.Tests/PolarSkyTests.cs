using DockHub.Core.Sky;

namespace DockHub.Core.Tests;

public class PolarSkyTests
{
    private static readonly TimeZoneInfo Norway = TimeZoneInfo.CreateCustomTimeZone("cest", TimeSpan.FromHours(2), "CEST", "CEST");
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.CreateCustomTimeZone("aest", TimeSpan.FromHours(10), "AEST", "AEST");

    [Fact]
    public void Tromso_has_the_midnight_sun_in_june()
    {
        var day = Astronomy.SunDay(new DateOnly(2026, 6, 21), 69.65, 18.96, Norway);
        Assert.Null(day.Sunrise);
        Assert.Null(day.Sunset);
        Assert.True(day.NoonAltitude > 0);
        Assert.Equal(TimeSpan.FromDays(1), day.DayLength);
    }

    [Fact]
    public void Tromso_has_twilight_but_no_sunrise_in_december()
    {
        var day = Astronomy.SunDay(new DateOnly(2026, 12, 21), 69.65, 18.96, TimeZoneInfo.CreateCustomTimeZone("cet", TimeSpan.FromHours(1), "CET", "CET"));
        Assert.Null(day.Sunrise);
        Assert.True(day.NoonAltitude < 0);
        // The sun comes within six degrees of the horizon at noon: a few hours of civil twilight.
        Assert.NotNull(day.Dawn);
        Assert.NotNull(day.Dusk);
    }

    [Fact]
    public void Sydney_has_long_days_in_december()
    {
        var day = Astronomy.SunDay(new DateOnly(2026, 12, 21), -33.8688, 151.2093, Sydney);
        Assert.NotNull(day.Sunrise);
        Assert.InRange(day.DayLength.TotalHours, 14.2, 14.6);
    }
}
