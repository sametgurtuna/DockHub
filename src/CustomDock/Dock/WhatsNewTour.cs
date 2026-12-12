using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>
/// A short tour of the big new things, shown once to people who update to the release it belongs to (a fresh install
/// gets the welcome tour instead). Each step can be tried right away; the last one leads to the full notes.
/// </summary>
public sealed class WhatsNewTour : GlassWindow
{
    /// <summary>The release whose tour this is.</summary>
    public static readonly ReleaseVersion Release = new(new Version(1, 4, 0), "");

    private sealed record Step(string Glyph, string Title, string Text, string? Action, Action? Run, Color From, Color To);

    private readonly List<Step> _steps;
    private readonly ContentControl _page = new();
    private readonly Button _back;
    private readonly Button _next;
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private int _index;

    /// <summary>Whether the tour is due: updated from a version before its release to it or later, and not seen yet.</summary>
    public static bool Due(ReleaseVersion? lastSeen, ReleaseVersion current, bool firstRun, bool seen) =>
        !seen && !firstRun && lastSeen is not null && lastSeen.Number < Release.Number && current.Number >= Release.Number;

    public WhatsNewTour()
    {
        Title = L.T("What's new in DockHub {0}", "1.4");
        Width = 640;
        Height = 560;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;

        var config = AppServices.Config;
        string Shortcut(string action) => config.GetHotkey(action)?.ToString() ?? L.T("not set");
        _steps = new List<Step>
        {
            new("", L.T("Window management"),
                L.T("Ctrl+Alt and an arrow key puts the front window on a half; press again for a third or two thirds. U, I, J and K are the corners, Enter maximizes, and Ctrl+Alt+Shift moves it to the next display. Hold Shift while dragging a window to drop it into a zone."),
                L.T("See the shortcuts"), () => App.Instance.ShowSettings("windows"),
                Color.FromRgb(0x1D, 0x6F, 0xFF), Color.FromRgb(0x5A, 0xC8, 0xFA)),
            new("", L.T("Scenes"),
                L.T("Save the apps and windows of your desktop as a scene, such as Work or Gaming. Opening it starts what is missing, puts every window back in its place and, if you like, minimizes or closes the rest. Open one from the launcher or give it a shortcut."),
                L.T("Save this desktop as a scene"), () => App.Instance.ShowSettings("windows"),
                Color.FromRgb(0x8E, 0x6C, 0xEF), Color.FromRgb(0xD5, 0x5C, 0xF5)),
            new("", L.T("Lyrics in the notch"),
                L.T("Open the notch while a song plays and its words scroll by in time with the music, with the line being sung in the middle."),
                config.MediaNotch ? null : L.T("Turn on the notch"), config.MediaNotch ? null : () => config.MediaNotch = true,
                Color.FromRgb(0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x9F, 0x0A)),
            new("", L.T("Quick tasks and notes"),
                L.T("In the launcher ({0}), type todo and a task to add it to your to do list, with a time in plain words: \"todo call mom tomorrow 18:00\". Type not and a line to add it to your sticky note.", Shortcut(HotkeyActions.OpenLauncher)),
                L.T("Open the launcher"), () => { Close(); LauncherWindow.Toggle(); },
                Color.FromRgb(0x28, 0xB4, 0x46), Color.FromRgb(0x3D, 0xDC, 0x97)),
            new("", L.T("Theme store"),
                L.T("Put on a look made by others in one click, from Settings › Appearance › Theme store, and share your own as a file."),
                L.T("Open the theme store"), () => App.Instance.ShowSettings("appearance"),
                Color.FromRgb(0xE0, 0x56, 0x7F), Color.FromRgb(0xFF, 0x8A, 0x5B)),
            new("", L.T("Windows that match your dock"),
                L.T("Settings and every other DockHub window now wear the same glass as your dock and follow its theme, Liquid Glass included."),
                null, null,
                Color.FromRgb(0x0B, 0x2A, 0x4A), Color.FromRgb(0x1D, 0x6F, 0xFF)),
        };

        _back = new Button { Content = L.T("Back"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        _next = new Button { MinWidth = 110 };
        _next.SetResourceReference(StyleProperty, "AccentButton");
        var notes = new Button { Content = L.T("All changes"), Margin = new Thickness(0, 0, 16, 0) };
        notes.SetResourceReference(StyleProperty, "GhostButton");
        notes.Click += (_, _) => { Close(); WhatsNewWindow.ShowCurrent(); };
        _back.Click += (_, _) => Go(_index - 1);
        _next.Click += (_, _) => { if (_index == _steps.Count - 1) Close(); else Go(_index + 1); };

        var footer = new DockPanel { Margin = new Thickness(28, 0, 28, 22), LastChildFill = false };
        DockPanel.SetDock(_dots, System.Windows.Controls.Dock.Left);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { notes, _back, _next } };
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        footer.Children.Add(_dots);
        footer.Children.Add(buttons);

        var root = new DockPanel();
        DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(footer);
        _page.Margin = new Thickness(28, 20, 28, 12);
        root.Children.Add(_page);
        Content = root;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Right && _index < _steps.Count - 1) { Go(_index + 1); e.Handled = true; }
            else if (e.Key == Key.Left && _index > 0) { Go(_index - 1); e.Handled = true; }
        };
        Go(0);
    }

    private void Go(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        var step = _steps[_index];
        _page.Content = Page(step);
        _back.Visibility = _index == 0 ? Visibility.Hidden : Visibility.Visible;
        _next.Content = _index == _steps.Count - 1 ? L.T("Done") : L.T("Next");
        _dots.Children.Clear();
        for (int i = 0; i < _steps.Count; i++)
        {
            var dot = new Border { Width = i == _index ? 18 : 7, Height = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(0, 0, 6, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i == _index ? "AccentBrush" : "SubtleFillBrush");
            _dots.Children.Add(dot);
        }
        if (_page.Content is FrameworkElement page) Motion.Appear(page, fromScale: 0.98, milliseconds: 200);
    }

    private static FrameworkElement Page(Step step)
    {
        var glyph = new TextBlock
        {
            Text = step.Glyph, FontSize = 64, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.35 },
        };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var hero = new Border
        {
            Height = 200, CornerRadius = new CornerRadius(14), ClipToBounds = true,
            Background = new LinearGradientBrush(step.From, step.To, 30),
            Child = new Grid
            {
                Children =
                {
                    // A soft light from the top left, like the dock's glass.
                    new Border { Background = new RadialGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { Center = new Point(0.2, 0), GradientOrigin = new Point(0.2, 0), RadiusX = 0.9, RadiusY = 1.2 } },
                    glyph,
                },
            },
        };
        var title = new TextBlock
        {
            Text = step.Title, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 0), TextWrapping = TextWrapping.Wrap,
            FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
        };
        var text = new TextBlock { Text = step.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 20, FontSize = 13.5, Margin = new Thickness(0, 8, 0, 0) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var page = new StackPanel { Children = { hero, title, text } };
        if (step.Action is { } action && step.Run is { } run)
        {
            var button = new Button { Content = action, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
            button.Click += (_, _) => run();
            page.Children.Add(button);
        }
        return page;
    }
}
