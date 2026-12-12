using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Dock;

/// <summary>
/// The notes of the version DockHub was just updated to, drawn from the copy that comes with the app (no internet
/// needed). Opens once after an update, and from Settings › About.
/// </summary>
public sealed class WhatsNewWindow : Window
{
    private const string ReleasesUrl = "https://github.com/sametgurtuna/DockHub/releases";
    private static WhatsNewWindow? s_open;

    /// <summary>Shows the notes of this version; false when this build has none (a development build).</summary>
    public static bool ShowCurrent(Window? owner = null)
    {
        string version = UpdateService.CurrentRelease.ToString();
        string? notes = ReleaseNotes.Embedded(version);
        if (notes is null)
        {
            if (owner is not null)
                ConfirmDialog.Show(L.T("What's new in DockHub {0}", version), L.T("This build has no release notes. All of them are on GitHub."), "", owner,
                    new DialogButton("ok", "OK", DialogButtonKind.Primary));
            return false;
        }
        s_open?.Close();
        s_open = new WhatsNewWindow(version, notes, owner);
        s_open.Closed += (_, _) => s_open = null;
        s_open.Show();
        s_open.Activate();
        return true;
    }

    private readonly Brush _textPrimary, _textSecondary, _surface, _separator;
    private readonly FontFamily _codeFont = new("Cascadia Mono, Consolas");

    private WhatsNewWindow(string version, string markdown, Window? owner)
    {
        Title = L.T("What's new in DockHub {0}", version);
        Width = 600;
        Height = 640;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        if (owner is { IsVisible: true }) Owner = owner;
        ShowInTaskbar = true;
        FontFamily = Application.Current.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI Variable Text, Segoe UI");

        Brush Find(string key, Color fallback) => Application.Current.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        Background = Find("WindowBackgroundBrush", Color.FromRgb(30, 30, 34));
        _textPrimary = Find("TextPrimaryBrush", Colors.White);
        _textSecondary = Find("TextSecondaryBrush", Color.FromRgb(170, 170, 175));
        _surface = Find("SurfaceBrush", Color.FromRgb(42, 42, 48));
        _separator = Find("SurfaceBorderBrush", Color.FromRgb(65, 65, 75));
        var accent = Find("AccentBlueBrush", Color.FromRgb(0, 120, 215));
        var iconFont = Application.Current.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        var layout = new DockPanel();

        // Header: a sparkle and the version, above the notes.
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 22, 28, 6) };
        header.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = accent, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock
            {
                Text = "", FontFamily = iconFont, FontSize = 18, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("DockHub is up to date"), FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = _textPrimary });
        titles.Children.Add(new TextBlock { Text = L.T("You now have {0}. Here is what changed.", version), FontSize = 12.5, Foreground = _textSecondary });
        header.Children.Add(titles);
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        layout.Children.Add(header);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(28, 10, 28, 18) };
        var all = new Button { Content = L.T("All release notes"), MinWidth = 110, Height = 32, Padding = new Thickness(14, 0, 14, 0), Cursor = Cursors.Hand };
        all.Click += (_, _) => Process.Start(new ProcessStartInfo(ReleasesUrl) { UseShellExecute = true });
        var ok = new Button
        {
            Content = "OK", MinWidth = 90, Height = 32, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, IsDefault = true, IsCancel = true,
            Background = accent, Foreground = Brushes.White, BorderThickness = new Thickness(0), FontWeight = FontWeights.SemiBold,
        };
        Ui.SetCornerRadius(all, new CornerRadius(6));
        Ui.SetCornerRadius(ok, new CornerRadius(6));
        ok.Click += (_, _) => Close();
        buttons.Children.Add(all);
        buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Bottom);
        layout.Children.Add(buttons);

        var body = new StackPanel { Margin = new Thickness(28, 6, 28, 12) };
        foreach (var block in ReleaseNotes.Parse(markdown))
        {
            // The file's own title ("What's New in v1.3.4") says what the header already says.
            if (block.Kind == NoteBlockKind.Heading && block.Level <= 3 && block.PlainText.StartsWith("What's New", StringComparison.OrdinalIgnoreCase)) continue;
            if (Render(block) is { } element) body.Children.Add(element);
        }
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Content = layout;

        Loaded += (_, _) => ok.Focus();
    }

    private FrameworkElement? Render(NoteBlock block)
    {
        switch (block.Kind)
        {
            case NoteBlockKind.Rule:
                return new Border { Height = 1, Background = _separator, Margin = new Thickness(0, 12, 0, 6) };
            case NoteBlockKind.Heading:
                var heading = Text(block.Runs, block.Level <= 3 ? 17 : 14.5, _textPrimary);
                heading.FontWeight = FontWeights.SemiBold;
                heading.Margin = new Thickness(0, 14, 0, 4);
                return heading;
            case NoteBlockKind.Bullet:
                var row = new Grid { Margin = new Thickness(block.Level * 18, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new TextBlock { Text = block.Level == 0 ? "•" : "◦", Foreground = _textSecondary, FontSize = 13 });
                var text = Text(block.Runs, 13, _textPrimary);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                return row;
            default:
                var paragraph = Text(block.Runs, 13, _textSecondary);
                paragraph.Margin = new Thickness(0, 4, 0, 4);
                return paragraph;
        }
    }

    private TextBlock Text(IReadOnlyList<NoteRun> runs, double size, Brush foreground)
    {
        var block = new TextBlock { FontSize = size, Foreground = foreground, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.45 };
        foreach (var run in runs)
        {
            var inline = new Run(run.Text);
            if (run.Bold) inline.FontWeight = FontWeights.SemiBold;
            if (run.Code)
            {
                inline.FontFamily = _codeFont;
                inline.FontSize = size - 1;
                inline.Background = _surface;
            }
            if (run.Bold && size <= 13) inline.Foreground = _textPrimary;
            block.Inlines.Add(inline);
        }
        return block;
    }
}
