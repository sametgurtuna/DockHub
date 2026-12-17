using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DockHub.Spike;

/// <summary>
/// A colorful, busy window across the bottom of the screen, under the dock: glass over a plain wallpaper (or the
/// black desktop of a CI machine) shows nothing, glass over this shows whether it blurs.
/// </summary>
internal sealed class TestBackground
{
    private readonly Window _window = new() { Title = "DockHub spike test background" };

    public void Show()
    {
        var gradient = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 255, 94, 58), Offset = 0 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 255, 204, 0), Offset = 0.3 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 52, 199, 89), Offset = 0.55 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0, 122, 255), Offset = 0.8 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 175, 82, 222), Offset = 1 });

        var lines = new StackPanel { Spacing = 4, Margin = new Thickness(24) };
        for (int i = 0; i < 9; i++)
        {
            lines.Children.Add(new TextBlock
            {
                Text = string.Concat(Enumerable.Repeat("DockHub 2.0  Faz 0  ", 12)),
                FontSize = 34,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(i % 2 == 0 ? Colors.White : Windows.UI.Color.FromArgb(255, 20, 20, 30)),
            });
        }
        var root = new Grid { Background = gradient };
        root.Children.Add(lines);
        _window.Content = root;

        if (_window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.SetBorderAndTitleBar(false, false);
        var outer = DisplayArea.Primary.OuterBounds;
        int height = Math.Min(420, outer.Height / 2);
        _window.AppWindow.MoveAndResize(new RectInt32(outer.X, outer.Y + outer.Height - height, outer.Width, height));
        _window.Activate(); // an ordinary window; the dock stays above it
    }

    public void Close() => _window.Close();
}
