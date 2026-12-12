using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Settings;

/// <summary>Settings › Windows and scenes: the drag zone layout of each display.</summary>
public partial class SettingsWindow
{
    private static readonly (ZoneLayout Layout, string Name)[] ZoneLayoutNames =
    {
        (ZoneLayout.Halves, "Two halves"),
        (ZoneLayout.Thirds, "Three columns"),
        (ZoneLayout.Quarters, "Four corners"),
        (ZoneLayout.Wide, "Wide center (1/4, 1/2, 1/4)"),
    };

    private void LoadZoneLayouts()
    {
        ZoneLayoutRows.Children.Clear();
        foreach (var monitor in MonitorHelper.GetAll())
        {
            var screen = Box.FromEdges(monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Right, monitor.Bounds.Bottom);
            var current = _config.GetZoneLayout(monitor.DeviceName, screen);
            var combo = new ComboBox { Width = 230 };
            foreach (var (layout, name) in ZoneLayoutNames)
                combo.Items.Add(new ComboBoxItem { Content = L.T(name), Tag = layout, IsSelected = layout == current });
            string device = monitor.DeviceName;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem { Tag: ZoneLayout layout }) _config.SetZoneLayout(device, layout);
            };
            ZoneLayoutRows.Children.Add(new SettingRow
            {
                Glyph = "",
                Header = L.T("Zones on {0}", monitor.DisplayName),
                Description = L.T("{0} × {1} pixels", screen.Width, screen.Height),
                Content = combo,
            });
        }
    }
}
