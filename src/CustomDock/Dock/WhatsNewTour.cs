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
    public static readonly ReleaseVersion Release = new(new Version(1, 5, 0), "");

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
        Title = L.T("What's new in DockHub {0}", "1.5");
        Width = 640;
        Height = 560;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;

        _steps = new List<Step>
        {
            new("\uE80A", L.T("Desktop widgets in three sizes"),
                L.T("Right-click a desktop widget to make it small, medium or large. Large widgets show what their panel shows, right on the desktop: the news, the week's matches, today's meetings, your habits, the drawing board and more."),
                null, null,
                Color.FromRgb(0x1D, 0x6F, 0xFF), Color.FromRgb(0x5A, 0xC8, 0xFA)),
            new("\uE81E", L.T("Stacks"),
                L.T("Drop a desktop widget on the middle of another to stack them; scroll or click the dots to turn. A smart stack brings forward what matters now, like your calendar before a meeting or the scores while your team plays."),
                null, null,
                Color.FromRgb(0x8E, 0x6C, 0xEF), Color.FromRgb(0xD5, 0x5C, 0xF5)),
            new("\uE70F", L.T("Edit the desktop"),
                L.T("In edit mode the desktop widgets come over your windows: drag them, pull a corner to resize, remove them or add new ones from the bar. New widgets keep clear of your desktop icons."),
                L.T("Edit the desktop widgets"), () => { Close(); DesktopWidgets.SetEditing(true); },
                Color.FromRgb(0x28, 0xB4, 0x46), Color.FromRgb(0x3D, 0xDC, 0x97)),
            new("\uE790", L.T("Your look for desktop widgets"),
                L.T("Desktop widgets can be glass, solid or have no card at all, with rounder or squarer corners."),
                L.T("Open Appearance"), () => App.Instance.ShowSettings("appearance"),
                Color.FromRgb(0xE0, 0x56, 0x7F), Color.FromRgb(0xFF, 0x8A, 0x5B)),
            new("\uE7F8", L.T("DockHub for Mac caught up"),
                L.T("The Mac app now has every widget of 1.4.2 and 1.4.3, a notch for alerts, music and timers, and updates itself like DockHub for Windows."),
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
