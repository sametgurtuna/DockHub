using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>
/// The card in the middle of the screen when DockHub finds a new version: its number, the first lines of its notes,
/// and Update (installs in the background, progress on the dock's Update button), Later (until the next start) and
/// Skip this version.
/// </summary>
public sealed class UpdatePromptWindow : Window
{
    private static UpdatePromptWindow? s_open;
    private readonly ReleaseInfo _release;
    private readonly Action _later;

    public static bool IsOpen => s_open is not null;

    public static void Show(ReleaseInfo release, Action later)
    {
        s_open?.Close();
        s_open = new UpdatePromptWindow(release, later);
        s_open.Closed += (_, _) => s_open = null;
        s_open.Show();
    }

    private UpdatePromptWindow(ReleaseInfo release, Action later)
    {
        _release = release;
        _later = later;
        Title = L.T("DockHub {0} is available", release.Version);
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI Variable Text, Segoe UI");

        Brush Find(string key, Color fallback) => Application.Current.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        var textPrimary = Find("TextPrimaryBrush", Colors.White);
        var textSecondary = Find("TextSecondaryBrush", Color.FromRgb(170, 170, 175));
        var accent = Find("AccentBlueBrush", Color.FromRgb(0, 120, 215));
        var surface = Find("SurfaceBrush", Color.FromRgb(42, 42, 48));
        var surfaceBorder = Find("SurfaceBorderBrush", Color.FromRgb(65, 65, 75));
        var iconFont = Application.Current.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };

        // Header: a download glyph in an accent circle, the version and what this PC has.
        var header = new DockPanel();
        var badge = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = accent, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock
            {
                Text = "", FontFamily = iconFont, FontSize = 20, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(badge, System.Windows.Controls.Dock.Left);
        header.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = L.T("DockHub {0} is available", release.Version), FontSize = 17, FontWeight = FontWeights.SemiBold,
            Foreground = textPrimary, TextWrapping = TextWrapping.Wrap,
        });
        titles.Children.Add(new TextBlock
        {
            Text = release.Version.IsPrerelease
                ? L.T("A beta. You have {0}.", UpdateService.CurrentRelease)
                : L.T("You have {0}.", UpdateService.CurrentRelease),
            FontSize = 12.5, Foreground = textSecondary, Margin = new Thickness(0, 2, 0, 0),
        });
        header.Children.Add(titles);
        root.Children.Add(header);

        string summary = ReleaseNotes.Summary(release.Notes, 6);
        if (summary.Length > 0)
        {
            root.Children.Add(new Border
            {
                Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(10),
                Background = surface, BorderBrush = surfaceBorder, BorderThickness = new Thickness(1),
                Child = new ScrollViewer
                {
                    MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
                    Content = new TextBlock
                    {
                        Text = summary, FontSize = 12.5, LineHeight = 19, Foreground = textPrimary, TextWrapping = TextWrapping.Wrap,
                    },
                },
            });
        }

        root.Children.Add(new TextBlock
        {
            Text = L.T("DockHub downloads it in the background, installs it without any setup window and starts again by itself. Your settings are kept."),
            FontSize = 12, Foreground = textSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 18), LineHeight = 17,
        });

        var buttons = new DockPanel { LastChildFill = false };
        var skip = MakeButton(L.T("Skip this version"), Brushes.Transparent, textSecondary, false, null);
        skip.Click += (_, _) => { AppServices.Updates.Skip(_release); Close(); };
        DockPanel.SetDock(skip, System.Windows.Controls.Dock.Left);
        buttons.Children.Add(skip);
        var update = MakeButton(L.T("Update"), accent, Brushes.White, true, null);
        update.IsDefault = true;
        update.Click += (_, _) =>
        {
            Close();
            _ = AppServices.Updates.InstallAsync();
        };
        DockPanel.SetDock(update, System.Windows.Controls.Dock.Right);
        buttons.Children.Add(update);
        var laterButton = MakeButton(L.T("Later"), surface, textPrimary, false, surfaceBorder);
        laterButton.Margin = new Thickness(0, 0, 8, 0);
        laterButton.Click += (_, _) => Later();
        DockPanel.SetDock(laterButton, System.Windows.Controls.Dock.Right);
        buttons.Children.Add(laterButton);
        update.IsEnabled = release.InstallerUrl is not null;
        root.Children.Add(buttons);

        var card = new Border
        {
            Margin = new Thickness(24),
            CornerRadius = new CornerRadius(16),
            Background = Find("WindowBackgroundBrush", Color.FromRgb(30, 30, 34)),
            BorderBrush = Find("PopupBorderBrush", Color.FromRgb(70, 70, 80)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.35, Color = Colors.Black },
            Child = root,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.94, 0.94),
            Opacity = 0,
        };
        Content = card;
        Width += 48;

        Loaded += (_, _) =>
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(Motion.IsReduced ? 1 : 220);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration));
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, duration) { EasingFunction = ease });
            update.Focus();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Later();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
    }

    private void Later()
    {
        _later();
        Close();
    }

    private static Button MakeButton(string text, Brush background, Brush foreground, bool primary, Brush? border)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 96,
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            Cursor = Cursors.Hand,
            Background = background,
            Foreground = foreground,
            BorderBrush = border ?? Brushes.Transparent,
            BorderThickness = new Thickness(border is null ? 0 : 1),
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
        };
        Ui.SetCornerRadius(button, new CornerRadius(8));
        return button;
    }
}
