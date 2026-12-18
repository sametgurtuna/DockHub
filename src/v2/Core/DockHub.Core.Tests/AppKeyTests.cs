using DockHub.Core.Apps;

namespace DockHub.Core.Tests;

public class AppKeyTests
{
    private static readonly AppLookups Lookups = new()
    {
        Shortcut = path => path switch
        {
            @"C:\Links\Notepad.lnk" => new ShortcutTarget(@"C:\Windows\notepad.exe", null, null),
            @"C:\Links\YouTube.lnk" => new ShortcutTarget(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", "--app-id=abc", "Chrome._crx_abcdef"),
            @"C:\Links\Store.lnk" => new ShortcutTarget(null, null, "Microsoft.WindowsStore_8wekyb3d8bbwe!App"),
            _ => null,
        },
        PackageAppId = family => family == "Microsoft.WindowsTerminal_8wekyb3d8bbwe" ? "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" : null,
        IsSquirrelRoot = dir => dir.Equals(@"C:\Users\a\AppData\Local\Discord", StringComparison.OrdinalIgnoreCase),
    };

    [Fact]
    public void A_desktop_app_matches_its_pin_by_executable()
    {
        string pin = AppKey.ForItem(@"C:\Windows\notepad.exe", null, Lookups);
        Assert.Equal("exe:c:\\windows\\notepad.exe", pin);
        Assert.Equal(pin, AppKey.ForWindow(@"C:\WINDOWS\NOTEPAD.EXE", null, packagedWindow: false, 42, Lookups));
        Assert.Equal(pin, AppKey.ForItem(@"C:\Links\Notepad.lnk", null, Lookups));
    }

    [Fact]
    public void Squirrel_apps_match_across_versions_and_launchers()
    {
        const string root = @"C:\Users\a\AppData\Local\Discord";
        string key = AppKey.ForWindow(root + @"\app-1.0.9031\Discord.exe", null, false, 1, Lookups);
        Assert.Equal(key, AppKey.ForWindow(root + @"\app-1.0.9045\Discord.exe", null, false, 1, Lookups));
        Assert.Equal(key, AppKey.ForItem(root + @"\Discord.exe", null, Lookups));
        Assert.Equal(key, AppKey.ForItem(root + @"\Update.exe", "--processStart \"Discord.exe\"", Lookups));
        Assert.Equal(key, AppKey.ForItem(root + @"\Update.exe", "--processStart Discord.exe", Lookups));
    }

    [Fact]
    public void Packaged_apps_are_keyed_by_their_app_id()
    {
        const string exe = @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.21.3231.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe";
        string pin = AppKey.ForItem(AppKey.AppsFolderPrefix + "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, Lookups);
        Assert.Equal("aumid:microsoft.windowsterminal_8wekyb3d8bbwe!app", pin);
        Assert.Equal(pin, AppKey.ForWindow(exe, null, false, 7, Lookups));
        Assert.Equal(pin, AppKey.ForWindow(exe, "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", false, 7));
        Assert.Equal(pin, AppKey.ForItem(exe, null, Lookups));
        // Without a way to ask the package manager, still version independent.
        Assert.Equal(@"exe:msix:microsoft.windowsterminal_8wekyb3d8bbwe\windowsterminal.exe", AppKey.ForWindow(exe, null, false, 7));
    }

    [Fact]
    public void Web_apps_get_their_own_key_not_the_browsers()
    {
        const string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        string youtube = AppKey.ForWindow(chrome, "Chrome._crx_abcdef", packagedWindow: false, 3, Lookups);
        Assert.Equal("aumid:chrome._crx_abcdef", youtube);
        Assert.Equal(youtube, AppKey.ForItem(@"C:\Links\YouTube.lnk", null, Lookups));
        Assert.Equal("exe:" + chrome.ToLowerInvariant(), AppKey.ForWindow(chrome, "Chrome", false, 4, Lookups));
    }

    [Fact]
    public void Shortcuts_to_store_apps_and_unknown_things_get_sensible_keys()
    {
        Assert.Equal("aumid:microsoft.windowsstore_8wekyb3d8bbwe!app", AppKey.ForItem(@"C:\Links\Store.lnk", null, Lookups));
        Assert.Equal(@"path:c:\links\other.lnk", AppKey.ForItem(@"C:\Links\Other.lnk", null, Lookups));
        Assert.Equal(@"path:d:\notes", AppKey.ForItem(@"D:\Notes", null));
        Assert.Equal("hwnd:99", AppKey.ForWindow(null, null, false, 99));
        Assert.False(AppKey.IsApp("hwnd:99"));
        Assert.True(AppKey.IsApp("exe:c:\\a.exe"));
        Assert.Equal("app!id", AppKey.AppIdOf("aumid:app!id"));
        Assert.Null(AppKey.AppIdOf("exe:c:\\a.exe"));
    }

    [Fact]
    public void Windows_paths_are_taken_apart_on_any_os()
    {
        Assert.Equal(@"C:\Windows", AppPaths.Directory(@"C:\Windows\notepad.exe"));
        Assert.Equal("notepad.exe", AppPaths.FileName(@"C:\Windows\notepad.exe"));
        Assert.Equal("notepad", AppPaths.FileNameWithoutExtension(@"C:\Windows\notepad.exe"));
        Assert.Equal("", AppPaths.Directory("notepad.exe"));
        Assert.Null(AppPaths.ParseSquirrel(@"C:\Apps\app-store\x.exe"));
        Assert.Equal((@"C:\S", @"bin\x.exe"), AppPaths.ParseSquirrel(@"C:\S\app-2.1.0-beta\bin\x.exe"));
    }
}

public class RunningAppsTests
{
    private static OpenWindow W(nint handle, string key, bool active = false, string? exe = null) =>
        new(handle, key, "Window " + handle, Active: active, Exe: exe);

    private static (string, IReadOnlyList<string>) P(string id, params string[] keys) => (id, keys);

    [Fact]
    public void Windows_are_grouped_by_app_in_the_order_apps_were_first_seen()
    {
        var running = new RunningApps();
        Assert.Equal(RunningChange.Apps, running.Update([W(1, "exe:b"), W(2, "exe:a"), W(3, "exe:b")]));
        Assert.Equal(["exe:b", "exe:a"], running.Apps.Select(a => a.Key));
        Assert.Equal(2, running.Find("exe:b")!.Windows.Count);

        // A window more in a running app is not a new app.
        Assert.Equal(RunningChange.Windows, running.Update([W(1, "exe:b"), W(2, "exe:a"), W(3, "exe:b"), W(4, "exe:a")]));
        Assert.Equal(RunningChange.None, running.Update([W(1, "exe:b"), W(2, "exe:a"), W(3, "exe:b"), W(4, "exe:a")]));

        // A closed app goes, and comes back at the end when it opens again.
        Assert.Equal(RunningChange.Apps, running.Update([W(2, "exe:a")]));
        running.Update([W(2, "exe:a"), W(5, "exe:b")]);
        Assert.Equal(["exe:a", "exe:b"], running.Apps.Select(a => a.Key));
    }

    [Fact]
    public void The_active_window_is_the_one_a_click_brings_back()
    {
        var running = new RunningApps();
        running.Update([W(1, "exe:a", exe: @"C:\Tools\Paint.exe"), W(2, "exe:a", active: true)]);
        var app = running.Find("exe:a")!;
        Assert.True(app.Active);
        Assert.Equal(2, app.Primary!.Handle);
        Assert.Equal("Paint", app.Title);
        running.Update([W(1, "exe:a"), W(2, "exe:a")]);
        Assert.False(running.Find("exe:a")!.Active);
        Assert.Equal(1, running.Find("exe:a")!.Primary!.Handle);
    }

    [Fact]
    public void Pins_show_as_running_and_the_rest_follow_unpinned()
    {
        var running = new RunningApps();
        running.Update([W(1, "exe:c"), W(2, "exe:a"), W(3, "aumid:store"), W(4, "exe:b")]);
        var match = RunningMatch.Of([P("pin-a", "exe:a"), P("group-1", "aumid:store"), P("pin-x", "exe:x"), P("pin-a2", "exe:a")], running.Apps);
        Assert.Equal("exe:a", match.ByItem["pin-a"].Key);
        Assert.Equal("aumid:store", match.ByItem["group-1"].Key);
        Assert.Equal("exe:a", match.ByItem["pin-a2"].Key);
        Assert.False(match.ByItem.ContainsKey("pin-x"));
        Assert.Equal(["exe:c", "exe:b"], match.Unpinned.Select(a => a.Key));
    }

    [Fact]
    public void Windows_that_name_an_app_id_match_pins_of_it()
    {
        // Edge's windows are keyed by msedge.exe but name "MSEdge"; the default dock pins shell:AppsFolder\MSEdge.
        var running = new RunningApps();
        running.Update([new OpenWindow(1, @"exe:c:\edge\msedge.exe", "Edge", AppId: "MSEdge"), new OpenWindow(2, "exe:c:\\x.exe", "X", AppId: "Other")]);
        var match = RunningMatch.Of([P("edge", AppKey.ForItem(@"shell:AppsFolder\MSEdge", null)), P("x", "exe:c:\\x.exe")], running.Apps);
        Assert.Equal(@"exe:c:\edge\msedge.exe", match.ByItem["edge"].Key);
        Assert.Empty(match.Unpinned);
    }

    [Fact]
    public void A_pinned_inbox_stub_matches_the_store_app_it_starts()
    {
        var keys = AppKey.AllForItem(@"C:\Windows\System32\notepad.exe", null);
        Assert.Equal([@"exe:c:\windows\system32\notepad.exe", "aumid:microsoft.windowsnotepad_8wekyb3d8bbwe!app"], keys);
        Assert.Single(AppKey.AllForItem(@"C:\Tools\notepad.exe", null));

        var running = new RunningApps();
        running.Update([new OpenWindow(1, "aumid:microsoft.windowsnotepad_8wekyb3d8bbwe!app", "Untitled")]);
        Assert.True(RunningMatch.Of([("np", keys)], running.Apps).ByItem.ContainsKey("np"));
    }
}

public class AppBadgeTests
{
    [Theory]
    [InlineData("(3) Inbox - Mail", "3")]
    [InlineData("Chat [12+]", "12+")]
    [InlineData("Discord (120)", "120")]
    [InlineData("5", "5")]
    public void Counts_come_from_titles(string title, string count)
    {
        var badge = AppBadge.FromTitles([title]);
        Assert.Equal(count, badge.Count);
        Assert.True(badge.Shown);
    }

    [Fact]
    public void Marked_titles_get_a_dot_and_plain_ones_nothing()
    {
        Assert.True(AppBadge.FromTitles(["*notes.txt - Notepad"]).Dot);
        Assert.True(AppBadge.FromTitles(["Slack • General"]).Dot);
        Assert.False(AppBadge.FromTitles(["Windows 11 (version 24H2) notes"]).Shown);
        Assert.False(AppBadge.FromTitles(["Document1 - Word", null, ""]).Shown);
        Assert.Equal("2", AppBadge.FromTitles(["*draft", "(2) Inbox"]).Count);
    }
}

