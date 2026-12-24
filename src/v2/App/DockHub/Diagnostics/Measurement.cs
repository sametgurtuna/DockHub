using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Input;
using DockHub.Core.Hosting;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Windowing;

namespace DockHub.Diagnostics;

/// <summary>
/// --measure: a fixed, repeatable run for CI and for comparing machines. Startup, screenshots of every glass, both
/// themes and the side edges over a colorful background (with --screenshots), the widget process crashed and hung,
/// ten idle seconds, then the report is written and DockHub exits. --quick: startup, one screenshot, the report.
/// </summary>
internal sealed class Measurement(AppHost host, string path, string? screenshotDir, bool quick, string? part = null)
{
    private TestBackground? _background;

    public async Task RunAsync()
    {
        var result = new JsonObject();
        var dock = host.Dock;
        try
        {
            if (await Task.WhenAny(dock.FirstFrameShown, Task.Delay(TimeSpan.FromSeconds(20))) != dock.FirstFrameShown)
                result["warning"] = "no frame within 20 s";
            result["ownStartupMs"] = Program.SinceMain.ElapsedMilliseconds;
            await Until(() => host.Widgets.State == HostState.Running && dock.WidgetRebuilds > 0, TimeSpan.FromSeconds(15));
            result["widgetsShownMs"] = Program.SinceMain.ElapsedMilliseconds;
            await Task.Delay(1500);

            if (screenshotDir is not null)
            {
                Directory.CreateDirectory(screenshotDir);
                _background = new TestBackground();
                _background.Show();
                await Task.Delay(1500);
                if (quick)
                {
                    Shot("dock-migrated");
                }
                else
                {
                    ShotScreen("screen");
                    // The plain dock, before the tour opens menus, groups, settings and previews (each loads more of
                    // WinUI, which stays loaded): workingSetMb at the end is after all of them.
                    result["workingSetBeforeTourMb"] = Math.Round(Environment.WorkingSet / 1048576.0, 1);
                    if (part != "features") await ShellTour();
                    if (part != "shell") await FeatureTour();
                }
                _background.Close();
                _background = null;
            }

            if (!quick)
            {
                // Idle first, while the widget process is settled: right after a restart its start-up would count.
                // The screenshots' last change (the edge back to the bottom) reloads icons: let that finish first.
                await Task.Delay(5000);
                if (part != "features") await Idle(result);
                host.Widgets.Fault("crash");
                await Until(() => host.Widgets.RecoveryMs.ContainsKey("crash"), TimeSpan.FromSeconds(10));
                host.Widgets.Fault("hang");
                await Until(() => host.Widgets.RecoveryMs.ContainsKey("hang"), TimeSpan.FromSeconds(10));
                await Task.Delay(1500);
            }
            result["taskbarHiddenWhileRunning"] = host.Taskbar.IsHidden;
            if (_running.Count > 0) result["runningWhileTesting"] = new JsonArray([.. _running.Select(r => (JsonNode)r)]);
            if (_autoHide is not null) result["autoHide"] = _autoHide;
            if (_stripLost is not null) result["warning"] = $"The dock's strip at the screen edge was not reserved after: {_stripLost}";
            if (_group is not null) result["group"] = _group;
            if (_drop is not null) result["drop"] = _drop;
            if (_settings is not null) result["settings"] = _settings;
            if (_accent is not null) result["accent"] = _accent;
            if (_refraction is not null) result["refraction"] = _refraction;
            if (_preview is not null) result["preview"] = _preview;
            if (_keyboard is not null) result["keyboard"] = _keyboard;
            if (_notch is not null) result["notch"] = _notch;
            if (_indicator is not null) result["indicator"] = _indicator;
            if (_controlCenter is not null) result["controlCenter"] = _controlCenter;
            if (_notifications is not null) result["notifications"] = _notifications;
            if (_workspaces is not null) result["workspaces"] = _workspaces;
            if (_phone is not null) result["phone"] = _phone;
            if (_tray is not null) result["tray"] = _tray;
            if (_desktop is not null) result["desktopWidgets"] = _desktop;
            if (_routines is not null) result["routines"] = _routines;
            if (_extras is not null) result["extras"] = _extras;
            if (_plugins is not null) result["plugins"] = _plugins;
            if (_webWidgets is not null) result["webWidgets"] = _webWidgets;
            if (_languages is not null) result["languages"] = _languages;
            if (_tour is not null) result["tour"] = _tour;
            if (_voice is not null) result["voice"] = _voice;
            if (_startMenu is not null) result["startMenu"] = _startMenu;
            if (_assistant is not null) result["assistant"] = _assistant;
            if (_topBar is not null) result["topBar"] = _topBar;
            if (_widgets is not null) result["widgets"] = _widgets;
            if (_displayDocks is not null) result["displayDocks"] = _displayDocks;
            if (_snap is not null) result["snap"] = _snap;
            if (_zones is not null) result["zones"] = _zones;
            if (_labels.Count > 0) result["labels"] = new JsonArray([.. _labels.Select(l => (JsonNode)l)]);
            foreach (var (key, value) in Report.Build(host)) result[key] = value?.DeepClone();
            if (!quick)
            {
                // What Task Manager shows once DockHub has given back what start-up left behind (as it does by itself
                // two minutes after start). workingSetMb above is before.
                IdleMemory.Trim("measurement");
                await Task.Delay(1000);
                result["workingSetTrimmedMb"] = Math.Round(Environment.WorkingSet / 1048576.0, 1);
            }
        }
        catch (Exception e)
        {
            result["error"] = e.ToString();
            Log.Error("measurement", e);
        }
        _background?.Close();
        await File.WriteAllTextAsync(path, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        host.Exit("measurement done");
    }

    /// <summary>The dock itself and what stands around it. The build runs this and <see cref="FeatureTour"/> on two machines at once.</summary>
    private async Task ShellTour()
    {
        var dock = host.Dock;
        var shared = host.Shared;
        foreach (var glass in Enum.GetValues<GlassKind>())
        {
            host.SetGlass(glass);
            await Task.Delay(1200);
            Shot($"dock-{glass.ToString().ToLowerInvariant()}");
        }
        host.SetGlass(GlassKind.Shaped);
        await Task.Delay(600);
        dock.SimulateHover(2);
        await Task.Delay(900);
        Shot("dock-shaped-magnified");
        _labels.Add($"pin: {dock.LabelText ?? "(none)"}");
        dock.EndHover();
        await Task.Delay(800);

        // 1.x's refraction, for two seconds; the dock is out of screen copies meanwhile, so its last frame is held for the picture.
        shared.LiquidRefraction = true;
        await Task.Delay(2000);
        _refraction = dock.RefractionState;
        dock.HoldRefraction();
        await Task.Delay(300);
        Shot("dock-refraction");
        shared.LiquidRefraction = false;
        await Task.Delay(300);
        _refraction += ", after: " + dock.RefractionState;

        var theme = shared.Theme;
        shared.Theme = ThemePreference.Light;
        await Task.Delay(900);
        Shot("dock-light");
        shared.Theme = theme;

        // The accent color: 1.x's themeAccent, in each theme's shade, and Windows' own while none is chosen.
        try
        {
            var parts = new List<string> { $"windows: {DockHub.Core.Design.Accents.Format(dock.Palette.Accent)}" };
            shared.ThemeAccent = "#FF7EB6";
            await Task.Delay(700);
            parts.Add($"pink dark: {DockHub.Core.Design.Accents.Format(dock.Palette.Accent)}");
            if (host.Notch is { } notch) parts.Add($"notch: {DockHub.Core.Design.Accents.Format(notch.Accent)}");
            Shot("dock-accent");
            // The settings take the accent too: their switches and sliders, and the chosen swatch.
            if (DockHub.Settings.SettingsWindow.Open(host, "look") is { } look)
            {
                await Task.Delay(1500);
                var position = look.Window.AppWindow.Position;
                var size = look.Window.AppWindow.Size;
                Save("settings-accent", new Win32.RECT { Left = position.X, Top = position.Y, Right = position.X + size.Width, Bottom = position.Y + size.Height });
                look.Close();
                await Task.Delay(500);
            }
            shared.Theme = ThemePreference.Light;
            await Task.Delay(700);
            parts.Add($"pink light: {DockHub.Core.Design.Accents.Format(dock.Palette.Accent)}");
            shared.Theme = theme;
            shared.ThemeAccent = null;
            await Task.Delay(700);
            if (host.Notch is { } after) parts.Add($"notch after: {DockHub.Core.Design.Accents.Format(after.Accent)}");
            parts.Add($"back to windows: {DockHub.Core.Design.Accents.Format(dock.Palette.Accent)}, written: {shared.ThemeAccent ?? "none"}");
            _accent = string.Join(", ", parts);
        }
        catch (Exception e)
        {
            _accent = "failed: " + e.Message;
            Log.Error("measurement: accent", e);
        }

        shared.Size = DockSize.Large;
        shared.Layout = DockLayout.Attached;
        await Task.Delay(1000);
        Shot("dock-large-attached");
        shared.Size = DockSize.Small;
        shared.Layout = DockLayout.Floating;

        shared.Edge = DockEdge.Left;
        await Task.Delay(1500);
        ShotScreen("screen-left");
        shared.Edge = DockEdge.Bottom;
        await Task.Delay(1500);

        await RunningApps();
        try
        {
            await Group();
        }
        catch (Exception e)
        {
            _group = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: group", e);
        }
        await PinByDrop();
        await SettingsPages();
        await TourTest();
        await TrayTest();
        await DesktopTest();
        await Keyboard();
        await NotchTest();
        await SideIndicatorTest();
        await ControlCenterTest();
        await NotificationsTest();
        await WorkspacesTest();
        await PhoneTest();
        await VoiceTest();
    }

    /// <summary>Plugins, HTML widgets, languages, the Start menu, the top bar and the widgets.</summary>
    private async Task FeatureTour()
    {
        void Area(string after)
        {
            var area = host.Dock.WorkArea;
            if (host.Dock.Reserving && host.Dock.EdgeOf == DockEdge.Bottom && area.Y + area.Height > host.Dock.WindowRect.Y + host.Dock.WindowRect.Height / 2) _stripLost ??= after;
            Log.Info($"measurement: work area after {after}: {area.X},{area.Y} {area.Width}x{area.Height}, strip {host.Dock.Reserving}");
        }
        Area("start");
        // The bar and the pet first: they need the strip at the screen's edge.
        await TopBarTest();
        Area("top bar");
        await PluginTest();
        Area("plugins");
        await WebWidgetTest();
        Area("web widgets");
        await LanguageTest();
        Area("languages");
        await StartMenuTest();
        Area("start menu");
        await AssistantTest();
        Area("assistant");
        await WidgetsTest();
        Area("widgets");
        await DisplayDocksTest();
        Area("display docks");
        await AutoHide();
        Area("auto-hide");
    }

    /// <summary>The settings window, page by page.</summary>
    private async Task SettingsPages()
    {
        try
        {
            var window = DockHub.Settings.SettingsWindow.Open(host);
            if (window is null)
            {
                _settings = "not opened: control styles missing";
                return;
            }
            await Task.Delay(1200);
            foreach (string page in new[] { "dock", "items", "look", "behavior", "keyboard", "assistant", "workspaces", "windows", "automations", "focus", "phone", "designer", "about" })
            {
                window.Show(page);
                await Task.Delay(700);
                if (page == "automations")
                {
                    window.TryAutomation(3);
                    await Task.Delay(500);
                }
                if (page == "designer")
                {
                    // A store design opened in the designer: its address is read for real and the preview draws it.
                    var iss = DockHub.Core.Designer.WidgetDesign.From(System.Text.Json.Nodes.JsonNode.Parse(
                        """{"name":"ISS","url":"https://api.wheretheiss.at/v1/satellites/25544","glyph":"E909","lines":[{"text":"{latitude|0.0}, {longitude|0.0}"},{"kind":"spark","text":"{velocity}"}]}"""), out _)!;
                    window.TryDesign(iss);
                    await Until(() => window.DesignerSummary.Contains("read:", StringComparison.Ordinal) || window.DesignerSummary.Contains("problem:", StringComparison.Ordinal), TimeSpan.FromSeconds(8));
                    await Task.Delay(500);
                    _designer = window.DesignerSummary;
                }
                var position = window.Window.AppWindow.Position;
                var size = window.Window.AppWindow.Size;
                Save("settings-" + page, new Win32.RECT { Left = position.X, Top = position.Y, Right = position.X + size.Width, Bottom = position.Y + size.Height });
            }
            window.Close();
            _settings = "thirteen pages shown; designer: " + (_designer ?? "(none)");
        }
        catch (Exception e)
        {
            _settings = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: settings", e);
        }
        await Task.Delay(600);
    }

    private string? _settings;

    private string? _designer;

    private string? _accent;
    private string? _refraction;

    /// <summary>
    /// The "Move focus to the dock" shortcut typed as a user would, two Rights, then Esc. Its default (Win+Alt+T, 1.x's)
    /// may be held by another app (on the CI machine it is: Game Bar uses it), so a free one is set for the test and
    /// the default comes back after. Typed keys reach global shortcuts; the Win+number hook ignores typed keys by
    /// design, so only its state is reported.
    /// </summary>
    private async Task Keyboard()
    {
        var dock = host.Dock;
        try
        {
            host.Shared.SetHotkey(HotkeyActions.FocusDock, Hotkey.Parse("Ctrl+Alt+Shift+F11"));
            await Task.Delay(300);
            Type(0x11 /* Ctrl */, 0x12 /* Alt */, 0x10 /* Shift */, 0x7A /* F11 */);
            await Until(() => dock.InKeyboardMode, TimeSpan.FromSeconds(3));
            bool entered = dock.InKeyboardMode;
            string? first = entered ? dock.LabelText : null;
            if (entered)
            {
                Type(0x27);
                await Task.Delay(250);
                Type(0x27);
                await Task.Delay(700);
                Shot("dock-keyboard");
            }
            // Typed Win keys don't reach the hook (by design): the numbers are shown as if Win were held.
            dock.ShowNumbers(true);
            await Task.Delay(300);
            Shot("dock-numbers");
            dock.ShowNumbers(false);
            string? moved = dock.InKeyboardMode ? dock.LabelText : null;
            Type(0x1B);
            await Until(() => !dock.InKeyboardMode, TimeSpan.FromSeconds(2));
            _keyboard = $"shortcut entered: {entered}, first: {first ?? "(none)"}, after two Rights: {moved ?? "(none)"}, Esc left: {!dock.InKeyboardMode}, Win+number hook: {dock.WinNumbersOn}";
        }
        catch (Exception e)
        {
            _keyboard = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: keyboard", e);
        }
        finally
        {
            dock.LeaveKeyboardMode(restore: false);
            host.Shared.ResetHotkey(HotkeyActions.FocusDock);
        }
        await Task.Delay(500);
    }

    /// <summary>Presses the keys in order and lets them go in reverse, as a hand would.</summary>
    private static void Type(params byte[] keys)
    {
        foreach (byte key in keys) Win32.keybd_event(key, 0, 0, 0);
        for (int i = keys.Length - 1; i >= 0; i--) Win32.keybd_event(keys[i], 0, Win32.KEYEVENTF_KEYUP, 0);
    }

    private string? _keyboard;

    /// <summary>
    /// 1.x's media notch, turned on for the test: the media sessions Windows reports, then a made-up song (CI plays
    /// nothing) through the three views, and the notch going away when the song does.
    /// </summary>
    private async Task NotchTest()
    {
        var shared = host.Shared;
        bool was = shared.MediaNotch;
        var parts = new List<string>();
        try
        {
            shared.MediaNotch = true;
            await Task.Delay(1500);
            if (host.Notch is not { } notch)
            {
                _notch = "not made";
                return;
            }
            parts.Add($"sessions: {host.Media?.SessionCount ?? 0} ({host.Media?.Problem ?? "read"})");
            var song = new Core.Media.MediaInfo
            {
                HasSession = true,
                Title = "Night Drive",
                Artist = "The Test Pattern",
                Album = "DockHub 2.0",
                AppId = "Spotify.exe",
                Playing = true,
                CanPlayPause = true,
                CanNext = true,
                CanPrevious = true,
                Position = TimeSpan.FromSeconds(72),
                Duration = TimeSpan.FromSeconds(214),
                PositionAt = DateTimeOffset.Now,
                Cover = TestCover(),
            };
            notch.Simulate(song);
            await Task.Delay(1000);
            parts.Add($"new song opens {notch.State}");
            ShotNotch("notch-compact", notch);
            notch.ShowView(Core.Media.NotchState.Collapsed);
            await Task.Delay(900);
            var collapsed = notch.PillRect;
            ShotNotch("notch-collapsed", notch);
            notch.ShowView(Core.Media.NotchState.Expanded);
            await Task.Delay(1000);
            var expanded = notch.PillRect;
            ShotNotch("notch-expanded", notch);
            parts.Add($"collapsed {collapsed.Width}x{collapsed.Height}, expanded {expanded.Width}x{expanded.Height} at {expanded.X},{expanded.Y}");
            parts.Add($"cover: {notch.HasCover}, pill 0x{notch.PillColor:X8}, volume {notch.VolumeText}");

            // Made-up timed lyrics around the made-up song's 1:12, and two players: the pill grows for three lines.
            var lyrics = Core.Media.Lyrics.ParseLrc("""
                [01:02.00]Streetlights hum a quiet tune
                [01:06.00]Headlights trace the empty road
                [01:10.00]The radio keeps us awake
                [01:14.00]Night drive, night drive
                [01:18.00]Until the morning finds us
                """);
            notch.SimulateExtras(lyrics, players: 2);
            await Task.Delay(1200);
            var withLyrics = notch.PillRect;
            var (line, lines, lyricsShown) = notch.LyricsState;
            parts.Add($"lyrics: shown {lyricsShown}, line {line + 1} of {lines} lit, pill {withLyrics.Width}x{withLyrics.Height}, player list {notch.PlayerListShown}");
            ShotNotch("notch-lyrics", notch);
            notch.SimulateExtras(Core.Media.Lyrics.None, players: 1);

            // Notices: the CI machine plugs nothing in, so made-up ones go the way a device's would.
            notch.ShowView(Core.Media.NotchState.Collapsed);
            await Task.Delay(700);
            parts.Add($"notices watch {notch.NoticesState}");
            notch.SimulateNotice(new Core.Media.DeviceNotice(Core.Media.NoticeKind.Connected, "test:headset", Core.Media.DeviceGlyphs.Headset, "WH-1000XM5"));
            await Task.Delay(800);
            var noticeRect = notch.PillRect;
            parts.Add($"notice '{notch.ActivityText}' in {noticeRect.Width}x{noticeRect.Height}");
            ShotNotch("notch-notice", notch);
            await Task.Delay(1800);
            parts.Add($"gone after a moment: {notch.ActivityText is null}, back to {notch.State} {notch.PillRect.Width}x{notch.PillRect.Height}");
            notch.SimulateNotice(new Core.Media.DeviceNotice(Core.Media.NoticeKind.BatteryLow, "test:low", Core.Media.BatteryNotices.LowGlyph(10), "", 9, TimeSpan.FromMinutes(25)));
            await Task.Delay(800);
            parts.Add($"battery '{notch.ActivityText}'");
            ShotNotch("notch-battery", notch);
            // A message with a button: it stays past a notice's time, and the button does its work.
            bool pressed = false;
            notch.ShowMessage("\uE71C", Strings.L("Paused for focus"), "notepad", new Notch.NotchAction(Strings.L("Allow 5 minutes"), () => pressed = true));
            await Task.Delay(2400);
            parts.Add($"message '{notch.ActivityText}' in {notch.PillRect.Width}x{notch.PillRect.Height}");
            ShotNotch("notch-message", notch);
            parts.Add($"its button '{notch.PressAction()}': {pressed}, put away {notch.ActivityText is null}");
            shared.MediaNotchNoActivities = true;
            await Task.Delay(400);
            notch.SimulateNotice(new Core.Media.DeviceNotice(Core.Media.NoticeKind.Disconnected, "test:off", Core.Media.DeviceGlyphs.Mouse, "Mouse"));
            await Task.Delay(300);
            parts.Add($"notices off: none shown {notch.ActivityText is null}, watch {notch.NoticesState}");
            // The wheel's volume shows whatever the setting says (it is the user's own hand); the CI machine may have no output.
            notch.Wheel(120);
            await Task.Delay(500);
            parts.Add($"wheel: {notch.ActivityText ?? "nothing (no output)"}");
            notch.Wheel(-120);
            shared.MediaNotchNoActivities = false;
            await Task.Delay(2200);
            // Music only on the desktop: what is in front on the CI machine decides.
            shared.MediaNotchDesktopOnly = true;
            await Task.Delay(800);
            parts.Add($"desktop only: desktop in front {notch.DesktopInFront}, notch {notch.State}");
            shared.MediaNotchDesktopOnly = false;
            await Task.Delay(800);
            parts.Add($"rule off: notch {notch.State}");

            // LRCLIB itself, once: only what came back is reported, never the words.
            var watch = Stopwatch.StartNew();
            var found = await new Core.Media.LyricsSource(Path.Combine(Path.GetTempPath(), "dockhub-lyrics-check"))
                .GetAsync("Queen", "Bohemian Rhapsody", "A Night at the Opera", TimeSpan.FromSeconds(355), CancellationToken.None);
            parts.Add($"lrclib: {(found.IsEmpty ? "none" : found.Synced ? "timed" : "plain")} {found.Lines.Count} lines in {watch.ElapsedMilliseconds} ms");
            notch.Simulate(null);
            await Task.Delay(1200);
            parts.Add($"gone without a player: {!notch.Shown}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: notch", e);
        }
        finally
        {
            shared.MediaNotch = was;
            shared.MediaNotchNoActivities = false;
            shared.MediaNotchDesktopOnly = false;
            _notch = string.Join(", ", parts);
        }
        await Task.Delay(400);
    }

    private void ShotNotch(string name, Notch.NotchWindow notch)
    {
        var r = notch.Rect;
        int pad = (int)(24 * host.Dock.DpiScale);
        Save(name, new Win32.RECT { Left = r.X - pad, Top = r.Y, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
    }

    /// <summary>A 64x64 cover for the made-up song: a 32-bit BMP, a diagonal from deep violet to orange.</summary>
    private static byte[] TestCover()
    {
        const int side = 64;
        var bytes = new byte[54 + side * side * 4];
        void Int(int at, int value) => BitConverter.GetBytes(value).CopyTo(bytes, at);
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        Int(2, bytes.Length);
        Int(10, 54);
        Int(14, 40);
        Int(18, side);
        Int(22, side);
        bytes[26] = 1;
        bytes[28] = 32;
        Int(34, side * side * 4);
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                double t = (x + y) / (2.0 * (side - 1));
                int at = 54 + (y * side + x) * 4;
                bytes[at] = (byte)(0x9C + (0x1E - 0x9C) * t);     // blue
                bytes[at + 1] = (byte)(0x1F + (0x8C - 0x1F) * t); // green
                bytes[at + 2] = (byte)(0x5B + (0xF2 - 0x5B) * t); // red
                bytes[at + 3] = 0xFF;
            }
        return bytes;
    }

    private string? _notch;

    /// <summary>
    /// 1.x's volume and brightness indicator, turned on for the test: what it can listen to on this machine, a made-up
    /// change (the CI machine has no output and no panel), the mixer, and the pill going back into the edge.
    /// </summary>
    private async Task SideIndicatorTest()
    {
        var shared = host.Shared;
        bool was = shared.VolumeIndicator;
        var parts = new List<string>();
        try
        {
            shared.VolumeIndicator = true;
            await Task.Delay(1200);
            if (host.SideIndicator is not { } indicator)
            {
                _indicator = "not made";
                return;
            }
            parts.Add($"listens: {indicator.Watching}");
            parts.Add($"at rest {indicator.Mode} {indicator.PillRect.Width}x{indicator.PillRect.Height}");
            indicator.SimulateLevel("\uE994", 0.42, "42%", Strings.Volume);
            await Task.Delay(900);
            var column = indicator.PillRect;
            parts.Add($"a change: {indicator.Mode} '{indicator.Caption}' {column.Width}x{column.Height} at the right edge: {column.X + column.Width == indicator.Rect.X + indicator.Rect.Width}");
            ShotIndicator("indicator", indicator);
            indicator.ToggleMixer();
            await Task.Delay(1400);
            var mixer = indicator.PillRect;
            parts.Add($"mixer: {indicator.Mode} {mixer.Width}x{mixer.Height}, {indicator.MixerApps} apps");
            ShotIndicator("indicator-mixer", indicator);
            indicator.ToggleMixer();
            await Task.Delay(SideIndicatorRulesShowFor + 1500);
            parts.Add($"back in the edge after a while: {indicator.Mode} {indicator.PillRect.Width}x{indicator.PillRect.Height}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: side indicator", e);
        }
        finally
        {
            shared.VolumeIndicator = was;
            await Task.Delay(300);
            parts.Add($"off: gone {host.SideIndicator is null}");
            _indicator = string.Join(", ", parts);
        }
    }

    private static readonly int SideIndicatorRulesShowFor = (int)Core.Media.SideIndicatorRules.ShowFor.TotalMilliseconds;

    private void ShotIndicator(string name, Notch.SideIndicatorWindow indicator)
    {
        var r = indicator.Rect;
        Save(name, new Win32.RECT { Left = r.X, Top = r.Y, Right = r.X + r.Width, Bottom = r.Y + r.Height });
    }

    private string? _indicator;

    /// <summary>
    /// The control center opened with its shortcut (moved to a key nobody uses for the test), what its tiles read on
    /// the runner, a made-up song in its media tile, Esc closing it, and a second press of the shortcut closing it.
    /// </summary>
    private async Task ControlCenterTest()
    {
        var parts = new List<string>();
        try
        {
            host.Shared.SetHotkey(HotkeyActions.ControlCenter, Hotkey.Parse("Ctrl+Alt+Shift+F10"));
            await Task.Delay(300);
            Type(0x11, 0x12, 0x10, 0x79 /* F10 */);
            await Until(() => ControlCenter.ControlCenterWindow.Current is not null, TimeSpan.FromSeconds(3));
            if (ControlCenter.ControlCenterWindow.Current is not { } center)
            {
                _controlCenter = "didn't open";
                return;
            }
            await Task.Delay(800);
            parts.Add($"opened by the shortcut, active: {center.Active}, acrylic: {center.Acrylic}, at {center.Rect.X},{center.Rect.Y} {center.Rect.Width}x{center.Rect.Height}");
            center.Simulate(new Core.Media.MediaInfo
            {
                HasSession = true,
                Title = "Night Drive",
                Artist = "The Test Pattern",
                AppId = "Spotify.exe",
                Playing = true,
                CanPlayPause = true,
                CanNext = true,
                CanPrevious = true,
                Cover = TestCover(),
            });
            await Task.Delay(900);
            parts.Add(center.Summary);
            var r = center.Rect;
            int pad = (int)(20 * host.Dock.DpiScale);
            Save("control-center", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            parts.Add($"tiles {center.Tiles}");
            // The lists 1.x's networks tile opens: the CI machine has no Wi-Fi and no Bluetooth, so they say so.
            int closedHeight = center.Rect.Height;
            if (center.ToggleSection("wifi"))
            {
                await Task.Delay(2500);
                // Windows may ask about location access first (Wi-Fi names need it): the panel stays open under the
                // question, and Esc answers it no.
                bool asked = !center.Active && ControlCenter.ControlCenterWindow.Current is not null;
                if (asked)
                {
                    Type(0x1B);
                    await Task.Delay(2000);
                }
                parts.Add($"wi-fi list opened{(asked ? " after Windows asked about location (answered no), panel still open " + (ControlCenter.ControlCenterWindow.Current is not null) : "")}: panel {closedHeight} -> {center.Rect.Height} px high");
                center.ToggleSection("bluetooth");
                await Task.Delay(2500);
                r = center.Rect;
                parts.Add($"bluetooth list opened: {r.Height} px high");
                Save("control-center-lists", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
                center.ToggleSection("bluetooth");
                await Task.Delay(400);
                parts.Add($"closed again: {center.Rect.Height == closedHeight}");
            }
            Type(0x1B);
            await Until(() => ControlCenter.ControlCenterWindow.Current is null, TimeSpan.FromSeconds(2));
            parts.Add($"Esc closed: {ControlCenter.ControlCenterWindow.Current is null}");
            ControlCenter.ControlCenterWindow.Current?.Close();
            await Task.Delay(600);
            Type(0x11, 0x12, 0x10, 0x79);
            await Until(() => ControlCenter.ControlCenterWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(500);
            Type(0x11, 0x12, 0x10, 0x79);
            await Until(() => ControlCenter.ControlCenterWindow.Current is null, TimeSpan.FromSeconds(2));
            parts.Add($"second press closed: {ControlCenter.ControlCenterWindow.Current is null}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: control center", e);
        }
        finally
        {
            ControlCenter.ControlCenterWindow.Current?.Close();
            host.Shared.ResetHotkey(HotkeyActions.ControlCenter);
            if (_controlCenter is null) _controlCenter = string.Join(", ", parts);
        }
        await Task.Delay(400);
    }

    private string? _controlCenter;

    private string? _notifications;

    private string? _workspaces;

    private string? _tour;

    /// <summary>The first start's tour, page by page; closing it marks it as seen.</summary>
    private async Task TourTest()
    {
        try
        {
            if (DockHub.Tour.TourWindow.Open(host) is not { } tour)
            {
                _tour = "not opened: control styles missing";
                return;
            }
            for (int i = 0; i < DockHub.Tour.TourWindow.PageCount; i++)
            {
                tour.Go(i);
                await Task.Delay(700);
                var position = tour.Window.AppWindow.Position;
                var size = tour.Window.AppWindow.Size;
                Save("tour-" + (i + 1), new Win32.RECT { Left = position.X, Top = position.Y, Right = position.X + size.Width, Bottom = position.Y + size.Height });
            }
            int last = tour.Page + 1;
            tour.Go(DockHub.Tour.TourWindow.PageCount);
            await Task.Delay(500);
            _tour = $"{last} pages, closed: {DockHub.Tour.TourWindow.Current is null}, seen: {host.V2.TourDone}";
        }
        catch (Exception e)
        {
            _tour = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: tour", e);
        }
    }

    private string? _desktop;

    /// <summary>Three widgets on the desktop: placed, one large, one dragged beside another, two stacked, raised and edited, then gone.</summary>
    private async Task DesktopTest()
    {
        var parts = new List<string>();
        var added = new List<DockItemNode>();
        try
        {
            foreach (var (type, size) in new[] { ("clock", "small"), ("system", "medium"), ("calendar", "large") })
            {
                var item = DockItemNode.NewWidget(type, host.WidgetVariantsOf(type).FirstOrDefault());
                DockHub.Core.Desktop.DesktopStacks.ToDesktop(item, null);
                item.DesktopSize = size;
                added.Add(item);
                host.Shared.AddItem(item);
            }
            await Task.Delay(3000);
            if (host.Desktop?.Windows.FirstOrDefault() is not { } window)
            {
                _desktop = "no window";
                return;
            }
            var cards = window.Cards.ToList();
            parts.Add("cards: " + string.Join(", ", cards.Select(c => $"{c.Front.Widget} {c.Width:0}x{c.Height:0} at {c.X:0},{c.Y:0}{(c.HasPanel ? " with panel" : "")}")));
            // Over the test background, which would otherwise cover them.
            host.Desktop.Toggle();
            await Task.Delay(900);
            Save("desktop-raised", window.Rect);
            var (x, y) = window.DragTo(cards[1], cards[0].X - 3, cards[0].Y + 200);
            parts.Add($"dragged to {x:0},{y:0}");
            host.Desktop.SetEditing(true);
            await Task.Delay(900);
            Save("desktop-edit", window.Rect);
            var items = host.Shared.Items;
            DockHub.Core.Desktop.DesktopStacks.Join(items, items.First(i => i.Id == added[0].Id), items.First(i => i.Id == added[1].Id));
            host.Shared.NotifyItemsChanged();
            await Task.Delay(700);
            var stack = window.Cards.First(c => c.Members.Count == 2);
            string? before = stack.Front.Widget;
            stack.Turn(1);
            parts.Add($"stack of {stack.Members.Count}: {before} then {stack.Front.Widget}, cards {window.Cards.Count}");
            host.Desktop.SetEditing(false);
            await Task.Delay(500);
            parts.Add($"raised after: {host.Desktop.Raised}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: desktop widgets", e);
        }
        foreach (var item in added) host.Shared.RemoveItem(item.Id);
        await Task.Delay(500);
        parts.Add($"windows left: {host.Desktop?.Windows.Count ?? 0}");
        _desktop = string.Join("; ", parts);
    }

    private string? _tray;

    /// <summary>
    /// A notification area icon as an app makes it: on the dock, clicked, always shown, found by Windows, gone; and
    /// Explorer's own window is the one apps find once the taskbar is back.
    /// </summary>
    private async Task TrayTest()
    {
        var parts = new List<string>();
        var mode = host.Shared.TaskbarMode;
        try
        {
            host.Shared.TaskbarMode = TaskbarMode.Replace;
            await Task.Delay(1000);
            parts.Add($"listening: {host.Tray.Running}, other apps' icons: {host.Tray.All.Count}");
            using (var icon = new TestTrayIcon("DockHub test icon"))
            {
                await Task.Delay(700);
                var mine = host.Tray.All.FirstOrDefault(i => i.Tip == "DockHub test icon");
                parts.Add($"added: {icon.Added}, on the dock: {mine is not null}, picture: {mine?.Pixels?.Width}");
                if (mine is not null)
                {
                    parts.Add($"behind the arrow: {host.Dock.OpenTrayRest()}");
                    await Task.Delay(700);
                    Shot("dock-tray-rest");
                    host.Dock.CloseTrayRest();
                    await Task.Delay(400);
                    host.Tray.Pin(mine.Key, true);
                    await Task.Delay(900);
                    Shot("dock-tray");
                    host.Dock.PressTray(mine.Key);
                    host.Tray.Click(mine.Key, DockHub.Core.Tray.TrayButton.Right);
                    await Task.Delay(400);
                    parts.Add($"always shown: {host.Tray.Shown.Any(i => i.Key == mine.Key)}, heard: {string.Join(' ', icon.Heard.Select(m => m.ToString("x")))}, place: {icon.Place()}");
                    host.Tray.Pin(mine.Key, false);
                }
            }
            await Task.Delay(500);
            parts.Add($"removed: {host.Tray.All.All(i => i.Tip != "DockHub test icon")}");
            host.Shared.TaskbarMode = TaskbarMode.ShowBoth;
            await Task.Delay(1000);
            parts.Add($"with the taskbar: listening {host.Tray.Running}, icons {host.Tray.All.Count}, Explorer's window first {Win32.FindWindow("Shell_TrayWnd", null) == SystemTray.ExplorerTray()}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: tray", e);
        }
        host.Shared.TaskbarMode = mode;
        await Task.Delay(800);
        _tray = string.Join("; ", parts);
    }

    private string? _voice;

    /// <summary>
    /// Voice commands without a microphone: sentences as the recognizer would give them are done or searched for, and
    /// listening on a computer that can't hear says why instead of failing.
    /// </summary>
    private async Task VoiceTest()
    {
        var parts = new List<string>();
        bool was = host.V2.VoiceEnabled, hides = host.Shared.AutoHide;
        try
        {
            await host.Voice.ListenAsync();
            parts.Add($"off: menu {(DockHub.Start.StartMenuWindow.Current is null ? "stays closed" : "opened")}");
            host.ChangeV2(v => v.VoiceEnabled = true);
            host.Dock.RefreshHotkeys();
            foreach (string spoken in new[] { "Hide the dock", "Keep the dock", "bilgisayarı kapat" })
            {
                if (DockHub.Start.StartMenuWindow.Open(host, host.Dock, null) is not { } menu) continue;
                await Task.Delay(500);
                string? done = await host.Voice.RunAsync(DockHub.Core.Voice.VoiceCommands.Parse(spoken), menu);
                await Task.Delay(300);
                parts.Add($"\"{spoken}\": {done ?? "searched"}, auto-hide {host.Shared.AutoHide}");
                DockHub.Start.StartMenuWindow.Current?.Close();
                await Task.Delay(400);
            }
            var listening = host.Voice.ListenAsync();
            await Task.Delay(1000);
            if (DockHub.Start.StartMenuWindow.Current is { } open)
            {
                var r = open.Rect;
                Save("voice", new Win32.RECT { Left = r.X, Top = r.Y, Right = r.X + r.Width, Bottom = r.Y + r.Height });
            }
            if (host.Voice.Listening) await host.Voice.ListenAsync();
            await Task.WhenAny(listening, Task.Delay(8000));
            parts.Add($"listening ended: {listening.IsCompletedSuccessfully}, said: {DockHub.Start.StartMenuWindow.Current?.VoiceLine}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: voice", e);
        }
        finally
        {
            DockHub.Start.StartMenuWindow.Current?.Close();
            host.Shared.AutoHide = hides;
            host.ChangeV2(v => v.VoiceEnabled = was);
            host.Dock.RefreshHotkeys();
            _voice = string.Join(", ", parts);
        }
        await Task.Delay(500);
    }

    private string? _phone;

    /// <summary>
    /// The phone link over loopback, with the C# end of the protocol standing in for the Android app: pair with the code,
    /// connect with the key it gave, send a notification, copied text, a file, the battery and what it plays, then forget.
    /// </summary>
    private async Task PhoneTest()
    {
        var parts = new List<string>();
        var link = host.Phone;
        bool wasOn = link.Listening;
        string? id = null;
        string? file = null;
        try
        {
            if (!link.Start(wasOn ? host.V2.PhonePort : 0))
            {
                _phone = "couldn't listen: " + link.Problem;
                return;
            }
            string? code = await link.StartPairingAsync();
            if (code is null)
            {
                _phone = "pairing didn't open";
                return;
            }
            byte[]? key = null;
            using (var pairing = new System.Net.Sockets.TcpClient())
            {
                await pairing.ConnectAsync(System.Net.IPAddress.Loopback, link.Port);
                var stream = pairing.GetStream();
                using var secure = await DockHub.Core.Phone.PhoneHandshake.ConnectAsync(stream, DockHub.Core.Phone.PhoneProtocol.PairHello, DockHub.Core.Phone.PhoneProtocol.PairKey(code));
                if (secure is null)
                {
                    _phone = "pairing handshake refused";
                    return;
                }
                await secure.SendAsync(new JsonObject { ["t"] = "pair", ["name"] = "Measure phone" });
                var paired = await secure.ReceiveAsync();
                id = paired?["id"]?.GetValue<string>();
                key = paired?["key"]?.GetValue<string>() is { } k ? Convert.FromBase64String(k) : null;
            }
            await Until(() => host.V2.Phones.Any(p => p.Id == id), TimeSpan.FromSeconds(3));
            parts.Add($"paired: {id is not null && key is not null && host.V2.Phones.Any(p => p.Id == id)}, code closed: {link.Code is null}");
            if (id is null || key is null) return;

            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, link.Port);
            using var phone = await DockHub.Core.Phone.PhoneHandshake.ConnectAsync(client.GetStream(), id, key);
            if (phone is null)
            {
                parts.Add("connect refused");
                return;
            }
            var hello = await phone.ReceiveAsync();
            parts.Add($"hello: {hello?["t"]?.GetValue<string>() == "hello"}");
            await phone.SendAsync(new JsonObject { ["t"] = "notif", ["key"] = "m1", ["app"] = "Messages", ["package"] = "com.example.sms", ["title"] = "Measure", ["body"] = "from the phone" });
            await phone.SendAsync(new JsonObject { ["t"] = "battery", ["level"] = 64, ["charging"] = false });
            await phone.SendAsync(new JsonObject { ["t"] = "media", ["title"] = "Measure song", ["artist"] = "DockHub", ["app"] = "Player", ["playing"] = true });
            await phone.SendAsync(new JsonObject { ["t"] = "clip", ["text"] = "copied on the phone" });
            byte[] data = System.Text.Encoding.UTF8.GetBytes("a file from the phone");
            await phone.SendAsync(new JsonObject { ["t"] = "file", ["id"] = "f1", ["name"] = "../measure-phone.txt", ["size"] = data.Length });
            await phone.SendAsync(new JsonObject { ["t"] = "chunk", ["id"] = "f1", ["data"] = Convert.ToBase64String(data) });
            await phone.SendAsync(new JsonObject { ["t"] = "file-end", ["id"] = "f1" });
            await Until(() => link.LastFile is not null && link.LastClipboard is not null && link.Notifications.Count > 0, TimeSpan.FromSeconds(4));
            file = link.LastFile;
            parts.Add($"connected {link.Connected.Contains(id)}, notification: {link.Notifications.FirstOrDefault()?.App}, in center: {host.Notifications.Groups().Any(g => g.AppId.StartsWith("phone:", StringComparison.Ordinal))}");
            parts.Add($"battery {link.Battery(id)?.Level}, media {link.Media(id)?.Title}, clipboard {link.LastClipboard == "copied on the phone"}");
            parts.Add($"file: {(file is null ? "none" : Path.GetFileName(file) + " in " + Path.GetFileName(Path.GetDirectoryName(file)) + ", same text " + (File.ReadAllText(file) == "a file from the phone"))}");
            bool sent = await link.SendMedia(id, "next");
            var command = await phone.ReceiveAsync();
            parts.Add($"command to phone: {sent && command?["cmd"]?.GetValue<string>() == "next"}");
            await phone.SendAsync(new JsonObject { ["t"] = "notif-gone", ["key"] = "m1" });
            await Until(() => link.Notifications.Count == 0, TimeSpan.FromSeconds(3));
            parts.Add($"gone: {link.Notifications.Count == 0}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: phone", e);
        }
        finally
        {
            if (id is not null) link.Forget(id);
            if (file is not null) try { File.Delete(file); } catch (IOException) { }
            await Task.Delay(300);
            parts.Add($"forgotten: phones {host.V2.Phones.Count}, key {(id is null ? "-" : SecretStore.Has("phone-" + id) ? "kept" : "gone")}");
            if (!wasOn) link.Stop();
            _phone ??= string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Workspaces: a second one made, switched to, an item taken off its dock, back to the first (the item is there),
    /// again to the second (it is gone), then everything as it was.
    /// </summary>
    private async Task WorkspacesTest()
    {
        var parts = new List<string>();
        var switcher = host.Workspaces;
        bool hadNone = switcher.All.Count == 0;
        string? first = host.V2.ActiveWorkspace;
        string? made = null;
        try
        {
            int count = host.Shared.Items.Count;
            made = switcher.Create("Measure")?.Id;
            first ??= host.V2.ActiveWorkspace;
            if (made is null || first is null)
            {
                _workspaces = "not made";
                return;
            }
            switcher.Switch(made);
            await Task.Delay(800);
            parts.Add($"switched: {host.V2.ActiveWorkspace == made}, copy has {host.Shared.Items.Count} of {count} items");
            if (host.Shared.Items.LastOrDefault() is { } last) host.Shared.RemoveItem(last.Id);
            await Task.Delay(500);
            Shot("dock-workspace");
            switcher.Switch(first);
            await Task.Delay(800);
            parts.Add($"back: {host.Shared.Items.Count} items");
            switcher.Switch(made);
            await Task.Delay(500);
            parts.Add($"again: {host.Shared.Items.Count} items, desktops {Platform.VirtualDesktops.List().Count}, current {(Platform.VirtualDesktops.Current() is null ? "unknown" : "known")}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: workspaces", e);
        }
        finally
        {
            if (first is not null && host.V2.ActiveWorkspace != first) switcher.Switch(first);
            if (made is not null) switcher.Remove(made);
            if (hadNone)
                foreach (var w in switcher.All.ToArray()) switcher.Remove(w.Id);
            parts.Add($"restored: {host.Shared.Items.Count} items, workspaces {switcher.All.Count}");
            _workspaces ??= string.Join(", ", parts);
        }
        await Task.Delay(400);
    }

    /// <summary>
    /// The notification center: a Windows toast DockHub raises itself shows up from Windows' own list (read-only),
    /// DockHub's own list has it too, the panel groups them, and Esc closes it.
    /// </summary>
    private async Task NotificationsTest()
    {
        var parts = new List<string>();
        try
        {
            var center = host.Notifications;
            Notifier.Show(host, "DockHub measure", "notification center check");
            await Until(() => center.Windows.Any(i => i.Title == "DockHub measure"), TimeSpan.FromSeconds(6));
            parts.Add($"own toast in Windows' list: {center.Windows.Any(i => i.Title == "DockHub measure")}");
            var window = DockHub.Notifications.NotificationCenterWindow.Open(host);
            if (window is null)
            {
                _notifications = string.Join(", ", parts.Append("panel didn't open"));
                return;
            }
            await Task.Delay(900);
            parts.Add($"panel active: {window.Active}, acrylic: {window.Acrylic}, at {window.Rect.X},{window.Rect.Y} {window.Rect.Width}x{window.Rect.Height}, {window.Summary}");
            var r = window.Rect;
            Save("notification-center", new Win32.RECT { Left = r.X, Top = r.Y, Right = r.X + r.Width, Bottom = r.Y + r.Height });
            Type(0x1B);
            await Until(() => DockHub.Notifications.NotificationCenterWindow.Current is null, TimeSpan.FromSeconds(2));
            parts.Add($"Esc closed: {DockHub.Notifications.NotificationCenterWindow.Current is null}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: notifications", e);
        }
        finally
        {
            DockHub.Notifications.NotificationCenterWindow.Current?.Close();
            _notifications ??= string.Join(", ", parts);
        }
        await Task.Delay(400);
    }

    /// <summary>DockHub's Start menu: a click on the dock's Start button, the app list, a search, Esc twice.</summary>
    private async Task StartMenuTest()
    {
        var parts = new List<string>();
        var opensBefore = host.V2.StartOpens.ToList();
        var pinnedBefore = host.V2.StartPinned.ToList();
        var foldersBefore = host.V2.StartFolders.ToList();
        try
        {
            // Notepad opened at this time on the five days before (a workday and the weekend count apart): suggested.
            var apps = await DockHub.Start.StartMenuWindow.AppsAsync();
            if (apps.FirstOrDefault(a => a.Name.Equals("Notepad", StringComparison.OrdinalIgnoreCase)) is { } notepad)
                for (int d = 5; d >= 1; d--) DockHub.Core.Start.StartSuggest.Record(host.V2.StartOpens, notepad.Id, DateTimeOffset.Now.AddDays(-d));
            // Two widgets in the Start menu's widget area; they run before the menu opens, so it opens with them drawn.
            var before = host.V2.StartWidgets.Select(w => w.Id).ToHashSet();
            host.AddStartWidget("system");
            host.AddStartWidget("todo");
            var startWidgets = host.V2.StartWidgets.Where(w => !before.Contains(w.Id)).Select(w => w.Id).ToList();
            await Until(() => startWidgets.All(id => host.LastWidgetView(id) is not null), TimeSpan.FromSeconds(5));
            if (host.Dock.ScreenRectOf(DockHub.Dock.DockWindow.StartItem) is { } button)
            {
                SetCursorPos(button.X + button.Width / 2, button.Y + button.Height / 2);
                await Task.Delay(300);
                mouse_event(0x0002 /* LEFTDOWN */, 0, 0, 0, 0);
                mouse_event(0x0004 /* LEFTUP */, 0, 0, 0, 0);
                await Until(() => DockHub.Start.StartMenuWindow.Current is not null, TimeSpan.FromSeconds(3));
                parts.Add($"opened by a click: {DockHub.Start.StartMenuWindow.Current is not null}");
            }
            else parts.Add("no Start button on the dock");
            var menu = DockHub.Start.StartMenuWindow.Current ?? DockHub.Start.StartMenuWindow.Open(host, host.Dock, null);
            if (menu is null)
            {
                _startMenu = string.Join(", ", parts.Append("didn't open"));
                return;
            }
            var clock = Stopwatch.StartNew();
            var load = DockHub.Start.StartMenuWindow.AppsAsync();
            await Task.WhenAny(load, Task.Delay(20000));
            long ms = clock.ElapsedMilliseconds;
            await Task.Delay(1200);
            var r = menu.Rect;
            parts.Add($"active: {menu.Active}, acrylic: {menu.Acrylic}, at {r.X},{r.Y} {r.Width}x{r.Height}, apps {menu.AppCount} (read in {ms} ms), sections: {menu.Sections}, suggested: {string.Join(" | ", menu.Suggested)}");
            parts.Add($"start widgets: {menu.WidgetSummary}");
            int pad = (int)(20 * host.Dock.DpiScale);
            Save("start-menu", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            menu.ShowAll();
            await Task.Delay(500);
            Save("start-menu-all", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            menu.Search("note");
            await Task.Delay(900);
            parts.Add($"search \"note\": {string.Join(" | ", menu.Shown.Take(4))}");
            Save("start-menu-search", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            foreach (string query in new[] { "12*(3+4)", "10 km to mi", "wallpaper", "glass", ":kalp", "note: buy milk" })
            {
                menu.Search(query);
                await Task.Delay(400);
                parts.Add($"\"{query}\": {string.Join(" | ", menu.Shown.Zip(menu.ShownKinds, (t, k) => $"{t} ({k})").Take(2))}");
            }
            // A currency: the rate is asked from the ECB's source (an outgoing request, as the app makes).
            menu.Search("100 usd to try");
            await Until(() => menu.Shown.FirstOrDefault()?.Contains("TRY") == true, TimeSpan.FromSeconds(8));
            parts.Add($"\"100 usd to try\": {string.Join(" | ", menu.Shown.Take(1))}");
            // A file the index can find: written to Documents, which Windows Search watches.
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string file = Path.Combine(docs, "dockhub-findme-report.txt");
            File.WriteAllText(file, "DockHub's Start menu finds files.");
            await Task.Delay(4000);
            menu.Search("dockhub-findme");
            await Until(() => menu.ShownKinds.Contains("File"), TimeSpan.FromSeconds(6));
            parts.Add($"file search: {string.Join(" | ", menu.Shown.Zip(menu.ShownKinds, (t, k) => $"{t} ({k})").Take(3))}");
            Save("start-menu-files", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
            // A folder: Notepad put in a new one, which opens.
            menu.Search("");
            await Task.Delay(300);
            menu.FolderTest("Notepad");
            await Task.Delay(700);
            parts.Add($"folder open: {menu.FolderName ?? "none"}");
            Save("start-menu-folder", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            Type(0x1B);
            await Task.Delay(500);
            parts.Add($"Esc closed the folder: {menu.FolderName is null}, sections: {menu.Sections}");
            Save("start-menu-pinned-folder", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            menu.Search("note");
            await Task.Delay(400);
            Type(0x1B);
            await Task.Delay(400);
            parts.Add($"Esc cleared the search, still open: {DockHub.Start.StartMenuWindow.Current is not null}");
            Type(0x1B);
            await Until(() => DockHub.Start.StartMenuWindow.Current is null, TimeSpan.FromSeconds(2));
            parts.Add($"second Esc closed: {DockHub.Start.StartMenuWindow.Current is null}");
            foreach (string id in startWidgets) host.RemoveStartWidget(id);
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: start menu", e);
        }
        finally
        {
            DockHub.Start.StartMenuWindow.Current?.Close();
            host.V2.StartOpens.Clear();
            host.V2.StartOpens.AddRange(opensBefore);
            host.V2.StartPinned.Clear();
            host.V2.StartPinned.AddRange(pinnedBefore);
            host.V2.StartFolders.Clear();
            host.V2.StartFolders.AddRange(foldersBefore);
            _startMenu ??= string.Join(", ", parts);
        }
        await Task.Delay(400);
    }

    private string? _startMenu;

    /// <summary>
    /// The assistant end to end, against a made-up OpenAI-compatible server on this machine that only the measurement
    /// starts (DockHub itself never listens): off by default, then "? hide the dock" asks to turn auto-hide on, the
    /// card waits, Allow does it, Undo takes it back.
    /// </summary>
    private async Task AssistantTest()
    {
        var parts = new List<string>();
        var shared = host.Shared;
        bool enabled = shared.AssistantEnabled, autoHide = shared.AutoHide;
        var provider = shared.AssistantProvider;
        string address = shared.AssistantAddress, model = shared.AssistantModel;
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var stop = new CancellationTokenSource();
        try
        {
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            int requests = 0;
            _ = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream = client.GetStream();
                    var reader = new StreamReader(stream, System.Text.Encoding.UTF8, false, 4096, leaveOpen: true);
                    int length = 0;
                    while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } header)
                        if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header[15..].Trim());
                    var body = new char[length];
                    int read = 0;
                    while (read < length && await reader.ReadAsync(body.AsMemory(read, length - read), stop.Token) is var n and > 0) read += n;
                    bool first = Interlocked.Increment(ref requests) % 2 == 1;
                    string events = first
                        ? "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"set_auto_hide\",\"arguments\":\"{\\\"on\\\":true}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\ndata: [DONE]\n\n"
                        : "data: {\"choices\":[{\"delta\":{\"content\":\"The dock hides itself now.\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
                    byte[] reply = System.Text.Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n" + events);
                    await stream.WriteAsync(reply, stop.Token);
                }
            });

            var menu = DockHub.Start.StartMenuWindow.Open(host, host.Dock, null);
            if (menu is null)
            {
                _assistant = "the Start menu didn't open";
                return;
            }
            await Task.Delay(600);
            shared.AssistantEnabled = false;
            menu.Search("? hide the dock");
            await Task.Delay(400);
            parts.Add($"off by default: {!enabled}, while off: {menu.ChatText}");
            shared.AssistantEnabled = true;
            shared.AssistantProvider = Core.Assistant.AssistantProvider.OpenAICompatible;
            shared.AssistantAddress = $"http://127.0.0.1:{port}";
            shared.AssistantModel = "test-model";
            shared.AutoHide = false;
            menu.Search("? hide the dock");
            await Task.Delay(400);
            parts.Add($"on: {menu.Shown.FirstOrDefault()}");
            Type(0x0D);
            await Until(() => menu.ChatText.Contains("[" + Strings.Allow + "]"), TimeSpan.FromSeconds(10));
            parts.Add($"in the chat: {menu.InChat}, asks: {menu.ChatText}");
            var r = menu.Rect;
            int pad = (int)(20 * host.Dock.DpiScale);
            Save("start-menu-assistant", new Win32.RECT { Left = r.X - pad, Top = r.Y - pad, Right = r.X + r.Width + pad, Bottom = r.Y + r.Height + pad });
            menu.Decide(true);
            await Until(() => shared.AutoHide && menu.ChatText.Contains("hides itself"), TimeSpan.FromSeconds(10));
            parts.Add($"allowed: auto-hide {shared.AutoHide}, answer: {menu.ChatText}");
            menu.Undo();
            await Task.Delay(500);
            parts.Add($"undone: auto-hide {shared.AutoHide}, requests {requests}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: assistant", e);
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            DockHub.Start.StartMenuWindow.Current?.Close();
            host.Assistant.Clear();
            shared.AssistantEnabled = enabled;
            shared.AssistantProvider = provider;
            shared.AssistantAddress = address;
            shared.AssistantModel = model;
            shared.AutoHide = autoHide;
            _assistant ??= string.Join(", ", parts);
        }
        await Task.Delay(800);
    }

    private string? _assistant;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, nint extra);

    /// <summary>
    /// 1.x's top bar turned on with the system monitor placed on it: the bar's strip and items, the dock without that
    /// widget, the control center opened from the bar's button below it, and everything back when the bar goes off.
    /// </summary>
    private async Task TopBarTest()
    {
        var shared = host.Shared;
        bool was = shared.TopBar.Enabled;
        var parts = new List<string>();
        var widget = shared.Items.FirstOrDefault(i => i.Kind == DockItemKind.Widget && i.Widget == "system")
            ?? shared.Items.FirstOrDefault(i => i.Kind == DockItemKind.Widget);
        string? surface = widget?.Surface;
        try
        {
            int workTop = host.Dock.WorkArea.Y;
            if (widget is not null)
            {
                widget.Surface = WidgetPlacement.BarSurface;
                shared.NotifyItemsChanged();
            }
            shared.TopBar.Enabled = true;
            await Until(() => host.Bar is { FirstFrame: not null }, TimeSpan.FromSeconds(4));
            await Task.Delay(2500);
            if (host.Bar is not { } bar)
            {
                _topBar = "not made";
                return;
            }
            var r = bar.WindowRect;
            int workTopNow = host.Dock.WorkArea.Y;
            parts.Add($"bar on {bar.EdgeOf} at {r.X},{r.Y} {r.Width}x{r.Height}, reserving {bar.Reserving}, work area top {workTop} -> {workTopNow}");
            parts.Add($"bar items: {string.Join(" ", bar.ItemIds)}, clock \"{bar.ClockText}\"");
            parts.Add($"widget left the dock: {!host.Dock.ItemIds.Contains("widget:" + widget?.Widget)}");
            var screen = DisplayArea.Primary.OuterBounds;
            Save("bar", new Win32.RECT { Left = screen.X, Top = screen.Y, Right = screen.X + screen.Width, Bottom = screen.Y + Math.Min(screen.Height, r.Height + (int)(60 * bar.DpiScale)) });
            ShotScreen("screen-bar");

            var button = bar.ScreenRectOf(Dock.DockWindow.ControlCenterItem);
            bar.SimulatePress(Dock.DockWindow.ControlCenterItem);
            await Until(() => ControlCenter.ControlCenterWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(700);
            if (ControlCenter.ControlCenterWindow.Current is { } center)
            {
                var c = center.Rect;
                parts.Add($"control center from the bar's button {(button is { } b ? $"{b.X},{b.Y} {b.Width}x{b.Height}" : "(none)")}: at {c.X},{c.Y}, below the bar: {c.Y >= r.Y + r.Height}");
                ShotScreen("screen-bar-control-center");
                bar.SimulatePress(Dock.DockWindow.ControlCenterItem);
                await Until(() => ControlCenter.ControlCenterWindow.Current is null, TimeSpan.FromSeconds(2));
                parts.Add($"second press closed: {ControlCenter.ControlCenterWindow.Current is null}");
            }
            else parts.Add("control center didn't open from the bar");

            // 1.x's own glass for the bar: the bar changes, the dock keeps its own.
            var glassBefore = bar.Glass;
            shared.TopBar.Backdrop = BackdropKind.Acrylic;
            await Task.Delay(1500);
            parts.Add($"glass {glassBefore}, its own acrylic: {bar.Glass} ({bar.GlassStatus}), the dock's still {host.Dock.Glass}");
            Save("bar-acrylic", new Win32.RECT { Left = screen.X, Top = screen.Y, Right = screen.X + screen.Width, Bottom = screen.Y + Math.Min(screen.Height, r.Height + (int)(60 * bar.DpiScale)) });
            shared.TopBar.Backdrop = null;
            await Task.Delay(1000);

            // The dock on a side: the bar stays across the screen and its widget keeps its wide layout.
            if (widget is not null)
            {
                var edge = shared.Edge;
                int? wideBefore = bar.ScreenRectOf(widget.Id)?.Width;
                shared.Edge = DockEdge.Left;
                await Task.Delay(2500);
                int? wideAfter = bar.ScreenRectOf(widget.Id)?.Width;
                var d = host.Dock.WindowRect;
                double stripEnd = bar.ReservedStrip?.Bottom ?? 0;
                parts.Add($"dock on the left: bar on {bar.EdgeOf}, the bar's widget {wideBefore?.ToString() ?? "(none)"} -> {wideAfter?.ToString() ?? "(none)"} px wide, "
                    + $"dock at {d.X},{d.Y} {d.Width}x{d.Height}, below the bar's strip ({stripEnd}): {d.Y >= stripEnd}");
                ShotScreen("screen-bar-dock-left");
                shared.Edge = edge;
                await Task.Delay(1500);
            }

            shared.TopBar.Enabled = false;
            await Until(() => host.Bar is null, TimeSpan.FromSeconds(2));
            await Task.Delay(1500);
            parts.Add($"off: bar gone {host.Bar is null}, work area top {host.Dock.WorkArea.Y}, widget back on the dock {host.Dock.ItemIds.Contains("widget:" + widget?.Widget)}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: top bar", e);
        }
        finally
        {
            ControlCenter.ControlCenterWindow.Current?.Close();
            shared.TopBar.Enabled = was;
            if (widget is not null && widget.Surface != surface)
            {
                widget.Surface = surface;
                shared.NotifyItemsChanged();
            }
            _topBar ??= string.Join(", ", parts);
        }
        await Task.Delay(500);
    }

    private string? _topBar;

    /// <summary>
    /// Faz 5's widgets: a row of them on the dock, then a to do widget's panel: opened by a click, two tasks typed in,
    /// one ticked off, and closed. Everything is taken off again, the data file too.
    /// </summary>
    private async Task WidgetsTest()
    {
        var shared = host.Shared;
        var parts = new List<string>();
        var added = new List<DockItemNode>();
        string? todoFile = null;
        try
        {
            (string Type, string Variant)[] row = [("world-clock", "multi"), ("focus", "default"), ("hydration", "progress"), ("habits", "rings"),
                ("event-countdown", "next"), ("time-progress", "bar"), ("countdown", "default"), ("chance", "dice")];
            foreach (var (type, variant) in row)
            {
                var node = DockItemNode.NewWidget(type, variant);
                shared.AddItem(node);
                added.Add(node);
            }
            await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null), TimeSpan.FromSeconds(6));
            await Task.Delay(1200);
            parts.Add($"drawn {added.Count(n => host.LastWidgetView(n.Id) is not null)} of {added.Count}, with panels {added.Count(n => host.LastWidgetPanel(n.Id) is not null)}");
            Shot("dock-widgets");
            foreach (var node in added) shared.RemoveItem(node.Id);
            added.Clear();
            await Task.Delay(800);

            // 1.x's familiar cards side by side, then the same without cards.
            foreach (var (name, cards) in new[] { ("dock-cards", new[] { ("clock", "analog"), ("weather", "current"), ("notes", "sticky"), ("media", "full") }),
                ("dock-cards-more", new[] { ("status", "rings"), ("system", "numbers"), ("network", "chart"), ("clock", "calendar") }) })
            {
                foreach (var (type, variant) in cards)
                {
                    var node = DockItemNode.NewWidget(type, variant);
                    shared.AddItem(node);
                    added.Add(node);
                }
                await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null), TimeSpan.FromSeconds(6));
                await Task.Delay(4000);
                Shot(name);
                // The first two cards' panels, over the row they belong to.
                foreach (var node in added.Take(2).ToList())
                {
                    host.Dock.SimulatePress(node.Id);
                    await Until(() => Dock.WidgetPanelWindow.Current is not null, TimeSpan.FromSeconds(2));
                    await Task.Delay(1300);
                    if (Dock.WidgetPanelWindow.Current is not { } open) continue;
                    var pr = open.Rect;
                    int pm = (int)(24 * host.Dock.DpiScale);
                    parts.Add($"{node.Widget} panel: {open.Summary}");
                    Save("widget-panel-" + node.Widget, new Win32.RECT { Left = pr.X - pm, Top = pr.Y - pm, Right = pr.X + pr.Width + pm, Bottom = host.Dock.WindowRect.Y + host.Dock.WindowRect.Height });
                    open.Close();
                    await Task.Delay(400);
                }
                if (name == "dock-cards-more")
                {
                    shared.SeamlessWidgets = true;
                    await Task.Delay(900);
                    Shot("dock-seamless");
                    shared.SeamlessWidgets = false;
                }
                foreach (var node in added) shared.RemoveItem(node.Id);
                added.Clear();
                await Task.Delay(800);
            }

            (string Type, string Variant)[] system = [("disk", "bar"), ("gpu", "numbers"), ("temperatures", "number"), ("network", "chart"), ("network-info", "signal"), ("ping", "chart"),
                ("recycle-bin", "details"), ("health", "ring"), ("status", "rings")];
            foreach (var (type, variant) in system)
            {
                var node = DockItemNode.NewWidget(type, variant);
                shared.AddItem(node);
                added.Add(node);
            }
            await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null), TimeSpan.FromSeconds(6));
            await Task.Delay(5500);
            parts.Add($"system row drawn {added.Count(n => host.LastWidgetView(n.Id) is not null)} of {added.Count}: "
                + string.Join(" / ", added.Select(n => n.Widget + " " + string.Join(" ", host.LastWidgetView(n.Id) is { } v ? Texts(v.Root).Take(3) : []))));
            Shot("dock-widgets-system");
            var health = added.First(n => n.Widget == "health");
            host.Dock.SimulatePress(health.Id);
            await Until(() => Dock.WidgetPanelWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(900);
            if (Dock.WidgetPanelWindow.Current is { } healthPanel)
            {
                var hr = healthPanel.Rect;
                int hm = (int)(24 * host.Dock.DpiScale);
                parts.Add($"health panel {hr.Width}x{hr.Height}: {healthPanel.Summary}");
                Save("widget-panel-health", new Win32.RECT { Left = hr.X - hm, Top = hr.Y - hm, Right = hr.X + hr.Width + hm, Bottom = host.Dock.WindowRect.Y + host.Dock.WindowRect.Height + hm });
                healthPanel.Close();
                await Task.Delay(400);
            }
            foreach (var node in added) shared.RemoveItem(node.Id);
            added.Clear();
            await Task.Delay(800);

            // Online widgets: real answers from Open-Meteo, CoinGecko, Frankfurter, Stooq, feeds and Nager.Date.
            (string Type, string Variant)[] online = [("weather", "current"), ("air-quality", "ring"), ("sky", "both"), ("crypto", "single"),
                ("currency", "single"), ("stocks", "single"), ("news", "ticker"), ("holidays", "next"), ("prayer", "next")];
            foreach (var (type, variant) in online)
            {
                var node = DockItemNode.NewWidget(type, variant);
                shared.AddItem(node);
                added.Add(node);
            }
            await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null), TimeSpan.FromSeconds(6));
            await Task.Delay(6000);
            parts.Add($"online row drawn {added.Count(n => host.LastWidgetView(n.Id) is not null)} of {added.Count}: "
                + string.Join(" / ", added.Select(n => n.Widget + " " + string.Join(" ", host.LastWidgetView(n.Id) is { } v ? Texts(v.Root).Take(3) : []))));
            Shot("dock-widgets-online");
            var weather = added.First(n => n.Widget == "weather");
            host.Dock.SimulatePress(weather.Id);
            await Until(() => Dock.WidgetPanelWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(900);
            if (Dock.WidgetPanelWindow.Current is { } weatherPanel)
            {
                var wr = weatherPanel.Rect;
                int wm = (int)(24 * host.Dock.DpiScale);
                parts.Add($"weather panel {wr.Width}x{wr.Height}: {weatherPanel.Summary}");
                Save("widget-panel-weather", new Win32.RECT { Left = wr.X - wm, Top = wr.Y - wm, Right = wr.X + wr.Width + wm, Bottom = host.Dock.WindowRect.Y + host.Dock.WindowRect.Height + wm });
                weatherPanel.Close();
                await Task.Delay(400);
            }
            foreach (var node in added) shared.RemoveItem(node.Id);
            added.Clear();
            await Task.Delay(800);

            // The dock's own widgets: the player, the volume, the screen, the radios, the power mode, screenshots.
            (string Type, string Variant)[] own = [("media", "full"), ("audio", "slider"), ("display", "slider"), ("radios", "buttons"),
                ("power-mode", "buttons"), ("screenshot", "buttons"), ("control-center", "icon"), ("clipboard", "latest"), ("battery-devices", "multi"), ("assistant", "status"), ("do-not-disturb", "status"), ("drawing", "thumb")];
            foreach (var (type, variant) in own)
            {
                var node = DockItemNode.NewWidget(type, variant);
                shared.AddItem(node);
                added.Add(node);
            }
            await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null), TimeSpan.FromSeconds(4));
            await Task.Delay(2500);
            parts.Add($"dock row drawn {added.Count(n => host.LastWidgetView(n.Id) is not null)} of {added.Count}: "
                + string.Join(" / ", added.Select(n => n.Widget + " " + string.Join(" ", host.LastWidgetView(n.Id) is { } v ? Texts(v.Root).Take(3) : []))));
            Shot("dock-widgets-own");
            await DrawingTest(added.First(n => n.Widget == "drawing").Id, parts);
            // The clipboard widget catches what is copied (memory only).
            var clip = added.First(n => n.Widget == "clipboard");
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText("DockHub measure copy");
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            await Until(() => host.LastWidgetView(clip.Id) is { } cv && Texts(cv.Root).Any(t => t.Contains("measure copy", StringComparison.Ordinal)), TimeSpan.FromSeconds(4));
            parts.Add("clipboard caught a copy: " + (host.LastWidgetView(clip.Id) is { } cv2 && Texts(cv2.Root).Any(t => t.Contains("measure copy", StringComparison.Ordinal))));
            var media = added.First(n => n.Widget == "media");
            host.Dock.SimulatePress(media.Id);
            await Until(() => Dock.WidgetPanelWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(700);
            if (Dock.WidgetPanelWindow.Current is { } mediaPanel)
            {
                parts.Add($"media panel: {mediaPanel.Summary}");
                mediaPanel.Close();
                await Task.Delay(300);
            }
            foreach (var node in added) shared.RemoveItem(node.Id);
            added.Clear();
            await Task.Delay(800);

            // Planning widgets; a reminder that passed while DockHub was closed rings at once as a notification.
            string remindersFile = Path.Combine(Program.Paths.Data, "reminders.json");
            bool hadReminders = File.Exists(remindersFile);
            if (!hadReminders)
            {
                Directory.CreateDirectory(Program.Paths.Data);
                File.WriteAllText(remindersFile, """{"items":[{"id":"measure","text":"Stretch your legs","due":"2020-01-01T10:00:00"}]}""");
            }
            (string Type, string Variant)[] planning = [("alarm", "default"), ("reminders", "next"), ("calendar", "next"), ("meetings", "ring"),
                ("stack", "details"), ("speed-test", "number"), ("pet", "named"), ("sports", "score")];
            foreach (var (type, variant) in planning)
            {
                var node = DockItemNode.NewWidget(type, variant);
                shared.AddItem(node);
                added.Add(node);
            }
            await Until(() => added.All(n => host.LastWidgetView(n.Id) is not null) && (hadReminders || Notifier.Last is not null), TimeSpan.FromSeconds(5));
            await Task.Delay(800);
            parts.Add($"planning row drawn {added.Count(n => host.LastWidgetView(n.Id) is not null)} of {added.Count}: "
                + string.Join(" / ", added.Select(n => n.Widget + " " + string.Join(" ", host.LastWidgetView(n.Id) is { } v ? Texts(v.Root).Take(3) : [])))
                + $", notification: {Notifier.Last ?? "none"}");
            Shot("dock-widgets-planning");
            // What the daily summary would be written from; nothing goes to any provider.
            var facts = await host.Summary.FactsAsync().WaitAsync(TimeSpan.FromSeconds(50));
            parts.Add($"daily facts: {facts.Calendar.Count} events, {facts.Todos.Count} to-dos, {facts.Reminders.Count} reminders, weather '{facts.Weather ?? "none"}'");
            foreach (var node in added) shared.RemoveItem(node.Id);
            added.Clear();
            if (!hadReminders) try { File.Delete(remindersFile); } catch (IOException) { }
            // The pet alone, so it has its place on the screen; with full motion, which Windows Server has off.
            var motion = shared.Motion;
            shared.Motion = MotionPreference.Full;
            var pet = DockItemNode.NewWidget("pet", "pet");
            shared.AddItem(pet);
            await Until(() => host.LastWidgetView(pet.Id) is not null, TimeSpan.FromSeconds(4));
            await Task.Delay(900);
            bool walks = host.Pets?.Start() == true;
            await Task.Delay(2600);
            ShotScreen("pet-walk");
            bool under = host.Pets?.Walking == true;
            host.Pets?.Stop();
            parts.Add($"pet went for a walk: {walks} (motion {host.Dock.Motion}, full screen {host.Dock.FullscreenApp}, hidden {host.Dock.Hidden}), still walking: {under}, stopped: {host.Pets?.Walking == false}");
            shared.RemoveItem(pet.Id);
            shared.Motion = motion;
            await Task.Delay(800);

            var todo = DockItemNode.NewWidget("todo", "list");
            shared.AddItem(todo);
            added.Add(todo);
            todoFile = Path.Combine(Program.Paths.Data, $"todo-{todo.Id}.json");
            await Until(() => host.LastWidgetPanel(todo.Id) is not null, TimeSpan.FromSeconds(4));
            await Task.Delay(800);
            host.Dock.SimulatePress(todo.Id);
            await Until(() => Dock.WidgetPanelWindow.Current is not null, TimeSpan.FromSeconds(3));
            await Task.Delay(600);
            if (Dock.WidgetPanelWindow.Current is not { } panel)
            {
                parts.Add("the to do panel didn't open");
                return;
            }
            var p = panel.Rect;
            parts.Add($"panel at {p.X},{p.Y} {p.Width}x{p.Height}, above the dock: {p.Y + p.Height <= host.Dock.WindowRect.Y + 4}: {panel.Summary}");
            panel.Press("add", "Buy milk");
            await Task.Delay(500);
            panel.Press("add", "Water the plants");
            await Until(() => panel.Summary.Contains("Water the plants"), TimeSpan.FromSeconds(3));
            await Task.Delay(500);
            parts.Add($"two typed: {panel.Summary}");
            var shotRect = panel.Rect;
            int m = (int)(24 * host.Dock.DpiScale);
            Save("widget-panel-todo", new Win32.RECT { Left = shotRect.X - m, Top = shotRect.Y - m, Right = shotRect.X + shotRect.Width + m, Bottom = host.Dock.WindowRect.Y + host.Dock.WindowRect.Height + m });
            string? first = File.Exists(todoFile) && JsonNode.Parse(File.ReadAllText(todoFile))?["items"] is JsonArray items && items.Count > 0
                ? items[0]?["id"]?.GetValue<string>() : null;
            if (first is not null)
            {
                panel.Press("done:" + first);
                await Until(() => !panel.Summary.Contains("Buy milk") || panel.Summary.Contains("Bring back"), TimeSpan.FromSeconds(3));
                await Task.Delay(400);
                parts.Add($"ticked: {panel.Summary}");
            }
            else parts.Add($"no data file at {todoFile}");
            panel.Close();
            await Task.Delay(400);
            parts.Add($"closed: {Dock.WidgetPanelWindow.Current is null}, dock shows \"{string.Join(" ", host.LastWidgetView(todo.Id) is { } v ? Texts(v.Root) : [])}\"");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: widgets", e);
        }
        finally
        {
            Dock.WidgetPanelWindow.Current?.Close();
            foreach (var node in added) shared.RemoveItem(node.Id);
            try { if (todoFile is not null) File.Delete(todoFile); } catch (IOException) { }
            _widgets ??= string.Join(", ", parts);
        }
        await Task.Delay(500);
    }

    private static IEnumerable<string> Texts(JsonNode? node)
    {
        if (node is JsonObject o)
        {
            if (o["text"] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0) yield return s;
            foreach (var pair in o)
                foreach (string t in Texts(pair.Value)) yield return t;
        }
        else if (node is JsonArray a)
            foreach (var child in a)
                foreach (string t in Texts(child)) yield return t;
    }

    private string? _widgets;

    /// <summary>
    /// 1.x's docks on every display. The CI machine has one display: the setting is turned on (no dock should open),
    /// then a dock "for another display" is opened on it, a widget is moved there and back, and it closes.
    /// </summary>
    /// <summary>The drawing board: a line drawn with the mouse, its picture on the dock, the PNG, and the pen over the whole screen.</summary>
    private async Task DrawingTest(string id, List<string> parts)
    {
        try
        {
            host.Dock.SimulatePress(id);
            await Until(() => Drawing.DrawingWindow.Current is not null, TimeSpan.FromSeconds(3));
            if (Drawing.DrawingWindow.Current is not { } board)
            {
                parts.Add("drawing board: didn't open");
                return;
            }
            await Task.Delay(700);
            await Drag(board.PaperRect);
            await Task.Delay(500);
            string made = $"{board.Sketch.Strokes.Count} lines, {board.Sketch.Strokes.FirstOrDefault()?.Points.Count / 2} points [{string.Join(" ", board.Sketch.Strokes.FirstOrDefault()?.Points.Select(p => p.ToString("0")) ?? [])}], pointer {Pointer()} for {board.PaperRect.X},{board.PaperRect.Y}";
            ShotScreen("drawing-board");
            byte[] png = await board.PngAsync();
            board.Close();
            await Task.Delay(400);
            int kinds = host.LastWidgetView(id) is { } view && view.Root.ToJsonString().Contains("pixels", StringComparison.Ordinal) ? 1 : 0;
            Drawing.ScreenDrawing.Toggle(host);
            await Task.Delay(900);
            var screen = Displays.All()[0].WorkArea;
            await Drag(new Windows.Graphics.RectInt32(screen.Left + screen.Width / 4, screen.Top + screen.Height / 3, screen.Width / 2, screen.Height / 3));
            await Task.Delay(400);
            string over = $"{Drawing.ScreenDrawing.Lines} lines on the screen";
            ShotScreen("drawing-screen");
            Drawing.ScreenDrawing.Close();
            await Task.Delay(300);
            parts.Add($"drawing board: {made}, png {png.Length / 1024} KB, picture on the dock: {kinds == 1}, {over}, closed: {!Drawing.ScreenDrawing.IsOpen}");
        }
        catch (Exception e)
        {
            parts.Add("drawing board failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: drawing", e);
        }

        static string Pointer()
        {
            Win32.GetCursorPos(out var p);
            return $"{p.X},{p.Y}";
        }

        static async Task Drag(Windows.Graphics.RectInt32 r)
        {
            Move(r.X + r.Width / 5, r.Y + r.Height / 2);
            await Task.Delay(150);
            mouse_event(0x0002 /* LEFTDOWN */, 0, 0, 0, 0);
            for (int i = 1; i <= 24; i++)
            {
                Move(r.X + r.Width / 5 + r.Width * 3 / 5 * i / 24, r.Y + r.Height / 2 + (int)(r.Height / 4 * Math.Sin(i / 3.0)));
                await Task.Delay(25);
            }
            mouse_event(0x0004 /* LEFTUP */, 0, 0, 0, 0);
        }
    }

    /// <summary>Moves the mouse as its driver would: SetCursorPos alone doesn't tell a window that the pointer moved or left.</summary>
    private static void Move(int x, int y)
    {
        var screen = DisplayArea.Primary.OuterBounds;
        mouse_event(0x8001 /* MOVE, ABSOLUTE */, (int)(((x - screen.X) * 65536L + 32768) / screen.Width), (int)(((y - screen.Y) * 65536L + 32768) / screen.Height), 0, 0);
    }

    private async Task DisplayDocksTest()
    {
        var shared = host.Shared;
        var parts = new List<string>();
        var widget = shared.Items.FirstOrDefault(i => i.Kind == DockItemKind.Widget && i.Surface is null);
        try
        {
            shared.ShowOnAllDisplays = true;
            await Task.Delay(800);
            parts.Add($"displays {Displays.All().Count}, docks on other displays {host.SecondaryDocks.Count}");
            string device = Displays.All()[0].Device;
            var other = host.TestDisplayDock(device);
            if (other is null)
            {
                _displayDocks = string.Join(", ", parts) + ", test dock not made";
                return;
            }
            await Until(() => other.FirstFrame is not null, TimeSpan.FromSeconds(4));
            await Task.Delay(1200);
            var r = other.WindowRect;
            var main = host.Dock.WindowRect;
            parts.Add($"test dock at {r.X},{r.Y} {r.Width}x{r.Height} (main {main.X},{main.Y} {main.Width}x{main.Height}), items: {string.Join(" ", other.ItemIds)}");
            if (widget is not null)
            {
                widget.Display = device;
                shared.NotifyItemsChanged();
                await Task.Delay(1500);
                string id = "widget:" + widget.Widget;
                parts.Add($"{widget.Widget} moved: on the test dock {other.ItemIds.Contains(id)}, left the main dock {!host.Dock.ItemIds.Contains(id)}");
                ShotScreen("screen-display-docks");
                widget.Display = null;
                shared.NotifyItemsChanged();
                await Task.Delay(900);
                parts.Add($"back: on the main dock {host.Dock.ItemIds.Contains(id)}, off the test dock {!other.ItemIds.Contains(id)}");
            }
            else
            {
                ShotScreen("screen-display-docks");
            }
            host.TestDisplayDock(null);
            await Task.Delay(600);
            parts.Add($"closed: {host.SecondaryDocks.Count == 0}, main dock {host.Dock.WindowRect.Width}x{host.Dock.WindowRect.Height}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: display docks", e);
        }
        finally
        {
            if (widget is not null && widget.Display is not null)
            {
                widget.Display = null;
                shared.NotifyItemsChanged();
            }
            if (host.SecondaryDocks.Count > 0) host.TestDisplayDock(null);
            shared.ShowOnAllDisplays = false;
            _displayDocks = string.Join(", ", parts);
        }
    }

    private string? _displayDocks;

    /// <summary>A file dropped at the start of the bar is pinned first; dropping it again pins nothing more.</summary>
    private async Task PinByDrop()
    {
        var dock = host.Dock;
        var shared = host.Shared;
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "charmap.exe");
        int before = shared.Items.Count;
        dock.PinPaths(new[] { path }, -100000);
        dock.PinPaths(new[] { path }, 0);
        await Task.Delay(1000);
        var first = shared.Items.FirstOrDefault(i => !i.PinnedEnd);
        bool pinnedFirst = string.Equals(first?.Path, path, StringComparison.OrdinalIgnoreCase);
        int added = shared.Items.Count - before;
        Shot("dock-dropped");
        if (first is not null && pinnedFirst) shared.RemoveItem(first.Id);
        await Task.Delay(800);
        _drop = $"pinned first: {pinnedFirst}, added: {added}";
    }

    private string? _drop;

    /// <summary>A group of three system apps: a click opens it as a grid beyond the dock.</summary>
    private async Task Group()
    {
        var dock = host.Dock;
        var shared = host.Shared;
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var group = DockItemNode.Group("Tools", new[] { "notepad.exe", "charmap.exe", "calc.exe", "mspaint.exe", "cmd.exe" }
            .Select(exe => DockItemNode.App(Path.Combine(system, exe))));
        shared.AddItem(group);
        try
        {
            await Task.Delay(1200);
            bool opened = dock.OpenFirstGroup();
            await Task.Delay(1000);
            ShotAbove("dock-group", 320);
            _group = $"opened: {opened}, shown: {dock.OpenGroupName ?? "(none)"}, control styles: {App.Current.EnsureControlResources()}";
            dock.CloseGroup();
            await Task.Delay(400);
        }
        finally
        {
            shared.RemoveItem(group.Id);
            await Task.Delay(1000);
        }
    }

    private string? _group;

    /// <summary>Auto-hide on: the dock should slide away by itself, come back when asked, and stay when it goes off.</summary>
    private async Task AutoHide()
    {
        var dock = host.Dock;
        var shared = host.Shared;
        // Earlier tests leave the pointer on the dock, which keeps it shown.
        Move(dock.WorkArea.X + dock.WorkArea.Width / 2, dock.WorkArea.Y + dock.WorkArea.Height / 2);
        await Task.Delay(500);
        shared.AutoHide = true;
        await Until(() => dock.Hidden, TimeSpan.FromSeconds(5));
        bool hid = dock.Hidden;
        string kept = $" ({dock.KeptBy})";
        await Task.Delay(900);
        Shot("dock-autohide-hidden");
        dock.Reveal();
        await Task.Delay(900);
        bool came = !dock.Hidden;
        Shot("dock-autohide-shown");
        shared.AutoHide = false;
        await Task.Delay(2500);
        _autoHide = $"hid by itself: {hid}{kept}, came back: {came}, stays after turning it off: {!dock.Hidden}";
    }

    private string? _autoHide;

    /// <summary>The first step after which maximized windows would lie under the dock.</summary>
    private string? _stripLost;

    /// <summary>
    /// Opens Notepad (pinned on a new dock) and Character Map (not pinned): Notepad's pin gets a running mark and
    /// Character Map a place of its own. Only the processes started here are closed afterwards.
    /// </summary>
    private async Task RunningApps()
    {
        var dock = host.Dock;
        int before = dock.RunningAppCount;
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var started = new List<Process>();
        // Notepad opens a file whose name carries a count, as mail and chat apps put one in their titles: its pin gets a badge.
        string note = Path.Combine(Path.GetTempPath(), "(3) DockHub badge.txt");
        File.WriteAllText(note, "DockHub");
        foreach (var (exe, args) in new[] { ("notepad.exe", $"\"{note}\""), ("charmap.exe", "") })
        {
            try
            {
                if (Process.Start(new ProcessStartInfo(Path.Combine(system, exe), args) { UseShellExecute = true }) is { } process) started.Add(process);
            }
            catch (Exception e)
            {
                Log.Warn($"measurement: {exe} didn't start: {e.Message}");
            }
        }
        await Until(() => dock.RunningAppCount >= before + started.Count, TimeSpan.FromSeconds(8));
        await Task.Delay(1200);
        Shot("dock-running");
        _running = [.. dock.RunningSummary()];
        if (dock.SimulateHoverRunning())
        {
            await Task.Delay(900);
            Shot("dock-running-label");
            _labels.Add($"running: {dock.LabelText ?? "(none)"}");
            dock.EndHover();
            await Task.Delay(600);
        }
        await Preview();
        await SnapWindow();
        await DragZonesTest();
        await RoutinesTest();
        await ExtrasTest();
        foreach (var process in started)
        {
            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch (Exception)
            {
                // Gone already.
            }
            process.Dispose();
        }
        try
        {
            File.Delete(note);
        }
        catch (IOException)
        {
            // Notepad may still hold it for a moment; it is in the temp folder.
        }
        await Task.Delay(1500);
    }

    private string? _plugins;

    /// <summary>A shipped launcher plugin from the Start menu: found by name, opened by its alias, a list and an action.</summary>
    private async Task PluginTest()
    {
        var parts = new List<string>();
        try
        {
            parts.Add($"{host.Plugins.Catalog.All.Count} plugins, web view before: {DockHub.Web.WebViews.Used}");
            if (DockHub.Start.StartMenuWindow.Open(host, host.Dock, null) is not { } menu)
            {
                _plugins = "the menu didn't open";
                return;
            }
            menu.Search("colors");
            await Task.Delay(300);
            parts.Add("found: " + menu.Shown.Contains("Colors"));
            var clock = Stopwatch.StartNew();
            menu.Search("color #3478F6");
            await Until(() => menu.IsClosed || menu.PluginRows.Count > 0 || menu.PluginShows == DockHub.Core.Plugins.PluginViewKind.Problem, TimeSpan.FromSeconds(25));
            parts.Add($"{menu.PluginMode} after {clock.ElapsedMilliseconds} ms: {menu.PluginShows} {string.Join(" / ", menu.PluginRows)}{(menu.PluginRows.Count == 0 ? menu.ChatText : "")}");
            if (menu.IsClosed) parts.Add("the menu closed while the plugin started");
            await Task.Delay(400);
            ShotScreen("start-plugin");
            menu.Close();
            if (DockHub.Start.StartMenuWindow.Open(host, host.Dock, null) is { } second)
            {
                await Task.Delay(400);
                clock.Restart();
                second.Search("dev hello");
                await Until(() => second.IsClosed || second.PluginRows.Count > 0 || second.PluginShows == DockHub.Core.Plugins.PluginViewKind.Problem, TimeSpan.FromSeconds(25));
                parts.Add($"{second.PluginMode} after {clock.ElapsedMilliseconds} ms: {second.PluginRows.Count} rows, first {second.PluginRows.FirstOrDefault()}" + (second.PluginMode is null ? $", shown {string.Join(" / ", second.Shown.Take(3))}, enabled {string.Join(" ", host.Plugins.Catalog.Enabled.Select(p => p.Id))}" : ""));
                second.Close();
            }
            parts.Add($"running {host.Plugins.Running}");
            if (Settings.SettingsWindow.Open(host, "plugins") is { } settings)
            {
                await Until(() => settings.PluginsShown.Store > 0, TimeSpan.FromSeconds(8));
                await Task.Delay(700);
                parts.Add($"page: {settings.PluginsShown.Installed} installed, {settings.PluginsShown.Store} in the store");
                ShotScreen("settings-plugins");
                settings.Close();
            }
            host.Plugins.StopAll();
            parts.Add($"stopped, running {host.Plugins.Running}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: plugins", e);
        }
        finally
        {
            DockHub.Start.StartMenuWindow.Current?.Close();
        }
        _plugins = string.Join("; ", parts);
    }

    private string? _languages;

    /// <summary>The app in German and Spanish: its settings, the Start menu and a widget's own words.</summary>
    private async Task LanguageTest()
    {
        var parts = new List<string>();
        var before = host.Shared.Language;
        try
        {
            foreach (var language in new[] { UiLanguage.German, UiLanguage.Spanish })
            {
                host.Shared.Language = language;
                Settings.SettingsWindow.Open(host, "behavior");
                await Task.Delay(900);
                ShotScreen($"settings-{Strings.Code}");
                Settings.SettingsWindow.Current?.Close();
                if (DockHub.Start.StartMenuWindow.Open(host, host.Dock, null) is { } menu)
                {
                    await Task.Delay(700);
                    ShotScreen($"start-menu-{Strings.Code}");
                    menu.Close();
                }
                parts.Add($"{Strings.Code}: {Strings.Settings}, {Strings.PageBehavior}, {Strings.Minutes(5)}");
            }
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: languages", e);
        }
        finally
        {
            host.Shared.Language = before;
            _languages = string.Join("; ", parts);
        }
    }

    private string? _webWidgets;

    /// <summary>
    /// An HTML widget from a package: what the install asks, its page on the dock (settings, storage, a blocked address,
    /// a menu entry), a live activity and an alert in the notch, the desktop, a new version, and its removal.
    /// </summary>
    private async Task WebWidgetTest()
    {
        var parts = new List<string>();
        var shared = host.Shared;
        var service = host.WebWidgets;
        string temp = Path.Combine(Path.GetTempPath(), "dockhub-web-widget");
        bool notch = shared.MediaNotch;
        try
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            string Package(string version)
            {
                string folder = Path.Combine(temp, version);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "manifest.json"), """
                    { "id": "test.dockhub.page", "name": "Test page", "version": "VERSION", "author": "DockHub", "description": "A page for the measurement.",
                      "variants": [ { "id": "standard", "name": "Standard", "size": "standard" }, { "id": "wide", "name": "Wide", "size": "wide" } ],
                      "settings": [ { "key": "name", "type": "text", "label": "Name", "default": "there" } ],
                      "permissions": { "network": [], "notifications": false, "activities": true } }
                    """.Replace("VERSION", version));
                File.WriteAllText(Path.Combine(folder, "index.html"), """
                    <!doctype html><meta charset="utf-8">
                    <style>body{margin:0;height:44px;display:flex;align-items:center;gap:8px;padding:0 8px;box-sizing:border-box;font:600 13px var(--dh-font);color:var(--dh-text)}i{width:10px;height:26px;border-radius:5px;background:var(--dh-accent)}</style>
                    <i></i><span id="t"></span>
                    <script>
                    (async () => {
                      const s = {};
                      const show = v => { s.name = v.name; document.getElementById('t').textContent = 'Hello ' + v.name; };
                      const tell = () => dockhub.contextMenu.set([{ id: 'x', label: 'Hello ' + s.name + ', stored ' + s.stored + ', blocked ' + s.blocked + ', notify ' + s.notify + ', size ' + dockhub.size }]);
                      show(await dockhub.settings.get());
                      dockhub.settings.onChange(v => { show(v); tell(); });
                      dockhub.onSize(tell);
                      await dockhub.storage.set('k', 41);
                      s.stored = await dockhub.storage.get('k') + 1;
                      s.blocked = await dockhub.http.request({ url: 'https://example.com/' }).then(() => 'no', () => 'yes');
                      s.notify = await dockhub.notify({ title: 'x' }).then(() => 'allowed', () => 'refused');
                      await dockhub.activity.start({ id: 'run', title: 'Test timer', countdown: 90, icon: 'E916' }).catch(e => s.stored += ' ' + e.message);
                      tell();
                    })();
                    </script>
                    """);
                string file = Path.Combine(temp, version + ".dockwidget");
                System.IO.Compression.ZipFile.CreateFromDirectory(folder, file);
                return file;
            }

            shared.MediaNotch = true;
            string first = Package("1.0.0"), second = Package("1.1.0");
            // As Explorer would: another start leaves the file and this one asks.
            DockHub.Web.WebWidgetService.HandOver(host.Store.Paths, first);
            parts.Add("handed over: " + service.TakeHandedPackage());
            await Task.Delay(900);
            ShotScreen("settings-webwidgets");
            var manifest = DockHub.Core.WebWidgets.WebWidgetCatalog.Inspect(first, out _, out string? error);
            if (manifest is null)
            {
                parts.Add("package refused: " + error);
                return;
            }
            service.Install(manifest);
            var node = DockItemNode.NewWidget(manifest.WidgetId, "standard");
            shared.AddItem(node);
            DockHub.Web.WebWidgetView? View() => host.Dock.Items.FirstOrDefault(i => i.Id == node.Id)?.Web;
            string Told() => View()?.Menu.FirstOrDefault().Label ?? "nothing";
            var clock = Stopwatch.StartNew();
            await Until(() => View() is { Menu.Count: > 0 } || View()?.State.StartsWith("failed") == true, TimeSpan.FromSeconds(20));
            parts.Add($"page {View()?.State} after {clock.ElapsedMilliseconds} ms: {Told()}");
            await Task.Delay(600);
            Shot("dock-webwidget");
            parts.Add($"notch: {host.Notch?.ActivityText ?? "nothing"}");
            ShotScreen("notch-live");

            node.SetSetting("values", new System.Text.Json.Nodes.JsonObject { ["name"] = "kanka" });
            node.Variant = "wide";
            shared.NotifyItemsChanged();
            await Until(() => Told().Contains("kanka") && Told().Contains("wide"), TimeSpan.FromSeconds(3));
            parts.Add($"changed: {Told()}, width {View()?.Width}");

            var alert = DockHub.Core.Media.ActivityRequest.FromJson(new System.Text.Json.Nodes.JsonObject { ["id"] = "a", ["title"] = "Build failed", ["detail"] = "main" }, DockHub.Core.Media.ActivityRequest.Kind.Alert, "Test page");
            parts.Add($"alert: {service.Apply(alert) ?? "shown"}, {host.Notch?.ActivityText}");

            var before = View();
            if (DockHub.Core.WebWidgets.WebWidgetCatalog.Inspect(second, out _, out _) is { } newer) service.Install(newer);
            await Until(() => View() is { State: "loaded", Menu.Count: > 0 }, TimeSpan.FromSeconds(10));
            parts.Add($"updated: {service.Catalog.Installed.FirstOrDefault(m => m.Id == manifest.Id)?.Version}, same place {ReferenceEquals(before, View())}, {View()?.State}");

            DockHub.Core.Desktop.DesktopStacks.ToDesktop(node, null);
            node.DesktopSize = "medium";
            shared.NotifyItemsChanged();
            await Task.Delay(2500);
            parts.Add($"desktop: on the dock {View() is not null}, notch {host.Notch?.ActivityText ?? "nothing"}");
            if (Settings.SettingsWindow.Current is { } settings)
            {
                Settings.SettingsWindow.OpenWebWidget(host, node.Id);
                await Task.Delay(700);
                ShotScreen("settings-webwidget");
                parts.Add($"page: {settings.WebWidgetsShown.Installed} installed, {settings.WebWidgetsShown.Community} in the list");
                settings.Close();
            }
            await Task.Delay(400);
            ShotScreen("desktop-webwidget");

            service.Uninstall(manifest);
            await Task.Delay(2600);
            parts.Add($"removed: items {shared.Items.Count(i => i.Widget == manifest.WidgetId)}, folder {Directory.Exists(Path.Combine(service.Catalog.WidgetsDir, manifest.Id))}, notch {host.Notch?.ActivityText ?? "nothing"}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: web widgets", e);
        }
        finally
        {
            shared.MediaNotch = notch;
            Settings.SettingsWindow.Current?.Close();
            _webWidgets = string.Join("; ", parts);
        }
    }

    private string? _extras;

    /// <summary>A button per window, an app's menu, an icon pack, a theme from the store, a dock sound and sync between two PCs.</summary>
    private async Task ExtrasTest()
    {
        var parts = new List<string>();
        var dock = host.Dock;
        var shared = host.Shared;
        string temp = Path.Combine(Path.GetTempPath(), "dockhub-extras");
        try
        {
            Directory.CreateDirectory(temp);
            int before = dock.Items.Count;
            shared.CombineButtons = CombineButtons.Never;
            await Task.Delay(900);
            Shot("dock-windows");
            parts.Add($"per window: {dock.Items.Count(i => i.Window != 0)} buttons, {before} items before, {dock.Items.Count} now");
            shared.CombineButtons = CombineButtons.Always;
            await Task.Delay(600);
            parts.Add($"combined again: {dock.Items.Count(i => i.Window != 0)}");

            if (await dock.TryAppMenuAsync())
            {
                await Task.Delay(700);
                ShotScreen("screen-appmenu");
                parts.Add($"menu: {dock.CloseAppMenu()} entries");
            }

            string pack = Path.Combine(temp, "pack");
            Directory.CreateDirectory(pack);
            var pink = new byte[64 * 64 * 4];
            for (int i = 0; i < pink.Length; i += 4) (pink[i], pink[i + 1], pink[i + 2], pink[i + 3]) = (0xB6, 0x7E, 0xFF, 0xFF);
            Png.Write(Path.Combine(pack, "notepad.png"), pink, 64, 64);
            shared.IconPack = pack;
            await Task.Delay(900);
            Shot("dock-iconpack");
            parts.Add($"icon pack: {DockHub.Appearance.IconPacks.Count} picture");
            shared.IconPack = "";

            try
            {
                var themes = await DockHub.Appearance.ThemeStore.LoadAsync();
                var glass = host.Glass;
                DockHub.Appearance.ThemeStore.Apply(host, themes.First(t => t.Entry.Id == "aurora").Theme);
                await Task.Delay(900);
                Shot("dock-theme");
                string on = $"{shared.ThemeName} {shared.ThemeTint}";
                DockHub.Appearance.ThemeStore.Undo(host);
                await Task.Delay(500);
                parts.Add($"themes: {themes.Count}, on: {on}, undone: {shared.ThemeName is null && shared.ThemeTint is null && host.Glass == glass}");
            }
            catch (Exception e)
            {
                parts.Add("themes: " + e.Message.Split('\n')[0].Trim());
            }

            parts.Add($"sound: {DockHub.Appearance.DockSounds.Preview(DockHub.Core.Appearance.DockSound.Launch)}");

            // Another PC with a bigger dock wrote the shared file.
            var size = shared.Size;
            string cloud = Path.Combine(temp, "cloud");
            Directory.CreateDirectory(cloud);
            shared.SyncFolder = cloud;
            await Task.Delay(500);
            string file = Path.Combine(cloud, SyncFile.FileName);
            var mine = SyncFile.Parse(File.ReadAllText(file))!;
            mine.Settings["size"] = "Large";
            File.WriteAllText(file, new SyncFile("other", "Other PC", DateTime.UtcNow.AddSeconds(5), mine.Settings).ToJson());
            await Until(() => shared.Size == DockSize.Large, TimeSpan.FromSeconds(6));
            parts.Add($"sync: wrote {mine.DeviceId == shared.SyncDeviceId}, took {shared.Size}, no secrets {!File.ReadAllText(file).Contains("protected")}");
            shared.SyncFolder = null;
            shared.SyncDeviceId = null;
            shared.SyncAppliedAt = null;
            shared.Size = size;
            await Task.Delay(500);
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: extras", e);
        }
        finally
        {
            shared.CombineButtons = CombineButtons.Always;
            shared.IconPack = "";
            shared.SyncFolder = null;
        }
        _extras = string.Join("; ", parts);
    }

    private string? _routines;

    /// <summary>
    /// Scenes, the stage manager, an automation, focus mode, its sound and screen time, with Notepad and Character Map
    /// open. Everything set here is taken back.
    /// </summary>
    private async Task RoutinesTest()
    {
        var parts = new List<string>();
        var dock = host.Dock;
        var shared = host.Shared;
        nint notepad = dock.WindowOfExe("notepad.exe"), map = dock.WindowOfExe("charmap.exe");
        try
        {
            if (notepad == 0 || map == 0)
            {
                _routines = $"no windows (notepad {notepad != 0}, character map {map != 0})";
                return;
            }
            // A scene: saved, moved away from, opened.
            var work = WindowPlacer.WorkAreaOf(notepad);
            WindowPlacer.Place(notepad, DockHub.Core.Windowing.WindowLayout.Target(DockHub.Core.Windowing.SnapAction.Left, work));
            await Task.Delay(400);
            var saved = WindowPlacer.VisibleFrame(notepad);
            var scene = host.Scenes.Capture("Test");
            WindowPlacer.Place(notepad, DockHub.Core.Windowing.WindowLayout.Target(DockHub.Core.Windowing.SnapAction.TopRight, work));
            WindowTracker.Minimize(map);
            await Task.Delay(400);
            string did = await host.Scenes.OpenAsync(scene);
            await Task.Delay(600);
            var back = WindowPlacer.VisibleFrame(notepad);
            parts.Add($"scene: {scene.Apps.Count} apps, {did}, notepad back {Math.Abs(back.X - saved.X) <= 2 && Math.Abs(back.Width - saved.Width) <= 2}, map back {!WindowPlacer.IsMinimized(map)}");

            // The stage: one app stays, the other waits in the strip, a click swaps them, off restores.
            WindowTracker.Activate(map);
            await Task.Delay(700);
            shared.StageManager = true;
            await Task.Delay(1200);
            bool parked = WindowPlacer.IsMinimized(notepad);
            var strip = host.Stage.StripRect;
            ShotScreen("screen-stage");
            bool brought = host.Stage.BringFirst();
            await Task.Delay(1400);
            parts.Add($"stage: notepad waits {parked}, cards {host.Stage.Cards}, strip {strip.Width}x{strip.Height}, swapped {brought && !WindowPlacer.IsMinimized(notepad) && WindowPlacer.IsMinimized(map)}");
            shared.StageManager = false;
            await Task.Delay(700);
            parts.Add($"stage off: both back {!WindowPlacer.IsMinimized(notepad) && !WindowPlacer.IsMinimized(map)}");

            // An automation: while Character Map is open, focus is on; removed, it is undone.
            var rule = new DockHub.Core.Automations.AutomationRule
            {
                Name = "Test",
                Trigger = new() { Kind = DockHub.Core.Automations.AutomationKinds.AppOpen, Text = "charmap" },
                UndoWhenOver = true,
            };
            rule.Actions.Add(new() { Kind = DockHub.Core.Automations.AutomationKinds.Focus, Number = -1 });
            shared.FocusBlockedApps = new[] { "notepad" };
            shared.FocusHideDock = true;
            shared.SaveAutomation(rule);
            await Task.Delay(1000);
            bool on = host.Focus.Active;
            WindowTracker.Activate(map);
            await Task.Delay(500);
            WindowTracker.Activate(notepad);
            await Task.Delay(1200);
            parts.Add($"automation: focus {on}, paused {host.Focus.LastPaused ?? "nothing"} (minimized {WindowPlacer.IsMinimized(notepad)}), dock hides {dock.Surface.FocusHides}");
            host.Automations.Reset(rule.Id);
            shared.RemoveAutomation(rule.Id);
            await Task.Delay(500);
            parts.Add($"undone: focus {host.Focus.Active}, dock hides {dock.Surface.FocusHides}");

            host.Focus.Sounds.Play(DockHub.Core.Focus.FocusSound.Rain);
            await Task.Delay(700);
            parts.Add($"sound: {host.Focus.Sounds.Playing} (the CI machine may have no output)");
            host.Focus.Sounds.Play(DockHub.Core.Focus.FocusSound.None);
            parts.Add($"front app: {ForegroundApp.Read()?.Exe ?? "none"}");
        }
        catch (Exception e)
        {
            parts.Add("failed: " + e.Message.Split('\n')[0].Trim());
            Log.Error("measurement: routines", e);
        }
        finally
        {
            shared.StageManager = false;
            shared.FocusHideDock = false;
            shared.FocusBlockedApps = Array.Empty<string>();
            foreach (var rule in shared.Automations.ToArray()) shared.RemoveAutomation(rule.Id);
            host.FocusIfStarted?.End();
            if (notepad != 0) WindowPlacer.RestoreQuietly(notepad);
        }
        _routines = string.Join("; ", parts);
        await Task.Delay(500);
    }

    /// <summary>The windows of a running app as live pictures beyond the dock.</summary>
    private async Task Preview()
    {
        var dock = host.Dock;
        try
        {
            if (dock.SimulatePreview() is not { } shown)
            {
                _preview = "nothing to show";
                return;
            }
            await Task.Delay(900);
            var w = dock.WindowRect;
            var r = shown.Rect;
            int pad = (int)(12 * dock.DpiScale);
            Save("dock-preview", new Win32.RECT
            {
                Left = Math.Min(w.X, r.X) - pad,
                Top = Math.Min(w.Y, r.Y) - pad,
                Right = Math.Max(w.X + w.Width, r.X + r.Width) + pad,
                Bottom = Math.Max(w.Y + w.Height, r.Y + r.Height) + pad,
            });
            bool peeked = dock.SimulatePeek();
            if (peeked)
            {
                await Task.Delay(700);
                ShotScreen("screen-peek");
            }
            _preview = $"cards: {shown.Cards}, live pictures: {shown.Pictures}, at {r.X},{r.Y} {r.Width}x{r.Height}, peek: {peeked} (0x{Thumbnail.LastPeekResult:X8})";
        }
        catch (Exception e)
        {
            _preview = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: preview", e);
        }
        finally
        {
            dock.HidePreview();
            dock.EndHover();
        }
        await Task.Delay(500);
    }

    /// <summary>
    /// 1.x's window shortcut typed as a user would: Ctrl+Alt+Left puts Notepad on the left half, again on a third.
    /// </summary>
    private async Task SnapWindow()
    {
        var dock = host.Dock;
        nint notepad = dock.WindowOfExe("notepad.exe");
        if (notepad == 0)
        {
            _snap = "no Notepad window";
            return;
        }
        try
        {
            WindowTracker.Activate(notepad);
            await Task.Delay(500);
            var area = WindowPlacer.WorkAreaOf(notepad);
            Type(0x11, 0x12, 0x25); // Ctrl+Alt+Left
            await Task.Delay(600);
            var half = WindowPlacer.VisibleFrame(notepad);
            bool halfOk = half.Near(Core.Windowing.WindowLayout.Target(Core.Windowing.SnapAction.Left, area), 3);
            ShotScreen("screen-snap");
            Type(0x11, 0x12, 0x25);
            await Task.Delay(600);
            var third = WindowPlacer.VisibleFrame(notepad);
            bool thirdOk = third.Near(Core.Windowing.WindowLayout.Target(Core.Windowing.SnapAction.Left, area, 1), 3);
            _snap = $"left half: {halfOk} ({half.X},{half.Y} {half.Width}x{half.Height}), again a third: {thirdOk} ({third.Width}x{third.Height}), work area {area.Width}x{area.Height}";
        }
        catch (Exception e)
        {
            _snap = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: snap", e);
        }
    }

    /// <summary>
    /// 1.x's drag zones: Notepad moved with Shift held (the system's own Move, as Alt+Space starts it, so no mouse
    /// button is needed) shows the zones of its display; Enter over the right half lets go, and Notepad fills it.
    /// </summary>
    private async Task DragZonesTest()
    {
        var dock = host.Dock;
        var zones = host.DragZones;
        nint notepad = dock.WindowOfExe("notepad.exe");
        if (notepad == 0)
        {
            _zones = "no Notepad window";
            return;
        }
        if (!zones.Watching)
        {
            _zones = "not watching: the move hook was not set";
            return;
        }
        const byte Shift = 0x10, Enter = 0x0D;
        bool shiftDown = false;
        try
        {
            WindowTracker.Activate(notepad);
            await Task.Delay(400);
            var area = WindowPlacer.WorkAreaOf(notepad);
            var frame = WindowPlacer.VisibleFrame(notepad);
            SetCursorPos(frame.X + frame.Width / 2, frame.Y + 12);
            int seen = zones.DragsSeen;
            PostMessageW(notepad, 0x0112 /* WM_SYSCOMMAND */, 0xF010 /* SC_MOVE */, 0);
            await Task.Delay(600);
            bool started = zones.DragsSeen > seen;
            Win32.keybd_event(Shift, 0, 0, 0);
            shiftDown = true;
            int x = area.X + area.Width * 3 / 4, y = area.Y + area.Height / 2;
            SetCursorPos(x - 20, y - 20);
            await Task.Delay(120);
            SetCursorPos(x, y);
            await Task.Delay(700);
            var overlay = zones.Overlay;
            bool shown = overlay?.Shown == true;
            var chosen = overlay?.Chosen;
            if (shown) ShotScreen("screen-zones");
            Win32.keybd_event(Enter, 0, 0, 0);
            Win32.keybd_event(Enter, 0, Win32.KEYEVENTF_KEYUP, 0);
            await Task.Delay(100);
            Win32.keybd_event(Shift, 0, Win32.KEYEVENTF_KEYUP, 0);
            shiftDown = false;
            await Task.Delay(900);
            var after = WindowPlacer.VisibleFrame(notepad);
            bool placed = chosen is { } c && after.Near(c, 3);
            string zone = chosen is { } z ? $"{z.X},{z.Y} {z.Width}x{z.Height}" : "none";
            _zones = $"drag seen: {started}, zones shown: {shown} ({overlay?.Rect.Width}x{overlay?.Rect.Height}), chosen: {zone}, " +
                $"placed: {placed} ({after.X},{after.Y} {after.Width}x{after.Height})";
        }
        catch (Exception e)
        {
            _zones = "failed: " + e.Message.Split('\n')[0].Trim();
            Log.Error("measurement: zones", e);
        }
        finally
        {
            if (shiftDown) Win32.keybd_event(Shift, 0, Win32.KEYEVENTF_KEYUP, 0);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    private string? _zones;
    private string? _snap;
    private string? _preview;
    private List<string> _running = [];
    private readonly List<string> _labels = [];

    private async Task Idle(JsonObject result)
    {
        // Ten seconds of doing nothing: the dock should sleep. The widget process is measured over the same seconds.
        var dock = host.Dock;
        using var self = Process.GetCurrentProcess();
        using var widgets = host.Widgets.ProcessId is int pid ? Process.GetProcessById(pid) : null;
        var cpu0 = self.TotalProcessorTime;
        var widgetCpu0 = widgets?.TotalProcessorTime ?? TimeSpan.Zero;
        int patches0 = dock.WidgetPatches, rebuilds0 = dock.WidgetRebuilds;
        var clock = Stopwatch.StartNew();
        await Task.Delay(10_000);
        self.Refresh();
        widgets?.Refresh();
        double seconds = clock.Elapsed.TotalSeconds;
        double cpuMs = (self.TotalProcessorTime - cpu0).TotalMilliseconds;
        result["idleCpuPercent"] = Math.Round(100 * cpuMs / 1000 / seconds / Environment.ProcessorCount, 2);
        result["idleCpuMsPerSecond"] = Math.Round(cpuMs / seconds, 1);
        result["idleDockWidgets"] = $"{host.DockWidgets.Count} running, {DockHub.Widgets.DockWidget.LiveTimers} timers, media {(host.Media is null ? "off" : "on")}";
        if (widgets is not null)
            result["widgetIdleCpuMsPerSecond"] = Math.Round((widgets.TotalProcessorTime - widgetCpu0).TotalMilliseconds / seconds, 1);
        result["idleWidgetPatches"] = dock.WidgetPatches - patches0;
        result["idleWidgetRebuilds"] = dock.WidgetRebuilds - rebuilds0;
        result["processors"] = Environment.ProcessorCount;
    }

    /// <summary>The whole primary screen: shows where the dock, the taskbar and the test background ended up.</summary>
    private void ShotScreen(string name)
    {
        var b = DisplayArea.Primary.OuterBounds;
        Save(name, new Win32.RECT { Left = b.X, Top = b.Y, Right = b.X + b.Width, Bottom = b.Y + b.Height });
    }

    /// <summary>The dock and a little around it.</summary>
    private void Shot(string name)
    {
        var dock = host.Dock;
        var w = dock.WindowRect;
        var screen = DisplayArea.Primary.OuterBounds;
        int width = (int)Math.Min(Math.Max(w.Width + 80 * dock.DpiScale, 900 * dock.DpiScale), screen.Width);
        int height = (int)Math.Min(Math.Max(w.Height + 60 * dock.DpiScale, 200 * dock.DpiScale), screen.Height);
        int left = Math.Clamp(w.X + w.Width / 2 - width / 2, screen.X, screen.X + screen.Width - width);
        int top = Math.Clamp(w.Y + w.Height / 2 - height / 2, screen.Y, screen.Y + screen.Height - height);
        Save(name, new Win32.RECT { Left = left, Top = top, Right = left + width, Bottom = top + height });
    }

    /// <summary>The dock and the room beyond it (for what opens from it), in DIP.</summary>
    private void ShotAbove(string name, double room)
    {
        var dock = host.Dock;
        var w = dock.WindowRect;
        var screen = DisplayArea.Primary.OuterBounds;
        int width = (int)Math.Min(Math.Max(w.Width + 80 * dock.DpiScale, 900 * dock.DpiScale), screen.Width);
        int left = Math.Clamp(w.X + w.Width / 2 - width / 2, screen.X, screen.X + screen.Width - width);
        int top = Math.Max(screen.Y, w.Y - (int)(room * dock.DpiScale));
        int bottom = Math.Min(screen.Y + screen.Height, w.Y + w.Height + (int)(20 * dock.DpiScale));
        Save(name, new Win32.RECT { Left = left, Top = top, Right = left + width, Bottom = bottom });
    }

    private void Save(string name, Win32.RECT rect)
    {
        if (screenshotDir is null) return;
        try
        {
            ScreenCapture.Save(Path.Combine(screenshotDir, name + ".png"), rect);
            Log.Info("screenshot " + name);
        }
        catch (Exception e)
        {
            Log.Warn($"screenshot {name} failed: {e.Message}");
        }
    }

    private static async Task Until(Func<bool> done, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < limit) await Task.Delay(100);
    }
}
