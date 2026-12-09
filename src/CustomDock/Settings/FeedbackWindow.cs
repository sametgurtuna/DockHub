using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Settings;

/// <summary>
/// Settings › About › Send feedback: a feature, a rating and two short texts, sent as a prefilled GitHub issue. DockHub
/// has no server of its own, so nothing is sent until the user submits the form on GitHub.
/// </summary>
public sealed class FeedbackWindow : Window
{
    /// <summary>The features a beta asks about first; the last entry is free text.</summary>
    private static readonly string[] Features =
    {
        "Media notch", "Live activities in the notch", "Volume and brightness indicator", "Volume mixer", "Device notices",
        "Network, volume and battery icons", "Displays and per-display docks", "Auto-hide", "Updates and beta versions", "Something else",
    };

    private const string StarGlyph = "";
    private const string StarOutlineGlyph = "";

    private readonly ComboBox _feature;
    private readonly TextBox _good;
    private readonly TextBox _bad;
    private readonly List<TextBlock> _stars = new();
    private int _rating;

    private FeedbackWindow(Window? owner, string? feature)
    {
        Title = L.T("Send feedback");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = owner is not { IsVisible: true };
        if (owner is { IsVisible: true }) Owner = owner;

        Brush Find(string key, Color fallback) => Application.Current.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        Background = Find("WindowBackgroundBrush", Color.FromRgb(30, 30, 34));
        var textPrimary = Find("TextPrimaryBrush", Colors.White);
        var textSecondary = Find("TextSecondaryBrush", Color.FromRgb(170, 170, 175));
        var surface = Find("SurfaceBrush", Color.FromRgb(42, 42, 48));
        var surfaceBorder = Find("SurfaceBorderBrush", Color.FromRgb(65, 65, 75));
        var accent = Find("AccentBlueBrush", Color.FromRgb(0, 120, 215));
        var star = Find("AccentYellowBrush", Color.FromRgb(255, 214, 10));
        var iconFont = Application.Current.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        TextBlock Label(string text, double top = 14) => new()
        {
            Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = textPrimary, Margin = new Thickness(0, top, 0, 6),
        };

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };
        root.Children.Add(new TextBlock { Text = L.T("How does DockHub feel?"), FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = textPrimary });
        root.Children.Add(new TextBlock
        {
            Text = L.T("Your answers open as a prefilled form on GitHub, together with your DockHub and Windows versions and the widgets you use. Nothing is sent until you submit it there; you need a GitHub account."),
            FontSize = 12.5, Foreground = textSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 18,
        });

        root.Children.Add(Label(L.T("What is it about?")));
        _feature = new ComboBox { Height = 32 };
        foreach (var name in Features) _feature.Items.Add(L.T(name));
        int index = feature is null ? 0 : Array.IndexOf(Features, feature);
        _feature.SelectedIndex = index < 0 ? 0 : index;
        root.Children.Add(_feature);

        root.Children.Add(Label(L.T("How does it feel?")));
        var stars = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 1; i <= 5; i++)
        {
            int value = i;
            var glyph = new TextBlock { Text = StarOutlineGlyph, FontFamily = iconFont, FontSize = 22, Foreground = star };
            var button = new Button
            {
                Content = glyph, Width = 38, Height = 38, Padding = new Thickness(0), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = value switch { 1 => L.T("Frustrating"), 5 => L.T("Great"), _ => $"{value} / 5" },
            };
            AutomationHelper(button, L.T("{0} of 5", value));
            button.Click += (_, _) => SetRating(value);
            _stars.Add(glyph);
            stars.Children.Add(button);
        }
        root.Children.Add(stars);

        TextBox Box() => new()
        {
            Height = 72, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = 1200, Padding = new Thickness(6, 4, 6, 4),
        };
        root.Children.Add(Label(L.T("What works well?")));
        _good = Box();
        root.Children.Add(_good);
        root.Children.Add(Label(L.T("What gets in the way, or what is missing?")));
        _bad = Box();
        root.Children.Add(_bad);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        Button Action(string text, bool primary)
        {
            var b = new Button
            {
                Content = text, MinWidth = 90, Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0),
                Cursor = Cursors.Hand, IsDefault = primary, IsCancel = !primary,
                Background = primary ? accent : surface, Foreground = primary ? Brushes.White : textPrimary,
                BorderBrush = surfaceBorder, BorderThickness = new Thickness(primary ? 0 : 1),
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            };
            Ui.SetCornerRadius(b, new CornerRadius(6));
            return b;
        }
        var cancel = Action(L.T("Cancel"), false);
        cancel.Click += (_, _) => Close();
        var send = Action(L.T("Open on GitHub"), true);
        send.Click += (_, _) => Send();
        buttons.Children.Add(cancel);
        buttons.Children.Add(send);
        root.Children.Add(buttons);

        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private static void AutomationHelper(DependencyObject element, string name)
        => System.Windows.Automation.AutomationProperties.SetName(element, name);

    private void SetRating(int value)
    {
        _rating = value;
        for (int i = 0; i < _stars.Count; i++) _stars[i].Text = i < value ? StarGlyph : StarOutlineGlyph;
    }

    private void Send()
    {
        // The form is in English for every reader of the issue tracker; the feature goes in under its English name.
        string feature = _feature.SelectedIndex >= 0 ? Features[_feature.SelectedIndex] : "";
        var feedback = new Feedback(feature, _rating, _good.Text, _bad.Text);
        try
        {
            Process.Start(new ProcessStartInfo(FeedbackReport.BuildUrl(feedback, ProblemReport.CurrentEnvironment(null))) { UseShellExecute = true });
            Close();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Warn($"Couldn't open the browser for feedback: {ex.Message}");
        }
    }

    /// <summary>Opens the window. <paramref name="feature"/> preselects one of the English feature names.</summary>
    public static void Open(Window? owner = null, string? feature = null)
    {
        var existing = Application.Current.Windows.OfType<FeedbackWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return;
        }
        new FeedbackWindow(owner, feature).Show();
    }
}
