using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Settings;

/// <summary>Settings › General › Keyboard shortcuts.</summary>
public partial class SettingsWindow
{
    private readonly Dictionary<string, SettingRow> _hotkeyRows = new();

    private void LoadHotkeys()
    {
        HotkeyRows.Children.Clear();
        WindowHotkeyRows.Children.Clear();
        _hotkeyRows.Clear();
        foreach (var action in HotkeyActions.All.Where(a => App.Instance.HasHotkeyHandler(a.Id)))
        {
            var box = new HotkeyBox { Gesture = _config.GetHotkey(action.Id) };
            var id = action.Id;
            box.GestureChanged += gesture => _config.SetHotkey(id, gesture);

            var reset = new Button
            {
                Content = "",
                FontSize = 12,
                Width = 32,
                Height = 32,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = action.DefaultGesture is null ? L.T("Clear") : L.T("Reset to {0}", action.DefaultGesture),
            };
            reset.SetResourceReference(FontFamilyProperty, "IconFont");
            reset.Click += (_, _) =>
            {
                _config.Hotkeys.Remove(id);
                _config.OnPropertyChanged(nameof(AppConfig.Hotkeys));
                box.Gesture = _config.GetHotkey(id);
            };

            var row = new SettingRow
            {
                Glyph = "",
                Header = action.Name,
                Description = action.Description.Length == 0 ? null : action.Description,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { box, reset } },
            };
            _hotkeyRows[id] = row;
            // Window management shortcuts live on the Windows and scenes page.
            (id.StartsWith("snap-", StringComparison.Ordinal) ? WindowHotkeyRows : HotkeyRows).Children.Add(row);
        }

        if (App.Instance.Hotkeys is { } hotkeys) hotkeys.RegistrationChanged += RefreshHotkeyStatus;
        RefreshHotkeyStatus();
    }

    /// <summary>Ctrl+Z undoes the latest dock change (text boxes keep their own undo).</summary>
    private void OnUndoKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Z || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
        if (System.Windows.Input.Keyboard.FocusedElement is TextBox) return;
        if (AppServices.ConfigService.Undo() is not null) e.Handled = true;
    }

    /// <summary>Marks shortcuts another app already uses.</summary>
    private void RefreshHotkeyStatus()
    {
        var failed = App.Instance.Hotkeys?.Failed ?? (IReadOnlyCollection<string>)Array.Empty<string>();
        foreach (var (id, row) in _hotkeyRows)
        {
            var action = HotkeyActions.Find(id)!;
            string description = action.Description;
            if (failed.Contains(id))
                description = (description.Length > 0 ? description + " " : "") + "⚠ This shortcut is already used by another app; choose a different one.";
            row.Description = description.Length == 0 ? null : description;
        }
    }
}
