using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Native;
using CustomDock.Shell;
using ManagedShell.ShellFolders;
using Microsoft.Win32;

namespace CustomDock.Settings;

public sealed class AppEntry
{
    private ImageSource? _icon;
    private bool _iconLoaded;

    public AppEntry(string name, string parsingName)
    {
        Name = name;
        ParsingName = parsingName;

        // Convert desktop apps of form "{KnownFolder}\...\app.exe" to real .exe path,
        // so the dock can match running windows to this application.
        var expanded = TrayPreferences.ExpandKnownFolder(parsingName);
        DockPath = expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(expanded)
            ? expanded
            : AppKeys.AppsFolderPrefix + parsingName;
    }

    public string Name { get; }

    public string ParsingName { get; }

    public string DockPath { get; }

    public bool IsPinned { get; set; }

    public Visibility PinnedVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Icon
    {
        get
        {
            if (_iconLoaded) return _icon;
            _iconLoaded = true;
            _icon = ShellIcons.GetIcon(AppKeys.AppsFolderPrefix + ParsingName, 48);
            return _icon;
        }
    }
}

/// <summary>Pins applications from the Start menu (shell:AppsFolder) to the dock.</summary>
public partial class AppPickerWindow : CustomDock.Controls.GlassWindow
{
    private readonly List<AppEntry> _entries = new();
    private ICollectionView? _view;

    public AppPickerWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            WindowEffects.SetDarkMode(hwnd, ThemeManager.IsDark);
        };
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, LoadApps);
        };
    }

    /// <summary>Folder the picked apps are added to; null adds them to the dock.</summary>
    public string? TargetGroupId { get; private set; }

    private DockItem? TargetGroup => TargetGroupId is null ? null : AppServices.ConfigService.FindItem(TargetGroupId);

    /// <summary>Switches between adding to the dock and adding to a folder.</summary>
    public void SetTarget(string? groupId)
    {
        TargetGroupId = groupId is not null && AppServices.ConfigService.FindItem(groupId) is { Kind: DockItemKind.Group } ? groupId : null;
        string header = TargetGroup is { } group ? L.T("Add to “{0}”", group.GroupName ?? L.T("Folder")) : L.T("Pin application");
        HeaderText.Text = header;
        Title = header;
        StatusText.Text = "";
        if (_entries.Count > 0)
        {
            var pinned = PinnedPaths();
            foreach (var entry in _entries) entry.IsPinned = pinned.Contains(entry.DockPath);
            _view?.Refresh();
        }
    }

    /// <summary>Apps already in the target (the folder, or the dock's top level).</summary>
    private HashSet<string> PinnedPaths()
    {
        var items = TargetGroup?.Children ?? AppServices.Config.Items;
        return items.Where(i => i.Kind == DockItemKind.App && i.Path is not null)
            .Select(i => i.Path!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void LoadApps()
    {
        var pinned = PinnedPaths();

        try
        {
            using var folder = new ShellFolder("shell:AppsFolder", IntPtr.Zero, false, false);
            foreach (var file in folder.Files.ToList())
            {
                var name = file.DisplayName;
                var parsing = file.FileName;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parsing)) continue;
                var entry = new AppEntry(name, parsing);
                entry.IsPinned = pinned.Contains(entry.DockPath);
                _entries.Add(entry);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load application list");
        }

        // Start menu can list the same application twice (user + all users shortcut);
        // prefer real .exe path for duplicates with the same name.
        var unique = _entries
            .GroupBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.FirstOrDefault(e => !e.DockPath.StartsWith(AppKeys.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)) ?? g.First())
            .ToList();
        _entries.Clear();
        _entries.AddRange(unique);
        _entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        _view = CollectionViewSource.GetDefaultView(_entries);
        _view.Filter = Matches;
        AppList.ItemsSource = _view;
        LoadingText.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadingText.Text = L.T("No applications found. Use 'Browse file' to select an .exe or shortcut.");
        if (_entries.Count > 0) AppList.SelectedIndex = 0;
    }

    private bool Matches(object obj)
    {
        var query = SearchBox.Text.Trim();
        return query.Length == 0 || (obj is AppEntry entry && entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _view?.Refresh();
        if (AppList.Items.Count > 0) AppList.SelectedIndex = 0;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when AppList.Items.Count > 0:
                AppList.SelectedIndex = Math.Min(AppList.Items.Count - 1, AppList.SelectedIndex + 1);
                AppList.ScrollIntoView(AppList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when AppList.Items.Count > 0:
                AppList.SelectedIndex = Math.Max(0, AppList.SelectedIndex - 1);
                AppList.ScrollIntoView(AppList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                AddSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                break;
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => AddSelected();

    private void OnAddClick(object sender, RoutedEventArgs e) => AddSelected();

    private void AddSelected()
    {
        if (AppList.SelectedItem is not AppEntry entry) return;
        Add(entry.DockPath, entry.Name);
        entry.IsPinned = true;
        _view?.Refresh();
    }

    private void Add(string path, string? name)
    {
        string display = name ?? Path.GetFileNameWithoutExtension(path);
        if (TargetGroup is { } group)
        {
            var newItem = DockItem.App(path, name);
            string key = AppKeys.ForItem(newItem);
            if (group.Children?.Any(c => c.Kind == DockItemKind.App && AppKeys.ForItem(c) == key) == true)
            {
                StatusText.Text = $"{display} is already in this folder";
                return;
            }
            AppServices.ConfigService.AddToGroup(group.Id, newItem);
            StatusText.Text = $"{display} added to {group.GroupName ?? "the folder"}";
            return;
        }

        AppServices.ConfigService.AddItem(DockItem.App(path, name), DockItemsIndex.EndOfApps());
        StatusText.Text = $"{display} added";
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Select application to add to dock"),
            Filter = "Applications and shortcuts (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|All files (*.*)|*.*",
            DereferenceLinks = false,
            Multiselect = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames)
            Add(file, null);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
