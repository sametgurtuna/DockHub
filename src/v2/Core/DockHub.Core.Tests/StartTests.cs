using DockHub.Core.Start;

namespace DockHub.Core.Tests;

public class StartTests
{
    private static StartApp A(string name, string launch) => new(name, launch, StartCategories.Of(name, launch));

    [Theory]
    [InlineData("Visual Studio Code", @"C:\Users\x\AppData\Local\Programs\Microsoft VS Code\Code.exe", StartCategory.Development)]
    [InlineData("Spotify", @"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", StartCategory.Media)]
    [InlineData("Steam", @"C:\Program Files (x86)\Steam\steam.exe", StartCategory.Games)]
    [InlineData("Discord", @"C:\x\Discord\Update.exe", StartCategory.Communication)]
    [InlineData("Microsoft Edge", @"shell:AppsFolder\MSEdge", StartCategory.Internet)]
    [InlineData("Task Manager", @"C:\Windows\system32\taskmgr.exe", StartCategory.System)]
    [InlineData("Word", @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", StartCategory.Productivity)]
    [InlineData("Blender 4.2", @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", StartCategory.Creative)]
    [InlineData("Zxq", @"C:\zxq.exe", StartCategory.Other)]
    public void Apps_fall_into_categories(string name, string launch, StartCategory category) =>
        Assert.Equal(category, StartCategories.Of(name, launch));

    [Fact]
    public void Matches_score_as_1x_launcher_did_with_initials()
    {
        Assert.Equal(100, StartMatch.Score("Visual Studio Code", null, "vis"));
        Assert.Equal(80, StartMatch.Score("Visual Studio Code", null, "code"));
        Assert.Equal(60, StartMatch.Score("Notepad", null, "pad"));
        Assert.Equal(70, StartMatch.Score("Visual Studio Code", null, "vsc"));
        Assert.Equal(45, StartMatch.Score("Steam", "Games", "game"));
        Assert.Equal(30, StartMatch.Score("Notepad", null, "ntp"));
        Assert.Equal(0, StartMatch.Score("Notepad", null, "xyz"));
        Assert.Equal(1, StartMatch.Score("Notepad", null, " "));
        Assert.Equal(100, StartMatch.Score("Çizim", null, "ciz"));
        Assert.Equal(100, StartMatch.Score("Isparta", null, "ıs"));
        Assert.Equal(100, StartMatch.Score("İzmir", null, "iz"));
    }

    [Fact]
    public void Usage_fades_with_time_and_frequent_follows_it()
    {
        var usage = new Dictionary<string, double>();
        var last = default(DateTimeOffset);
        var t0 = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 4; i++) StartUsage.Opened(usage, "old", t0, ref last);
        StartUsage.Opened(usage, "new", t0 + TimeSpan.FromDays(28), ref last);
        StartUsage.Opened(usage, "new", t0 + TimeSpan.FromDays(28), ref last);
        Assert.Equal(1.0, usage["old"], 3);
        Assert.Equal(2.0, usage["new"], 3);
        var apps = new[] { A("Old", "old"), A("New", "new"), A("Never", "never") };
        Assert.Equal(["New", "Old"], StartUsage.Frequent(usage, apps, 5).Select(a => a.Name));
        // Long unused: gone from the counts.
        StartUsage.Opened(usage, "new", t0 + TimeSpan.FromDays(200), ref last);
        Assert.False(usage.ContainsKey("old"));
    }

    [Fact]
    public void Search_puts_the_best_match_first_and_used_apps_ahead_on_ties()
    {
        var apps = new[] { A("Notepad", @"c:\notepad.exe"), A("Notepad++", @"c:\npp.exe"), A("OneNote", @"c:\onenote.exe"), A("Paint", @"c:\mspaint.exe") };
        var none = new Dictionary<string, double>();
        Assert.Equal(["Notepad", "Notepad++"], StartSearch.Apps("note", apps, none).Take(2).Select(a => a.Name));
        var used = new Dictionary<string, double> { [apps[1].Id] = 3 };
        Assert.Equal("Notepad++", StartSearch.Apps("note", apps, used)[0].Name);
        Assert.Empty(StartSearch.Apps("zzz", apps, none));
        var groups = StartSearch.ByCategory(apps);
        Assert.Equal(groups.Select(g => g.Category).OrderBy(c => c), groups.Select(g => g.Category));
    }

    [Fact]
    public void Ids_ignore_case()
    {
        Assert.Equal(A("X", @"C:\X.exe").Id, A("X", @"c:\x.EXE").Id);
    }
}

public class StartQueryTests
{
    private static readonly StartApp[] Apps =
    [
        new("Notepad", @"C:\Windows\notepad.exe", StartCategory.System),
        new("Inno Setup Compiler", @"C:\Inno\Compil32.exe", StartCategory.Other),
        new("Voice access", @"shell:AppsFolder\VoiceAccess", StartCategories.Of("Voice access", "shell:AppsFolder\\VoiceAccess")),
    ];

    private static IReadOnlyList<StartHit> Find(string query, bool turkish = false) =>
        StartQuery.Instant(query, Apps, new Dictionary<string, double>(), [new StartEntry("look", "DockHub: Look", "theme glass")], [], turkish);

    [Fact]
    public void A_good_match_drops_the_loose_ones()
    {
        var hits = Find("note");
        Assert.Equal("Notepad", hits[0].Title);
        Assert.DoesNotContain(hits, h => h.Title == "Inno Setup Compiler");
    }

    [Fact]
    public void A_calculation_comes_first()
    {
        var hit = Find("2+3*4")[0];
        Assert.Equal(StartHitKind.Calculation, hit.Kind);
        Assert.Equal("14", hit.Target);
    }

    [Fact]
    public void A_conversion_comes_first() => Assert.Equal(StartHitKind.Conversion, Find("10 km to mi")[0].Kind);

    [Fact]
    public void Windows_settings_are_found_in_both_languages()
    {
        Assert.Contains(Find("wallpaper"), h => h.Kind == StartHitKind.WindowsSetting && h.Target == "ms-settings:personalization-background");
        var turkish = Find("duvar kağıdı", turkish: true);
        Assert.Contains(turkish, h => h.Title == "Arka plan");
    }

    [Fact]
    public void DockHub_pages_are_found_by_their_words() =>
        Assert.Contains(Find("glass"), h => h.Kind == StartHitKind.DockHubPage && h.Target == "look");

    [Fact]
    public void Nothing_typed_finds_nothing() => Assert.Empty(Find("  "));

    [Fact]
    public void Files_merge_by_score()
    {
        var merged = StartQuery.Merge(Find("note"), [new StartHit(StartHitKind.File, "notes.txt", @"C:\Users\a", @"C:\Users\a\notes.txt", 95)]);
        Assert.Equal("Notepad", merged[0].Title);
        Assert.Equal("notes.txt", merged[1].Title);
    }

    [Fact]
    public void Voice_access_is_not_an_office_app() => Assert.NotEqual(StartCategory.Productivity, Apps[2].Category);

    [Fact]
    public void The_web_search_link_escapes_the_text() =>
        Assert.Equal("https://www.google.com/search?q=a%26b%20c", StartQuery.WebSearch(" a&b c "));
}
