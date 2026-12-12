using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;
using Microsoft.Win32;

namespace CustomDock.Settings;

/// <summary>Settings › Appearance › Theme store: themes from the DockHub repository, a theme file, and sharing the look.</summary>
public partial class SettingsWindow
{
    private IReadOnlyList<ThemeIndexEntry>? _themeIndex;
    private bool _themesLoading;

    private void LoadThemeStore()
    {
        void OnChanged() => Dispatcher.BeginInvoke(RefreshThemeButtons);
        ThemeStore.Changed += OnChanged;
        Closed += (_, _) => ThemeStore.Changed -= OnChanged;
        RefreshThemeButtons();
        AppearancePage.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true && _themeIndex is null) _ = LoadThemeIndexAsync();
        };
    }

    private void RefreshThemeButtons()
    {
        ThemeUndoButton.IsEnabled = ThemeStore.CanUndo;
        ThemeResetButton.IsEnabled = _config.ThemeTint is not null || _config.ThemeAccent is not null;
        ThemeCurrentRow.Header = _config.ThemeName is { } name ? L.T("Theme colors: {0}", name) : L.T("Theme colors");
    }

    private async Task LoadThemeIndexAsync()
    {
        if (_themesLoading) return;
        _themesLoading = true;
        ThemeStorePanel.Children.Clear();
        try
        {
            _themeIndex = await ThemeStore.IndexAsync();
            foreach (var entry in _themeIndex) ThemeStorePanel.Children.Add(BuildThemeCard(entry));
            // The previews need each theme's colors: they come in one by one.
            foreach (var (entry, i) in _themeIndex.Select((e, i) => (e, i)))
            {
                var (theme, _) = await ThemeStore.DownloadAsync(entry);
                if (theme is not null && i < ThemeStorePanel.Children.Count && ThemeStorePanel.Children[i] is Border { Tag: Border preview })
                    preview.Child = ThemePreview(theme).Child;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Theme store failed: {ex.Message}");
            var retry = new Button { Content = L.T("Try again"), HorizontalAlignment = HorizontalAlignment.Left };
            retry.Click += (_, _) => _ = LoadThemeIndexAsync();
            var text = new TextBlock { Text = L.T("The theme store couldn't be reached."), Margin = new Thickness(0, 0, 0, 8) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            ThemeStorePanel.Children.Add(new StackPanel { Children = { text, retry } });
        }
        finally
        {
            _themesLoading = false;
        }
    }

    private Border BuildThemeCard(ThemeIndexEntry entry)
    {
        var preview = new Border { Height = 70, CornerRadius = new CornerRadius(6), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 10) };
        preview.SetResourceReference(Border.BackgroundProperty, "ControlBrush");
        var title = new TextBlock { Text = entry.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
        var author = new TextBlock { Text = entry.Author.Length > 0 ? L.T("by {0}", entry.Author) : "", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
        author.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var description = new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 10) };
        description.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var apply = new Button { Content = L.T("Apply"), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand };
        apply.Click += async (_, _) =>
        {
            apply.IsEnabled = false;
            var (theme, error) = await ThemeStore.DownloadAsync(entry);
            apply.IsEnabled = true;
            if (theme is null)
            {
                ConfirmDialog.Show(L.T("The theme couldn't be put on"), error ?? "", "", this, new DialogButton("ok", L.T("OK"), DialogButtonKind.Primary, IsCancel: true));
                return;
            }
            ThemeStore.Apply(theme);
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 8, 8),
            Tag = preview,
            Child = new DockPanel
            {
                LastChildFill = false,
                Children =
                {
                    WithDock(preview, System.Windows.Controls.Dock.Top), WithDock(title, System.Windows.Controls.Dock.Top),
                    WithDock(author, System.Windows.Controls.Dock.Top), WithDock(description, System.Windows.Controls.Dock.Top),
                    WithDock(apply, System.Windows.Controls.Dock.Bottom),
                },
            },
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "SurfaceBorderBrush");
        return card;
    }

    /// <summary>A small desktop with the theme's dock on it: its tint over a backdrop of its own light or dark side, and the accent.</summary>
    private static Border ThemePreview(ThemePackage theme)
    {
        var tint = ThemeColors.Parse(theme.Colors.Tint) is { } t ? Color.FromRgb(t.R, t.G, t.B) : theme.IsDark ? Color.FromRgb(0x1B, 0x1B, 0x20) : Color.FromRgb(0xF2, 0xF2, 0xF5);
        var accent = ThemeColors.Parse(theme.Colors.Accent) is { } a ? Color.FromRgb(a.R, a.G, a.B) : Color.FromRgb(0x0A, 0x84, 0xFF);
        double opacity = theme.Settings.TryGetValue("tintOpacity", out var o) && o is not null && double.TryParse(o.ToString(),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0.35, 1) : 0.75;
        bool solid = theme.Settings.TryGetValue("backdrop", out var b) && b?.ToString() == "Solid";

        var wallpaper = theme.IsDark
            ? new LinearGradientBrush(Mix(accent, Colors.Black, 0.75), Mix(accent, Colors.Black, 0.35), 35)
            : new LinearGradientBrush(Mix(accent, Colors.White, 0.8), Mix(accent, Colors.White, 0.45), 35);
        var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 5; i++)
        {
            var icon = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Margin = new Thickness(2.5, 0, 2.5, 0),
                Background = new SolidColorBrush(i == 1 ? accent : Mix(tint, theme.IsDark ? Colors.White : Colors.Black, 0.25 + i * 0.06)),
            };
            icons.Children.Add(icon);
        }
        var indicator = new Rectangle { Width = 6, Height = 2, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(accent), Margin = new Thickness(-62, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        var dock = new Border
        {
            Height = 22, Width = 100, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 0, 7),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb((byte)(solid ? 255 : opacity * 255), tint.R, tint.G, tint.B)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
            Child = new Grid { Children = { icons, indicator } },
        };
        return new Border { Child = new Grid { Background = wallpaper, Children = { dock } } };
    }

    private static Color Mix(Color a, Color b, double amount) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount), (byte)(a.B + (b.B - a.B) * amount));

    private void OnThemeUndoClick(object sender, RoutedEventArgs e) => ThemeStore.Undo();

    private void OnThemeResetClick(object sender, RoutedEventArgs e) => ThemeStore.ResetColors();

    private void OnThemeLoadClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("DockHub themes") + $" (*{ThemePackage.Extension})|*{ThemePackage.Extension}" };
        if (dialog.ShowDialog(this) != true) return;
        var theme = ThemeStore.ReadFile(dialog.FileName, out var error);
        if (theme is null)
        {
            ConfirmDialog.Show(L.T("The theme couldn't be put on"), error ?? "", "", this, new DialogButton("ok", L.T("OK"), DialogButtonKind.Primary, IsCancel: true));
            return;
        }
        ThemeStore.Apply(theme);
    }

    private void OnThemeShareClick(object sender, RoutedEventArgs e)
    {
        if (ShareThemeDialog.Ask(this, _config.ThemeName ?? L.T("My theme")) is not { } answer) return;
        var theme = ThemeStore.FromCurrent(answer.Name, answer.Author, answer.Description);
        var dialog = new SaveFileDialog
        {
            FileName = theme.Id + ThemePackage.Extension,
            Filter = L.T("DockHub themes") + $" (*{ThemePackage.Extension})|*{ThemePackage.Extension}",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, theme.ToJson());
            SavePreview(System.IO.Path.ChangeExtension(dialog.FileName, ".png"));
        }
        catch (Exception ex)
        {
            ConfirmDialog.Show(L.T("The theme couldn't be saved"), ex.Message, "", this, new DialogButton("ok", L.T("OK"), DialogButtonKind.Primary, IsCancel: true));
            return;
        }
        try { Clipboard.SetText(ThemeStore.IndexEntry(theme)); }
        catch (Exception ex) { Log.Warn($"Clipboard failed: {ex.Message}"); }

        string choice = ConfirmDialog.Show(L.T("Theme saved"),
            L.T("To add it to the store: on GitHub, add the theme file and its picture to the themes folder of the DockHub repository, paste the copied entry into themes/index.json and open a pull request. Anyone can also put it on with Load a theme file."),
            "", this,
            new DialogButton("folder", L.T("Show the file")),
            new DialogButton("github", L.T("Open the themes folder"), DialogButtonKind.Primary),
            new DialogButton("close", L.T("Close"), IsCancel: true)) ?? "close";
        try
        {
            if (choice == "folder") Process.Start("explorer.exe", $"/select,\"{dialog.FileName}\"");
            else if (choice == "github") Process.Start(new ProcessStartInfo(ThemeStore.FolderUrl) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn($"Couldn't open: {ex.Message}"); }
    }

    /// <summary>The Appearance page's dock preview as a picture next to the theme file.</summary>
    private void SavePreview(string path)
    {
        if (DockPreview.ActualWidth < 1 || DockPreview.ActualHeight < 1) return;
        double scale = 2;
        var bitmap = new RenderTargetBitmap((int)(DockPreview.ActualWidth * scale), (int)(DockPreview.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        // Drawn through a brush so the picture doesn't take the preview's place on the page with it.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(DockPreview), null, new Rect(0, 0, DockPreview.ActualWidth, DockPreview.ActualHeight));
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
