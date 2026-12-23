using DockHub.Core.Automations;
using DockHub.Core.Focus;
using DockHub.Core.Scenes;
using DockHub.Core.Settings;
using DockHub.Core.Windowing;

namespace DockHub.Core.Tests;

public class FocusRulesTests
{
    [Fact]
    public void Lists_are_split_and_cleaned()
    {
        Assert.Equal(new[] { "discord", "steam", "Spotify" }, FocusRules.ParseList(" discord, steam;\nSpotify ,, Discord "));
        Assert.Empty(FocusRules.ParseList(null));
        Assert.Equal("a, b", FocusRules.JoinList(new[] { "a", "b" }));
    }

    [Fact]
    public void Apps_match_by_executable_name()
    {
        var apps = new[] { "Discord.exe", "steam" };
        Assert.True(FocusRules.IsBlockedApp("discord", apps));
        Assert.True(FocusRules.IsBlockedApp(@"C:\Games\Steam\steam.exe", apps));
        Assert.False(FocusRules.IsBlockedApp("code", apps));
        Assert.False(FocusRules.IsBlockedApp("discord", null));
    }

    [Theory]
    [InlineData("https://www.youtube.com/feed", "youtube")]
    [InlineData("youtube.com", "youtube")]
    [InlineData("Reddit", "Reddit")]
    [InlineData("x.com", "x.com")]
    [InlineData("news.ycombinator.com", "news")]
    public void Sites_become_the_word_titles_show(string site, string word)
        => Assert.Equal(word, FocusRules.SiteWord(site));

    [Fact]
    public void Sites_match_only_in_browsers()
    {
        var sites = new[] { "youtube.com", "Reddit" };
        Assert.Equal("youtube.com", FocusRules.BlockedSite("chrome", "lofi beats - YouTube - Google Chrome", sites));
        Assert.Equal("Reddit", FocusRules.BlockedSite("msedge", "r/dotnet - reddit - Microsoft Edge", sites));
        Assert.Null(FocusRules.BlockedSite("chrome", "Docs - Google Chrome", sites));
        // A video player called "YouTube notes" isn't a browser.
        Assert.Null(FocusRules.BlockedSite("notepad", "YouTube notes.txt - Notepad", sites));
    }
}

public class ScreenTimeLogTests
{
    private static readonly DateTime Today = new(2026, 12, 12, 15, 0, 0);

    [Fact]
    public void Time_adds_up_per_app_and_day()
    {
        var log = new ScreenTimeLog();
        log.Add(Today, "code", 600);
        log.Add(Today, "code", 300);
        log.Add(Today, "chrome", 120);
        log.Add(Today, ScreenTimeLog.FocusKey, 900);
        log.Add(Today.AddDays(-1), "chrome", 2000);
        log.Add(Today, "ignored", 0);

        Assert.Equal(1020, log.Total(Today));
        Assert.Equal(900, log.Focus(Today));
        Assert.Equal(new[] { ("code", 900), ("chrome", 120) }, log.Apps(Today, Today));
        Assert.Equal("chrome", log.Apps(Today.AddDays(-6), Today)[0].App);

        var week = log.Week(Today);
        Assert.Equal(7, week.Count);
        Assert.Equal(Today.Date, week[^1].Day);
        Assert.Equal(2000, week[^2].Seconds);
    }

    [Fact]
    public void Old_days_and_unused_names_are_forgotten()
    {
        var log = new ScreenTimeLog();
        log.Add(Today.AddDays(-ScreenTimeLog.KeepDays), "old", 60);
        log.Add(Today.AddDays(-(ScreenTimeLog.KeepDays - 1)), "kept", 60);
        log.Names["old"] = "Old app";
        log.Names["kept"] = "Kept app";

        Assert.True(log.Prune(Today));
        Assert.Single(log.Days);
        Assert.Equal("Kept app", log.NameOf("kept"));
        Assert.Equal("old", log.NameOf("old"));
        Assert.False(log.Prune(Today));
    }
}
