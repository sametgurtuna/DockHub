using DockHub.Core.Sky;

namespace DockHub.Core.Tests;

public class AstronomyTests
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.CreateCustomTimeZone("tr", TimeSpan.FromHours(3), "TR", "TR");
    private static readonly TimeZoneInfo London = TimeZoneInfo.CreateCustomTimeZone("gmt", TimeSpan.Zero, "GMT", "GMT");

    private static void Near(DateTime expected, DateTime? actual, double minutes)
    {
        Assert.NotNull(actual);
        Assert.True(Math.Abs((actual!.Value - expected).TotalMinutes) <= minutes, $"Expected about {expected:g}, got {actual:g}");
    }

    [Fact]
    public void Sunrise_and_sunset_match_the_almanac()
    {
        var summer = Astronomy.SunDay(new DateOnly(2026, 6, 21), 41.0138, 28.9497, Istanbul);
        Near(new DateTime(2026, 6, 21, 5, 32, 0), summer.Sunrise, 4);
        Near(new DateTime(2026, 6, 21, 20, 39, 0), summer.Sunset, 4);
        Assert.InRange(summer.DayLength.TotalHours, 15, 15.3);

        var winter = Astronomy.SunDay(new DateOnly(2026, 12, 21), 51.5074, -0.1278, London);
        Near(new DateTime(2026, 12, 21, 8, 4, 0), winter.Sunrise, 4);
        Near(new DateTime(2026, 12, 21, 15, 53, 0), winter.Sunset, 4);
        Assert.True(winter.Dawn < winter.Sunrise && winter.Sunrise < winter.GoldenMorningEnd && winter.GoldenMorningEnd < winter.Noon);
        Assert.True(winter.Noon < winter.GoldenEveningStart && winter.GoldenEveningStart < winter.Sunset && winter.Sunset < winter.Dusk);
    }

    [Fact]
    public void Polar_night_has_no_sunrise()
    {
        var night = Astronomy.SunDay(new DateOnly(2026, 12, 21), 69.65, 18.96, TimeZoneInfo.CreateCustomTimeZone("cet", TimeSpan.FromHours(1), "CET", "CET"));
        Assert.Null(night.Sunrise);
        Assert.Null(night.Sunset);
        Assert.Equal(TimeSpan.Zero, night.DayLength);
    }

    [Fact]
    public void Full_and_new_moons_fall_on_the_right_days()
    {
        // The total lunar eclipse of 3 March 2026 (full moon 11:38 UTC) and the solar eclipse of 12 August 2026 (new moon 17:37 UTC).
        Near(new DateTime(2026, 3, 3, 11, 38, 0), Astronomy.NextMoonPhase(new DateTime(2026, 2, 25, 0, 0, 0, DateTimeKind.Utc), 180), 180);
        Near(new DateTime(2026, 8, 12, 17, 37, 0), Astronomy.NextMoonPhase(new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), 0), 180);
        Assert.InRange(Astronomy.Moon(new DateTime(2026, 3, 3, 11, 38, 0, DateTimeKind.Utc)).Illumination, 0.99, 1.0);
        Assert.Equal(MoonPhaseName.Full, Astronomy.Moon(new DateTime(2026, 3, 3, 11, 38, 0, DateTimeKind.Utc)).Name);
        Assert.Equal(MoonPhaseName.New, Astronomy.Moon(new DateTime(2026, 8, 12, 17, 37, 0, DateTimeKind.Utc)).Name);
        var waxing = Astronomy.Moon(new DateTime(2026, 8, 16, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(waxing.Waxing);
        Assert.Equal(MoonPhaseName.WaxingCrescent, waxing.Name);
    }

    [Fact]
    public void Outer_planets_are_opposite_the_sun_at_opposition()
    {
        Assert.True(Astronomy.Elongation(Planet.Jupiter, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc)) > 175);
        Assert.True(Astronomy.Elongation(Planet.Saturn, new DateTime(2025, 9, 21, 0, 0, 0, DateTimeKind.Utc)) > 175);
        Assert.True(Astronomy.Elongation(Planet.Mars, new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc)) > 172);
        // Venus and Mercury never stray far from the sun.
        for (int day = 0; day < 365; day += 15)
        {
            var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day);
            Assert.True(Astronomy.Elongation(Planet.Venus, t) < 48);
            Assert.True(Astronomy.Elongation(Planet.Mercury, t) < 29);
        }
    }

    [Fact]
    public void A_planet_at_opposition_is_up_tonight()
    {
        var planets = Astronomy.VisiblePlanets(new DateTime(2026, 1, 10, 18, 0, 0), 41.0138, 28.9497, Istanbul);
        var jupiter = Assert.Single(planets, p => p.Planet == Planet.Jupiter);
        Assert.True(jupiter.Position.Altitude > 40);
    }

    [Fact]
    public void Directions_and_sky_events()
    {
        Assert.Equal("N", Astronomy.Direction(359));
        Assert.Equal("E", Astronomy.Direction(91));
        Assert.Equal("SW", Astronomy.Direction(225));
        var events = Astronomy.UpcomingEvents(new DateOnly(2026, 12, 12), 3);
        Assert.Equal(new DateTime(2026, 12, 14), events[0].Date);
        Assert.Equal("Geminids", events[0].Name);
        Assert.All(events.Zip(events.Skip(1)), pair => Assert.True(pair.First.Date <= pair.Second.Date));
    }
}
