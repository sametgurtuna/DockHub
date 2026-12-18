using System.Text.Json.Nodes;
using DockHub.Core.Media;
using DockHub.Core.Settings;

namespace DockHub.Core.Tests;

public class NotchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static MediaInfo Song(string title, bool playing = true) => new()
    {
        HasSession = true,
        Title = title,
        Artist = "Artist",
        AppId = "Spotify.exe",
        Playing = playing,
        Position = TimeSpan.FromSeconds(30),
        Duration = TimeSpan.FromMinutes(3),
        PositionAt = T0,
    };

    [Fact]
    public void Settings_are_1xs_keys_with_1xs_defaults()
    {
        var root = new JsonObject();
        var c = new SharedConfig(root);
        Assert.False(c.MediaNotch);
        Assert.Equal(NotchSize.Medium, c.MediaNotchSize);
        Assert.Equal(NotchStyle.CoverColor, c.MediaNotchStyle);
        Assert.Null(c.MediaNotchDisplay);

        var changed = new List<string>();
        c.Changed += changed.Add;
        c.MediaNotch = true;
        c.MediaNotchSize = NotchSize.Large;
        c.MediaNotchStyle = NotchStyle.Black;
        c.MediaNotchDisplay = @"\\.\DISPLAY2";
        c.MediaNotchDisplay = @"\\.\DISPLAY2";
        Assert.True(root["mediaNotch"]!.GetValue<bool>());
        Assert.Equal("Large", root["mediaNotchSize"]!.GetValue<string>());
        Assert.Equal("Black", root["mediaNotchStyle"]!.GetValue<string>());
        Assert.Equal(@"\\.\DISPLAY2", root["mediaNotchDisplay"]!.GetValue<string>());
        c.MediaNotchDisplay = null;
        Assert.False(root.ContainsKey("mediaNotchDisplay"));
        Assert.Equal(new[] { "mediaNotch", "mediaNotchSize", "mediaNotchStyle", "mediaNotchDisplay", "mediaNotchDisplay" }, changed);
    }

    [Fact]
    public void Reads_what_1x_writes()
    {
        var c = new SharedConfig(new JsonObject { ["mediaNotch"] = true, ["mediaNotchSize"] = "small", ["mediaNotchStyle"] = "Theme" });
        Assert.True(c.MediaNotch);
        Assert.Equal(NotchSize.Small, c.MediaNotchSize);
        Assert.Equal(NotchStyle.Theme, c.MediaNotchStyle);
        Assert.Equal(0.85, NotchRules.Scale(c.MediaNotchSize));
    }

    [Fact]
    public void Shows_while_playing_and_for_a_while_after_a_pause()
    {
        var presence = new NotchPresence();
        var playing = Song("One");
        presence.Update(playing, T0);
        Assert.True(presence.NewTrack);
        Assert.True(presence.Shows(playing, T0, fullscreen: false));
        Assert.False(presence.Shows(playing, T0, fullscreen: true));

        var paused = playing with { Playing = false };
        presence.Update(paused, T0.AddSeconds(5));
        Assert.False(presence.NewTrack);
        Assert.True(presence.Shows(paused, T0.AddSeconds(20), false));
        Assert.Equal(TimeSpan.FromSeconds(15), presence.GoesIn(paused, T0.AddSeconds(20)));
        // A second report while paused doesn't restart the wait.
        presence.Update(paused, T0.AddSeconds(30));
        Assert.False(presence.Shows(paused, T0.AddSeconds(36), false));

        // Playing the same song again is no new song; another one is.
        presence.Update(playing, T0.AddSeconds(60));
        Assert.False(presence.NewTrack);
        Assert.True(presence.Shows(playing, T0.AddSeconds(60), false));
        presence.Update(Song("Two"), T0.AddSeconds(61));
        Assert.True(presence.NewTrack);

        presence.Update(MediaInfo.None, T0.AddSeconds(62));
        Assert.False(presence.Shows(MediaInfo.None, T0.AddSeconds(62), false));
        Assert.Null(presence.GoesIn(MediaInfo.None, T0.AddSeconds(62)));
    }

    [Fact]
    public void Position_moves_on_while_playing_and_stays_in_the_song()
    {
        var song = Song("One");
        Assert.Equal(TimeSpan.FromSeconds(40), song.PositionNow(T0.AddSeconds(10)));
        Assert.Equal(TimeSpan.FromMinutes(3), song.PositionNow(T0.AddHours(1)));
        Assert.Equal(TimeSpan.FromSeconds(30), (song with { Playing = false }).PositionNow(T0.AddSeconds(10)));
        Assert.Equal(40 / 180.0, song.Progress(T0.AddSeconds(10)), 6);
        Assert.Equal(0, (song with { Duration = TimeSpan.Zero }).Progress(T0));
        Assert.Equal("0:40", MediaInfo.Clock(TimeSpan.FromSeconds(40)));
        Assert.Equal("3:07", MediaInfo.Clock(TimeSpan.FromSeconds(187)));
        Assert.Equal("1:02:09", MediaInfo.Clock(new TimeSpan(1, 2, 9)));
    }

    [Fact]
    public void Player_names_are_short()
    {
        Assert.Equal("Spotify", MediaInfo.FriendlyAppName("Spotify.exe"));
        Assert.Equal("Edge", MediaInfo.FriendlyAppName("MSEdge"));
        Assert.Equal("Media Player", MediaInfo.FriendlyAppName("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
        Assert.Equal("foobar2000", MediaInfo.FriendlyAppName(@"C:\Program Files\foobar2000\foobar2000.exe"));
        Assert.Equal("", MediaInfo.FriendlyAppName(null));
    }

    [Fact]
    public void Cover_colors_favor_colorful_pixels()
    {
        // Mostly grey with a red corner: red wins.
        var pixels = new List<byte>();
        for (int i = 0; i < 90; i++) pixels.AddRange(new byte[] { 0x80, 0x80, 0x80, 0xFF });
        for (int i = 0; i < 10; i++) pixels.AddRange(new byte[] { 0x20, 0x20, 0xE0, 0xFF });
        var dominant = CoverColors.Dominant(pixels.ToArray());
        Assert.NotNull(dominant);
        uint c = dominant!.Value;
        Assert.True((c >> 16 & 0xFF) > (c & 0xFF) + 40, $"red should lead: {c:X8}");

        uint dark = CoverColors.Background(c), bright = CoverColors.Accent(c);
        Assert.Equal(0xFFu, dark >> 24);
        Assert.True(Max(dark) <= 0x39, $"dark enough: {dark:X8}");
        Assert.True(Max(bright) >= 0xDF, $"bright: {bright:X8}");
        Assert.Null(CoverColors.Dominant(new byte[] { 1, 2, 3, 0 }));
    }

    private static uint Max(uint c) => Math.Max(c >> 16 & 0xFF, Math.Max(c >> 8 & 0xFF, c & 0xFF));

    [Fact]
    public void The_chosen_player_is_followed_while_it_is_there()
    {
        var sessions = new List<(string Id, bool Playing)> { ("Chrome", false), ("Spotify.exe", true), ("VLC", false) };
        Assert.Equal(2, MediaPlayers.Pick(sessions, windowsCurrent: 0, chosen: "vlc"));
        // Chosen and gone: Windows' current one, then one that plays, then the first.
        Assert.Equal(0, MediaPlayers.Pick(sessions, windowsCurrent: 0, chosen: "Foobar"));
        Assert.Equal(1, MediaPlayers.Pick(sessions, windowsCurrent: -1, chosen: null));
        Assert.Equal(0, MediaPlayers.Pick([("Chrome", false), ("VLC", false)], windowsCurrent: -1, chosen: null));
        Assert.Equal(-1, MediaPlayers.Pick([], windowsCurrent: -1, chosen: "VLC"));
    }

    [Fact]
    public void A_players_audio_is_found_by_its_process_name()
    {
        Assert.True(MediaPlayers.AudioBelongsTo("Spotify", "Spotify.exe"));
        Assert.True(MediaPlayers.AudioBelongsTo("chrome", "Chrome"));
        Assert.True(MediaPlayers.AudioBelongsTo("msedge", "MSEdge"));
        Assert.False(MediaPlayers.AudioBelongsTo("Music.UI", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
        Assert.False(MediaPlayers.AudioBelongsTo("vlc", "Spotify.exe"));
        Assert.False(MediaPlayers.AudioBelongsTo("ab", "abc.exe"));
        Assert.False(MediaPlayers.AudioBelongsTo("Spotify", ""));
    }

    [Fact]
    public void Volume_glyphs_follow_the_level()
    {
        Assert.Equal("\uE74F", MediaPlayers.VolumeGlyph(0.5, muted: true));
        Assert.Equal("\uE74F", MediaPlayers.VolumeGlyph(0, muted: false));
        Assert.Equal("\uE993", MediaPlayers.VolumeGlyph(0.2, muted: false));
        Assert.Equal("\uE994", MediaPlayers.VolumeGlyph(0.5, muted: false));
        Assert.Equal("\uE995", MediaPlayers.VolumeGlyph(0.9, muted: false));
    }

    [Fact]
    public void Lyrics_are_on_unless_1x_turned_them_off()
    {
        var root = new JsonObject();
        var c = new SharedConfig(root);
        Assert.False(c.NotchLyricsOff);
        c.NotchLyricsOff = true;
        Assert.True(root["notchLyricsOff"]!.GetValue<bool>());
        Assert.True(new SharedConfig(new JsonObject { ["notchLyricsOff"] = true }).NotchLyricsOff);
    }

    [Fact]
    public void Notices_and_the_desktop_rule_are_1x_settings()
    {
        var c = new SharedConfig(new JsonObject());
        Assert.False(c.MediaNotchNoActivities);
        Assert.False(c.MediaNotchDesktopOnly);
        var from1x = new SharedConfig(new JsonObject { ["mediaNotchNoActivities"] = true, ["mediaNotchDesktopOnly"] = true });
        Assert.True(from1x.MediaNotchNoActivities);
        Assert.True(from1x.MediaNotchDesktopOnly);
        var changed = new List<string>();
        c.Changed += changed.Add;
        c.MediaNotchDesktopOnly = true;
        Assert.Equal(["mediaNotchDesktopOnly"], changed);
    }

    [Fact]
    public void The_cache_is_in_the_custom_home_or_apart_from_the_roaming_settings()
    {
        var custom = new SettingsPaths("/tmp/dockhub-home");
        Assert.Equal(Path.Combine(custom.Root, "cache"), custom.Cache);
        var split = new SettingsPaths("/tmp/roaming/DockHub", "/tmp/local/DockHub/cache");
        Assert.Equal(Path.GetFullPath("/tmp/local/DockHub/cache"), split.Cache);
    }
}
