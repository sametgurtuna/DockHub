using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Settings;

/// <summary>Settings › Profiles.</summary>
public partial class SettingsWindow
{
    private void LoadProfiles()
    {
        AppServices.Profiles.Changed -= RefreshProfiles;
        AppServices.Profiles.Changed += RefreshProfiles;
        Closed += (_, _) => AppServices.Profiles.Changed -= RefreshProfiles;
        RefreshProfiles();
    }

    private void RefreshProfiles()
    {
        ProfileRows.Children.Clear();
        var service = AppServices.Profiles;
        foreach (var profile in service.Profiles)
        {
            var p = profile;
            bool active = p.Id == _config.ActiveProfileId;

            var automate = new Button
            {
                Content = L.T("Automate…"),
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = L.T("Switch to this profile by itself: while an app runs, during set hours, with a number of displays and more."),
            };
            automate.Click += (_, _) => NewProfileAutomation(p.Id);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { automate } };
            if (active)
            {
                actions.Children.Add(new TextBlock { Text = L.T("Active"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) });
            }
            else
            {
                var switchButton = new Button { Content = L.T("Switch"), Margin = new Thickness(0, 0, 8, 0) };
                switchButton.Click += (_, _) => service.SwitchTo(p.Id);
                var delete = new Button { Content = L.T("Delete") };
                delete.Click += (_, _) => service.Delete(p.Id);
                actions.Children.Add(switchButton);
                actions.Children.Add(delete);
            }

            ProfileRows.Children.Add(new SettingRow
            {
                Glyph = active ? "" : "",
                Header = p.Name,
                Description = ProfileDescription(p, active),
                Content = actions,
            });
        }
    }

    /// <summary>"The setup you are using now" and how many automations switch to the profile.</summary>
    private string? ProfileDescription(DockProfile profile, bool active)
    {
        int rules = (_config.Automations ?? new()).Count(r => r.Actions.Any(a => a.Kind == AutomationKinds.Profile && a.Text == profile.Id));
        var parts = new List<string>();
        if (active) parts.Add(L.T("The setup you are using now."));
        if (rules > 0) parts.Add(rules == 1 ? L.T("1 automation switches to it.") : L.T("{0} automations switch to it.", rules));
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private void OnSaveProfileClick(object sender, RoutedEventArgs e)
    {
        AppServices.Profiles.SaveCurrentAs(NewProfileName.Text);
        NewProfileName.Clear();
    }
}
