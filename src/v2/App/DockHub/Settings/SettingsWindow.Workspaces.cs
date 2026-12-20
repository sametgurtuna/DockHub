using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Platform;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DockHub.Settings;

/// <summary>The workspaces page: make, rename, switch, give a virtual desktop and a wallpaper, remove.</summary>
internal sealed partial class SettingsWindow
{
    private void WorkspacesPage(StackPanel p)
    {
        var switcher = _host.Workspaces;
        p.Children.Add(Header(Strings.PageWorkspaces));
        p.Children.Add(new TextBlock { Text = Strings.WorkspacesIntro, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) });
        p.Children.Add(Button(Strings.WorkspaceNew, () =>
        {
            switcher.Create(Strings.WorkspaceDefaultName(Math.Max(2, switcher.All.Count + (switcher.All.Count == 0 ? 2 : 1))));
            Build();
        }));
        if (switcher.All.Count == 0)
        {
            p.Children.Add(new TextBlock { Text = Strings.WorkspacesNone, Opacity = 0.7, Margin = new Thickness(2, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var desktops = VirtualDesktops.List();
        var desktopOptions = new List<(string, string)> { ("", Strings.WorkspaceNoDesktop) };
        for (int i = 0; i < desktops.Count; i++) desktopOptions.Add((desktops[i].Id, desktops[i].Name.Length > 0 ? desktops[i].Name : Strings.DesktopNumber(i + 1)));

        foreach (var workspace in switcher.All.ToArray())
        {
            string id = workspace.Id;
            bool inUse = id == _host.V2.ActiveWorkspace;
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            tools.Children.Add(TextField(workspace.Name, v => switcher.Rename(id, v)));
            if (inUse) tools.Children.Add(new TextBlock { Text = Strings.WorkspaceInUse, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(6, 0, 6, 0) });
            else tools.Children.Add(Button(Strings.WorkspaceSwitch, () =>
            {
                switcher.Switch(id);
                Build();
            }));
            if (desktops.Count > 1)
            {
                var options = desktopOptions.ToList();
                if (workspace.DesktopId is { } bound && options.All(o => o.Item1 != bound)) options.Add((bound, Strings.DesktopNumber(options.Count)));
                tools.Children.Add(Choice(workspace.DesktopId ?? "", options.ToArray(), v => switcher.Bind(id, v.Length == 0 ? null : v), 150));
            }
            var pictures = workspace.Wallpaper is { } w
                ? new[] { ("", Strings.WorkspaceWallpaperNone), ("set", Path.GetFileName(w)), ("pick", Strings.WorkspaceWallpaperPick) }
                : new[] { ("", Strings.WorkspaceWallpaperNone), ("pick", Strings.WorkspaceWallpaperPick) };
            tools.Children.Add(Choice(workspace.Wallpaper is null ? "" : "set", pictures, v =>
            {
                if (v == "") switcher.SetWallpaper(id, null);
                else if (v == "pick") _ = PickWallpaperAsync(id);
            }, 150));
            tools.Children.Add(IconButton(Glyphs.Remove, Strings.Remove, !inUse || switcher.All.Count == 1, () =>
            {
                switcher.Remove(id);
                Build();
            }));
            p.Children.Add(_kit.Row(new ScrollViewer { Content = tools, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled }));
        }
    }

    private async Task PickWallpaperAsync(string id)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id));
            foreach (string type in new[] { ".jpg", ".jpeg", ".png", ".bmp" }) picker.FileTypeFilter.Add(type);
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary;
            var file = await picker.PickSingleFileAsync();
            if (file is not null) _host.Workspaces.SetWallpaper(id, file.Path);
        }
        catch (Exception e)
        {
            Log.Warn("workspace wallpaper: " + e.Message);
        }
        Build();
    }
}
