using DockHub.Appearance;
using DockHub.Core.Appearance;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>1.x's theme store, icon packs and dock sounds on the look page, and settings sync on the behavior page.</summary>
internal sealed partial class SettingsWindow
{
    private IReadOnlyList<(ThemeIndexEntry Entry, ThemePackage Theme)>? _themes;
    private bool _themesLoading, _themesFailed, _syncWatched;
    private string? _themeNote, _iconPackNote, _themeAuthor;

    /// <summary>How many themes the store showed (measurement).</summary>
    public int ThemesShown => _themes?.Count ?? 0;

    private void IconsAndSounds(StackPanel p)
    {
        string folder = Shared.IconPack;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Button(Strings.L("Choose folder"), () => _ = ChooseIconPackAsync(import: false)));
        buttons.Children.Add(Button(Strings.L("Import .dockicons"), () => _ = ChooseIconPackAsync(import: true)));
        if (folder.Length > 0) buttons.Children.Add(Button(Strings.L("Use app icons"), () =>
        {
            _iconPackNote = null;
            Write(() => Shared.IconPack = "");
            Build();
        }));
        p.Children.Add(Row(Strings.L("Icon pack"), _iconPackNote ?? (folder.Length == 0 ? Strings.L("The apps' own icons.")
            : Directory.Exists(folder) ? Strings.L("{0}: {1} pictures.", IconPacks.Name(folder), IconPacks.Count) : Strings.L("The folder {0} is missing.", folder)), buttons));
        p.Children.Add(Row(Strings.L("Dock sounds"), Strings.L("Short sounds when an app opens, a panel opens and something is added to or removed from the dock. Made by DockHub, quiet during focus."),
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { Button(Strings.L("Listen"), () => DockSounds.Preview(DockSound.Launch)), Toggle(Shared.DockSounds, on => Shared.DockSounds = on) },
            }));
    }

    private async Task ChooseIconPackAsync(bool import)
    {
        string? path = import ? await PickFileAsync(IconPack.Extension, ".zip") : await PickFolderAsync();
        if (path is null) return;
        _iconPackNote = null;
        try
        {
            if (import) path = await Task.Run(() => IconPacks.Import(path, Path.Combine(_host.Store.Paths.Root, "data")));
            Write(() => Shared.IconPack = path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _iconPackNote = Strings.L("Import failed") + ": " + (e is InvalidDataException ? Strings.L(e.Message) : e.Message);
            Log.Warn("icon pack import: " + e.Message);
        }
        Build();
    }

    // ---------------------------------------------------------------- Themes

    private void ThemesSection(StackPanel p)
    {
        p.Children.Add(_kit.Heading(Strings.L("Theme store")));
        p.Children.Add(_kit.Note(Strings.L("Looks made by the community: colors, glass and layout. Your apps and widgets stay as they are.")));
        if (_themes is null)
        {
            p.Children.Add(_kit.Note(_themesFailed ? Strings.L("The theme store couldn't be reached.") : Strings.StoreLoading));
            if (_themesFailed) p.Children.Add(Button(Strings.L("Try again"), () =>
            {
                _themesFailed = false;
                Build();
            }));
            else if (!_themesLoading) _ = LoadThemesAsync();
        }
        else
        {
            const int columns = 3;
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10, Margin = new Thickness(0, 4, 0, 8) };
            for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < _themes.Count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var card = ThemeCard(_themes[i].Entry, _themes[i].Theme);
                Grid.SetColumn(card, i % columns);
                Grid.SetRow(card, i / columns);
                grid.Children.Add(card);
            }
            p.Children.Add(grid);
        }

        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (ThemeStore.CanUndo) colors.Children.Add(Button(Strings.L("Undo theme"), () => WithTheme(() => ThemeStore.Undo(_host))));
        if (Shared.ThemeTint is not null || Shared.ThemeAccent is not null)
            colors.Children.Add(Button(Strings.L("Reset colors"), () => WithTheme(() => ThemeStore.ResetColors(_host))));
        if (colors.Children.Count > 0)
            p.Children.Add(Row(Shared.ThemeName is { } name ? Strings.L("Theme colors: {0}", name) : Strings.L("Theme colors"), null, colors));
        p.Children.Add(Row(Strings.L("Load a theme file"), _themeNote, Button(Strings.L("Load a theme file"), () => _ = LoadThemeFileAsync())));
        var share = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var title = Live(Shared.ThemeName ?? Strings.L("My theme"), 150, _ => { }, Strings.L("Name"));
        share.Children.Add(title);
        share.Children.Add(Live(_themeAuthor ?? "", 130, v => _themeAuthor = v, Strings.L("Author")));
        share.Children.Add(Button(Strings.L("Save"), () => _ = SaveThemeAsync(title.Text)));
        p.Children.Add(Row(Strings.L("Share my theme"), Strings.L("Saves how the dock looks now as a theme file. To add it to the store, open a pull request in the themes folder of DockHub's repository."), share));
    }

    private void WithTheme(Action change)
    {
        Write(change);
        Build();
    }

    private async Task LoadThemesAsync()
    {
        _themesLoading = true;
        try
        {
            _themes = await ThemeStore.LoadAsync();
        }
        catch (Exception e)
        {
            _themesFailed = true;
            Log.Warn("theme store: " + e.Message);
        }
        _themesLoading = false;
        if (_page == "look") Build();
    }

    private Border ThemeCard(ThemeIndexEntry entry, ThemePackage theme)
    {
        uint tint = Accents.Parse(theme.Colors.Tint) ?? (theme.IsDark ? 0xFF1B1B20u : 0xFFF2F2F5u), accent = Accents.Parse(theme.Colors.Accent) ?? 0xFF0A84FFu;
        uint far = theme.IsDark ? 0xFF000000u : 0xFFFFFFFFu;
        // A small desktop with the theme's dock on it.
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 5; i++)
            icons.Children.Add(new Border
            {
                Width = 11,
                Height = 11,
                CornerRadius = new CornerRadius(3),
                Background = Brushes.Of(i == 1 ? accent : Mix(tint, ~far | 0xFF000000u, 0.25 + i * 0.06)),
            });
        var dock = new Border
        {
            Height = 21,
            Width = 98,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(0, 0, 0, 7),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brushes.Of((tint & 0x00FFFFFF) | 0xD0000000u),
            BorderBrush = Brushes.Of(0x40FFFFFF),
            BorderThickness = new Thickness(1),
            Child = icons,
        };
        var picture = new Grid { Height = 66, CornerRadius = new CornerRadius(8), Background = Brushes.Of(Mix(accent, far, 0.55)), Children = { dock } };
        var card = new StackPanel { Spacing = 4, Children = { picture, _kit.Text(entry.Name, strong: true) } };
        if (entry.Author.Length > 0) card.Children.Add(_kit.Text(Strings.L("by {0}", entry.Author), TypeRamp.Caption, _kit.Palette.TextDim));
        card.Children.Add(_kit.Note(entry.Description));
        card.Children.Add(Button(Strings.L("Apply"), () => WithTheme(() => ThemeStore.Apply(_host, theme))));
        return _kit.Card(card);
    }

    private static uint Mix(uint a, uint b, double amount)
    {
        uint Part(int shift) => (uint)Math.Clamp(((a >> shift) & 0xFF) + ((double)((b >> shift) & 0xFF) - ((a >> shift) & 0xFF)) * amount, 0, 255) << shift;
        return 0xFF000000u | Part(16) | Part(8) | Part(0);
    }

    private async Task LoadThemeFileAsync()
    {
        if (await PickFileAsync(ThemePackage.Extension) is not { } path) return;
        var theme = ThemeStore.ReadFile(path, out string? error);
        _themeNote = theme is null ? Strings.L("The theme couldn't be put on") + ": " + Strings.L(error ?? "The theme file is invalid.") : null;
        if (theme is not null) Write(() => ThemeStore.Apply(_host, theme));
        Build();
    }

    private async Task SaveThemeAsync(string name)
    {
        var palette = _host.Dock.Palette;
        var theme = Themes.Capture(Shared, _host.Glass, name, _themeAuthor ?? "", Accents.Format(palette.GlassTint), Accents.Format(palette.Accent));
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = theme.Id };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            picker.FileTypeChoices.Add(Strings.L("DockHub themes"), new List<string> { ThemePackage.Extension });
            if (await picker.PickSaveFileAsync() is not { } file) return;
            await File.WriteAllTextAsync(file.Path, theme.ToJson());
            _themeNote = Strings.L("Theme saved");
        }
        catch (Exception e)
        {
            _themeNote = Strings.L("The theme couldn't be saved") + ": " + e.Message;
            Log.Warn("theme file: " + e.Message);
        }
        Build();
    }

    // ---------------------------------------------------------------- Sync

    private void SyncSection(StackPanel p)
    {
        if (!_syncWatched)
        {
            _syncWatched = true;
            _host.Sync.StatusChanged += OnSyncStatus;
        }
        p.Children.Add(_kit.Heading(Strings.L("Sync between PCs")));
        bool on = Shared.SyncFolder is not null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (on) buttons.Children.Add(Button(Strings.L("Stop syncing"), () =>
        {
            Write(() => Shared.SyncFolder = null);
            Build();
        }));
        buttons.Children.Add(Button(Strings.L(on ? "Change folder…" : "Choose folder…"), () => _ = ChooseSyncFolderAsync()));
        p.Children.Add(Row(Strings.L("Sync folder"), Strings.L("Choose a folder that syncs between your PCs, such as OneDrive. DockHub shares your look, dock items, widget settings and shortcuts there, and takes changes made on your other PCs. Displays, the tray, the language, workspaces and saved tokens stay on each PC."), buttons));
        p.Children.Add(_kit.Note(!on ? Strings.L("Off. Nothing is written to any folder.")
            : Strings.L("Syncing through {0}.", Shared.SyncFolder!) + (_host.Sync.Status is { } status ? " " + status : "")));
    }

    private void OnSyncStatus()
    {
        if (_page == "behavior") _host.Ui.TryEnqueue(Build);
    }

    private void CloseLook()
    {
        if (_syncWatched) _host.Sync.StatusChanged -= OnSyncStatus;
    }

    private async Task ChooseSyncFolderAsync()
    {
        if (await PickFolderAsync() is not { } folder) return;
        Write(() => Shared.SyncFolder = folder);
        Build();
    }

    // ---------------------------------------------------------------- Pickers

    private async Task<string?> PickFileAsync(params string[] types)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            foreach (string type in types) picker.FileTypeFilter.Add(type);
            return (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception e)
        {
            Log.Warn("file picker: " + e.Message);
            return null;
        }
    }

    private async Task<string?> PickFolderAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            picker.FileTypeFilter.Add("*");
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception e)
        {
            Log.Warn("folder picker: " + e.Message);
            return null;
        }
    }
}
