using System.Globalization;
using DockHub.Core.Dev;
using Xunit;

namespace DockHub.Core.Tests;

/// <summary>Mirrors macos/Tests/DockHubCoreTests/HomeAssistantDataTests.swift.</summary>
public class HomeAssistantDataTests
{
    private const string States = """
        [{"entity_id":"light.living_room","state":"on","attributes":{"friendly_name":"Living room","brightness":180}},
         {"entity_id":"sensor.outside","state":"7.46","attributes":{"friendly_name":"Outside","unit_of_measurement":"°C","device_class":"temperature"}},
         {"entity_id":"scene.movie","state":"2026-12-15T20:00:00+00:00","attributes":{"friendly_name":"Movie night"}},
         {"entity_id":"zone.home","state":"0","attributes":{"friendly_name":"Home"}},
         {"entity_id":"update.core","state":"off","attributes":{}}]
        """;

    [Fact]
    public void States_are_read_and_sorted_by_name()
    {
        var list = HomeAssistantData.ParseStates(States);
        Assert.Equal(new[] { "Home", "Living room", "Movie night", "Outside", "update.core" }, list.Select(e => e.Name));
        var outside = list.Single(e => e.Id == "sensor.outside");
        Assert.Equal("°C", outside.Unit);
        Assert.Equal("temperature", outside.DeviceClass);
        Assert.Equal("sensor", outside.Domain);
        Assert.Null(HomeAssistantData.ParseState("""{"message":"Entity not found."}"""));
        Assert.Equal("on", HomeAssistantData.ParseState("""{"entity_id":"switch.fan","state":"on","attributes":{}}""")!.State);
    }

    [Fact]
    public void Entities_land_in_groups()
    {
        Assert.Equal(HaGroup.Control, HomeAssistantData.Group("light.kitchen"));
        Assert.Equal(HaGroup.Control, HomeAssistantData.Group("lock.door"));
        Assert.Equal(HaGroup.Scene, HomeAssistantData.Group("scene.movie"));
        Assert.Equal(HaGroup.Scene, HomeAssistantData.Group("script.good_night"));
        Assert.Equal(HaGroup.Sensor, HomeAssistantData.Group("binary_sensor.door"));
        Assert.Equal(HaGroup.Other, HomeAssistantData.Group("update.core"));
        Assert.Equal(HaGroup.Other, HomeAssistantData.Group("nodot"));
        Assert.True(HomeAssistantData.CanTap("scene.movie"));
        Assert.False(HomeAssistantData.CanTap("sensor.outside"));
    }

    [Theory]
    [InlineData("homeassistant.local:8123", "http://homeassistant.local:8123")]
    [InlineData(" https://ha.example.com/ ", "https://ha.example.com")]
    [InlineData("http://192.168.1.5:8123/api/", "http://192.168.1.5:8123")]
    [InlineData("https://example.com/ha/", "https://example.com/ha")]
    [InlineData("ftp://nope", "")]
    [InlineData("", "")]
    public void Addresses_are_cleaned_up(string input, string expected) => Assert.Equal(expected, HomeAssistantData.NormalizeUrl(input));

    [Fact]
    public void A_tap_calls_the_right_service()
    {
        HaEntity E(string id, string state) => new(id, id, state, "", "");
        Assert.Equal(("light", "toggle"), HomeAssistantData.TapService(E("light.a", "on")));
        Assert.Equal(("scene", "turn_on"), HomeAssistantData.TapService(E("scene.a", "x")));
        Assert.Equal(("button", "press"), HomeAssistantData.TapService(E("button.a", "x")));
        Assert.Equal(("lock", "unlock"), HomeAssistantData.TapService(E("lock.a", "locked")));
        Assert.Equal(("lock", "lock"), HomeAssistantData.TapService(E("lock.a", "unlocked")));
        Assert.Equal(("climate", "turn_on"), HomeAssistantData.TapService(E("climate.a", "off")));
        Assert.Equal(("vacuum", "return_to_base"), HomeAssistantData.TapService(E("vacuum.a", "cleaning")));
        Assert.Equal("""{"entity_id":"light.a"}""", HomeAssistantData.ServiceBody("light.a"));
        Assert.Equal("http://h/api/services/light/toggle", HomeAssistantData.ServiceUrl("http://h", "light", "toggle"));
        Assert.Equal("http://h/api/states/sensor.a", HomeAssistantData.StateUrl("http://h", "sensor.a"));
    }

    [Fact]
    public void Values_read_with_their_unit()
    {
        var c = CultureInfo.InvariantCulture;
        Assert.Equal("7.5 °C", HomeAssistantData.ValueText(new("sensor.t", "t", "7.46", "°C", ""), c));
        Assert.Equal("21 °C", HomeAssistantData.ValueText(new("sensor.t", "t", "21.02", "°C", ""), c));
        Assert.Equal("54%", HomeAssistantData.ValueText(new("sensor.h", "h", "54", "%", ""), c));
        Assert.Equal("on", HomeAssistantData.ValueText(new("light.a", "a", "on", "", ""), c));
        Assert.Equal("7,5 °C", HomeAssistantData.ValueText(new("sensor.t", "t", "7.46", "°C", ""), CultureInfo.GetCultureInfo("tr-TR")));
        Assert.True(HomeAssistantData.IsActive(new("cover.a", "a", "open", "", "")));
        Assert.False(HomeAssistantData.IsActive(new("lock.a", "a", "locked", "", "")));
        Assert.True(HomeAssistantData.IsUnavailable(new("light.a", "a", "unavailable", "", "")));
    }

    [Fact]
    public void The_chooser_skips_internal_entities_and_filters()
    {
        var all = HomeAssistantData.ParseStates(States);
        Assert.Equal(new[] { "light.living_room", "scene.movie", "sensor.outside" }, HomeAssistantData.Choosable(all, "").Select(e => e.Id));
        Assert.Equal(new[] { "scene.movie" }, HomeAssistantData.Choosable(all, "movie").Select(e => e.Id));
        Assert.Equal(new[] { "light.living_room" }, HomeAssistantData.Choosable(all, "LIGHT.").Select(e => e.Id));
    }
}
