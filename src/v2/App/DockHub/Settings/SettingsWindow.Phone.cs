using DockHub.Core.Design;
using DockHub.Core.Phone;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>The phone page: turn the link on, pair a phone with a code, and see, use or forget paired phones.</summary>
internal sealed partial class SettingsWindow
{
    private DispatcherTimer? _pairTimer;

    private void OnPhoneChanged()
    {
        if (_page == "phone") Build();
    }

    private void PhonePage(StackPanel p)
    {
        var phone = _host.Phone;
        p.Children.Add(Header(Strings.PagePhone));
        p.Children.Add(new TextBlock { Text = Strings.PhoneIntro, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) });
        p.Children.Add(Row(Strings.PhoneLinkOn, phone.Problem is { } problem ? Strings.PhonePortProblem(_host.V2.PhonePort, problem) : Strings.PhoneLinkHint,
            Toggle(_host.V2.PhoneEnabled, on => phone.SetEnabled(on))));
        if (!_host.V2.PhoneEnabled) return;

        // Pairing: the code and where to reach this PC, for two minutes.
        if (phone.Code is { } code)
        {
            var box = new StackPanel { Spacing = 6 };
            box.Children.Add(new TextBlock { Text = Strings.PhonePairSteps, TextWrapping = TextWrapping.Wrap });
            box.Children.Add(new TextBlock { Text = code, FontSize = 30, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), IsTextSelectionEnabled = true });
            var addresses = PhoneLink.Addresses();
            box.Children.Add(new TextBlock
            {
                Text = Strings.PhoneAddress + ": " + (addresses.Count == 0 ? Strings.PhoneNoAddress : string.Join("  ", addresses.Select(a => $"{a}:{phone.Port}"))),
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap,
            });
            box.Children.Add(new TextBlock { Text = Strings.PhonePairTime, Opacity = 0.7, FontSize = 12 });
            box.Children.Add(Button(Strings.Cancel, phone.StopPairing));
            p.Children.Add(_kit.Row(box));
            // The code closes by itself after two minutes: the page follows.
            _pairTimer ??= NewPairTimer();
            _pairTimer.Start();
        }
        else p.Children.Add(Button(Strings.PhonePair, async () =>
        {
            await phone.StartPairingAsync();
            Build();
        }));

        p.Children.Add(new TextBlock { Text = Strings.PhonesPaired, FontSize = 16, Margin = new Thickness(2, 16, 0, 4) });
        if (phone.Phones.Count == 0)
        {
            p.Children.Add(new TextBlock { Text = Strings.PhoneNone, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0) });
        }
        foreach (var entry in phone.Phones.ToArray())
        {
            string id = entry.Id;
            bool on = phone.Connected.Contains(id);
            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = entry.Name });
            var details = new List<string> { on ? Strings.PhoneConnected : Strings.PhoneAway };
            if (phone.Battery(id) is { } battery) details.Add($"%{battery.Level}" + (battery.Charging ? " ⚡" : ""));
            if (phone.Media(id) is { } media) details.Add((media.Playing ? "▶ " : "") + media.Title);
            text.Children.Add(new TextBlock { Text = string.Join(" · ", details), FontSize = 12, Opacity = 0.7 });
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            tools.Children.Add(IconButton(Glyphs.Previous, Strings.Previous, on, () => _ = phone.SendMedia(id, "previous")));
            tools.Children.Add(IconButton(Glyphs.Play, Strings.PlayPause, on, () => _ = phone.SendMedia(id, "play-pause")));
            tools.Children.Add(IconButton(Glyphs.Next, Strings.Next, on, () => _ = phone.SendMedia(id, "next")));
            tools.Children.Add(IconButton(Glyphs.Note, Strings.PhoneSendClipboard, on, () => _ = phone.SendClipboard(id)));
            tools.Children.Add(IconButton(Glyphs.Volume, Strings.PhoneRing, on, () => _ = phone.Ring(id)));
            tools.Children.Add(IconButton(Glyphs.Remove, Strings.PhoneForget, true, () =>
            {
                phone.Forget(id);
                Build();
            }));
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new FontIcon { Glyph = Glyphs.Phone, FontSize = 20, Opacity = on ? 1 : 0.5 };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(tools, 2);
            grid.Children.Add(icon);
            grid.Children.Add(text);
            grid.Children.Add(tools);
            p.Children.Add(_kit.Row(grid));
        }

        var folder = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        folder.Children.Add(new TextBlock { Text = Strings.PhoneFiles(phone.Folder), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 });
        folder.Children.Add(Button(Strings.OpenFolder, () =>
        {
            Directory.CreateDirectory(phone.Folder);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(phone.Folder) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        }));
        p.Children.Add(folder);
        p.Children.Add(new TextBlock { Text = Strings.PhoneGetApp, Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 12, 0, 0) });
    }

    private DispatcherTimer NewPairTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            if (_host.Phone.Code is not null) return;
            timer.Stop();
            if (_page == "phone") Build();
        };
        return timer;
    }
}
