using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CustomDock.Core;
using CustomDock.Services;
using CustomDock.Widgets;

namespace CustomDock.Dock;

/// <summary>
/// The focus sound panel, from the notch's sound button and the control center: the four sounds (the one playing is
/// highlighted; clicking it again stops it), the volume and whether the sound starts with every focus.
/// </summary>
public static class FocusSoundPicker
{
    private static Popup? s_open;

    /// <summary>Opens the panel under <paramref name="anchor"/>, or at the pointer when there is none.</summary>
    public static void Show(FrameworkElement? anchor = null)
    {
        if (s_open is { IsOpen: true })
        {
            s_open.IsOpen = false;
            return;
        }
        var (popup, content) = WidgetUi.PopupShell(280);
        popup.StaysOpen = false;
        popup.Placement = anchor is null ? PlacementMode.MousePoint : PlacementMode.Bottom;
        popup.PlacementTarget = anchor;
        Fill(content);
        FocusSounds.Changed += Refresh;
        popup.Closed += (_, _) =>
        {
            FocusSounds.Changed -= Refresh;
            s_open = null;
        };
        s_open = popup;
        popup.IsOpen = true;

        void Refresh()
        {
            content.Children.Clear();
            Fill(content);
        }
    }

    private static void Fill(StackPanel content)
    {
        var config = AppServices.Config;
        var title = WidgetUi.Text("TitleText", L.T("Focus sound"), 13);
        title.Margin = new Thickness(4, 0, 0, 8);
        content.Children.Add(title);

        var choices = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var sound in FocusSounds.All)
        {
            bool playing = FocusSounds.Playing == sound;
            var emoji = new TextBlock
            {
                Text = FocusSounds.Emoji(sound), FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var name = WidgetUi.Text("CaptionText", FocusSounds.Name(sound), 11);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var cell = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 8, 4, 6), Margin = new Thickness(2),
                Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
                Child = new StackPanel { Children = { emoji, name } },
                ToolTip = playing ? L.T("Playing. Click to stop.") : FocusSounds.Name(sound),
            };
            if (playing)
            {
                cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                name.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            }
            else
            {
                cell.MouseEnter += (_, _) => cell.SetResourceReference(Border.BackgroundProperty, "DockHoverBrush");
                cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            }
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (FocusSounds.Playing == sound) FocusSounds.Stop();
                else FocusSounds.Play(sound);
            };
            choices.Children.Add(cell);
        }
        content.Children.Add(choices);

        var volume = new DockPanel { Margin = new Thickness(4, 2, 4, 4) };
        var low = WidgetUi.Glyph("", 13, "TextSecondaryBrush");
        low.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(low, System.Windows.Controls.Dock.Left);
        var high = WidgetUi.Glyph("", 13, "TextSecondaryBrush");
        high.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(high, System.Windows.Controls.Dock.Right);
        var slider = new Slider
        {
            Minimum = 5, Maximum = 100, Value = config.FocusSoundLevel, IsMoveToPointEnabled = true, SmallChange = 5, LargeChange = 10,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("Volume"),
        };
        slider.ValueChanged += (_, e) => config.FocusSoundVolume = (int)Math.Round(e.NewValue);
        volume.Children.Add(low);
        volume.Children.Add(high);
        volume.Children.Add(slider);
        content.Children.Add(volume);

        var auto = new CheckBox
        {
            Content = L.T("Play with every focus"), IsChecked = !config.FocusSoundManual, Margin = new Thickness(4, 6, 4, 2),
            ToolTip = L.T("When focus starts the chosen sound fades in, and when it ends it fades out. It waits while music plays."),
        };
        auto.Click += (_, _) => config.FocusSoundManual = auto.IsChecked != true;
        content.Children.Add(auto);

        var stats = WidgetUi.HoverRow(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { WidgetUi.Glyph("\uE735", 12, "AccentBlueBrush"), WidgetUi.Text("CaptionText", L.T("Focus statistics")) },
        }, () =>
        {
            if (s_open is not null) s_open.IsOpen = false;
            FocusStatsWindow.Open();
        });
        stats.Margin = new Thickness(-4, 6, 0, 0);
        if (stats.Child is StackPanel row && row.Children[1] is TextBlock text)
        {
            text.Margin = new Thickness(6, 0, 0, 0);
            text.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlueBrush");
        }
        content.Children.Add(stats);
    }
}
