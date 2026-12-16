using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Services;
using CustomDock.Shell;
using ManagedShell.WindowsTasks;

namespace CustomDock.Dock;

/// <summary>
/// Application button on the dock: pinned item and/or running window group.
/// Indicators: running dot, active window bar, attention (flashing), progress bar, badge, live preview.
/// </summary>
public sealed partial class AppButton : Grid
{
    private const double IconSize = 30;

    private readonly Border _hover;
    private readonly IconImage _icon;
    private readonly Image _overlay;
    private readonly Border _badgeBorder;
    private readonly TextBlock _badgeText;
    private readonly Border _indicator;
    private readonly Grid _progressTrack;
    private readonly Border _progressFill;
    private readonly ScaleTransform _pressScale = new();
    private readonly TranslateTransform _launchOffset = new();
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _dragActivateTimer;
    private AppGroup? _group;
    private ApplicationWindow? _window;
    private TextBlock? _label;
    private bool _titleAllowed;

    /// <summary>Width of a window's button with its title (buttons not combined).</summary>
    public const double TitledWidth = 160;

    public AppButton(DockItem? item, AppGroup? group)
    {
        Item = item;
        Width = 44;
        Height = 46;
        Margin = new Thickness(1, 0, 1, 0);
        Background = Brushes.Transparent;
        Focusable = false;
        AllowDrop = true;

        _hover = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(1, 3, 1, 3), Opacity = 0 };
        _hover.SetResourceReference(Border.BackgroundProperty, "DockHoverBrush");

        _icon = new IconImage
        {
            Width = IconSize,
            Height = IconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _pressScale, _launchOffset } },
        };

        _overlay = new Image
        {
            Width = 15,
            Height = 15,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 7),
        };
        RenderOptions.SetBitmapScalingMode(_overlay, BitmapScalingMode.HighQuality);

        // Notification badge (Red pill / circle)
        _badgeBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 59, 48)), // Vibrant notification red
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            MinHeight = 16,
            MinWidth = 16,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 1, 0),
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(3.5, 0, 3.5, 0),
        };
        _badgeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        _badgeBorder.Child = _badgeText;

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            ShowThumbnailPreview();
        };

        _indicator = new Border
        {
            Height = 3,
            Width = 5,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2),
            Visibility = Visibility.Collapsed,
        };

        _progressFill = new Border { CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left };
        _progressTrack = new Grid
        {
            Height = 3,
            Width = 26,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        _progressTrack.Children.Add(new Border { CornerRadius = new CornerRadius(1) }.WithResource(Border.BackgroundProperty, "TrackBrush"));
        _progressTrack.Children.Add(_progressFill);

        Children.Add(_hover);
        Children.Add(_icon);
        Children.Add(_overlay);
        Children.Add(_badgeBorder);
        Children.Add(_progressTrack);
        Children.Add(_indicator);

        MouseEnter += (_, _) =>
        {
            Motion.Fade(_hover, 1, 120);
            AnimatePress(HoverScale);
            if (_group is { WindowCount: > 0 } && !DockWindow.IsEditingAt(this))
            {
                if (WindowPreviewWindow.Instance.IsVisible)
                    ShowThumbnailPreview();
                else
                    _previewTimer.Start();
            }
            else
            {
                _previewTimer.Stop();
                WindowPreviewWindow.Instance.HidePreview();
            }
        };
        MouseLeave += (_, _) =>
        {
            Motion.Fade(_hover, 0, 220);
            AnimatePress(1);
            _previewTimer.Stop();
            WindowPreviewWindow.Instance.ScheduleHide(100);
        };
        MouseLeftButtonDown += (_, _) => AnimatePress(0.86);
        Loaded += OnFirstLoaded;
        MouseLeftButtonUp += OnLeftUp;
        MouseDown += OnMiddleDown;
        ContextMenu = new ContextMenu();
        ContextMenuOpening += OnContextMenuOpening;

        _dragActivateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _dragActivateTimer.Tick += (_, _) =>
        {
            _dragActivateTimer.Stop();
            if ((_window ?? _group?.PrimaryWindow ?? _group?.Windows.FirstOrDefault()) is { } win)
            {
                if (win.IsMinimized) win.Restore();
                win.BringToFront();
            }
        };

        DragEnter += OnFileDragEnter;
        DragOver += OnFileDragOver;
        DragLeave += OnFileDragLeave;
        Drop += OnFileDrop;

        LoadPinnedIcon();
        Group = group;
    }

    public DockItem? Item { get; }

    public bool IsPinned => Item is not null;

    public AppGroup? Group
    {
        get => _group;
        set
        {
            if (ReferenceEquals(_group, value)) return;
            if (_group is not null) _group.PropertyChanged -= OnGroupChanged;
            _group = value;
            if (_group is not null) _group.PropertyChanged += OnGroupChanged;
            Refresh();
        }
    }

    /// <summary>
    /// The one window this button stands for when buttons aren't combined (<see cref="CombineButtons.Never"/>); null for a
    /// button of all the app's windows.
    /// </summary>
    public ApplicationWindow? Window
    {
        get => _window;
        set
        {
            if (ReferenceEquals(_window, value)) return;
            if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
            _window = value;
            if (_window is not null) _window.PropertyChanged += OnWindowChanged;
            ApplyTitleLayout();
            Refresh();
        }
    }

    /// <summary>Whether a window's button shows its title next to the icon (a horizontal dock).</summary>
    public bool TitleAllowed
    {
        get => _titleAllowed;
        set
        {
            if (_titleAllowed == value) return;
            _titleAllowed = value;
            ApplyTitleLayout();
            Refresh();
        }
    }

    private bool ShowsTitle => _titleAllowed && _window is not null;

    /// <summary>The pinned item whose app this window belongs to, for one more window of a pinned app (after its pin).</summary>
    public DockItem? PinnedBy { get; set; }

    private static readonly HashSet<string> WindowProperties = new()
    {
        nameof(ApplicationWindow.Title), nameof(ApplicationWindow.State), nameof(ApplicationWindow.OverlayIcon),
        nameof(ApplicationWindow.ProgressState), nameof(ApplicationWindow.ProgressValue),
    };

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null || WindowProperties.Contains(e.PropertyName)) Dispatcher.BeginInvoke(Refresh);
    }

    /// <summary>A window's button: the icon at the start and the title after it, within <see cref="TitledWidth"/>.</summary>
    private void ApplyTitleLayout()
    {
        bool titled = ShowsTitle;
        if (titled && _label is null)
        {
            _label = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(42, 0, 8, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
            };
            _label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Children.Insert(Children.IndexOf(_icon) + 1, _label);
        }
        if (_label is not null) _label.Visibility = titled ? Visibility.Visible : Visibility.Collapsed;

        Width = titled ? TitledWidth : 44;
        _icon.HorizontalAlignment = titled ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _icon.Margin = titled ? new Thickness(7, 0, 0, 2) : new Thickness(0, 0, 0, 2);
        _overlay.HorizontalAlignment = titled ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _overlay.Margin = titled ? new Thickness(24, 0, 0, 7) : new Thickness(0, 0, 5, 7);
        _badgeBorder.HorizontalAlignment = titled ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _badgeBorder.Margin = titled ? new Thickness(26, 1, 0, 0) : new Thickness(0, 1, 1, 0);
        _progressTrack.HorizontalAlignment = titled ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _progressTrack.Margin = titled ? new Thickness(9, 0, 0, 8) : new Thickness(0, 0, 0, 8);
    }

    public string Title
    {
        get
        {
            if (_window is { } window && !string.IsNullOrWhiteSpace(window.Title)) return window.Title;
            if (!string.IsNullOrWhiteSpace(Item?.Name)) return Item!.Name!;
            if (_group is not null && !string.IsNullOrWhiteSpace(_group.Title)) return _group.Title;
            if (Item?.Path is { } path)
            {
                if (path.StartsWith(AppKeys.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
                    return path[AppKeys.AppsFolderPrefix.Length..].Split('!')[0].Split('_')[0];
                return Path.GetFileNameWithoutExtension(path);
            }
            return "";
        }
    }

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(Refresh);

    public void Refresh()
    {
        var group = _group;
        var window = _window;
        bool running = window is not null || group is { WindowCount: > 0 };
        if (_launching && (group?.WindowCount ?? 0) > _launchBaseline) EndLaunchFeedback();
        // A window's button shows that window's state; otherwise the app's.
        bool flashing = window is not null ? window.State == ApplicationWindow.WindowState.Flashing : group?.IsFlashing == true;
        bool active = window is not null ? window.State == ApplicationWindow.WindowState.Active : group?.IsActive == true;
        int windowCount = window is not null ? 1 : group?.WindowCount ?? 0;
        var overlay = window is not null ? window.OverlayIcon : group?.OverlayIcon;
        var progress = window is not null ? WindowProgress.Of(window) : WindowProgress.Of(group);

        if (Item is null || _icon.Icon is null)
            _icon.Icon = group?.Icon ?? _icon.Icon;
        else if (_iconIsFallback && group?.Icon is { } groupIcon && !ReferenceEquals(groupIcon, ShellIcons.GetDefaultAppIcon()))
            _icon.Icon = groupIcon; // Pinned icon unavailable: use the running window's icon meanwhile.

        _overlay.Source = overlay;
        _overlay.Visibility = overlay is null ? Visibility.Collapsed : Visibility.Visible;
        if (_label is not null) _label.Text = Title;

        var style = AppServices.Config.RunningIndicator;
        if (!running || style == RunningIndicatorStyle.Off)
        {
            _indicator.Visibility = Visibility.Collapsed;
            if (_dots is not null) _dots.Visibility = Visibility.Collapsed;
        }
        else
        {
            string brush = flashing ? "AccentOrangeBrush" : active ? "ActiveIndicatorBrush" : "IndicatorBrush";
            if (style == RunningIndicatorStyle.Dots)
            {
                // One dot per window (up to three), macOS style.
                _indicator.Visibility = Visibility.Collapsed;
                EnsureDots();
                _dots!.Visibility = Visibility.Visible;
                for (int i = 0; i < _dots.Children.Count; i++)
                {
                    var dot = (System.Windows.Shapes.Ellipse)_dots.Children[i];
                    dot.Visibility = i < Math.Min(windowCount, 3) ? Visibility.Visible : Visibility.Collapsed;
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
                }
            }
            else
            {
                if (_dots is not null) _dots.Visibility = Visibility.Collapsed;
                _indicator.Visibility = Visibility.Visible;
                _indicator.SetResourceReference(Border.BackgroundProperty, brush);
                double width = active || flashing ? 14 : windowCount > 1 ? 9 : 5;
                _indicator.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            }
        }

        _progressTrack.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        if (progress is { } p)
        {
            _progressFill.Width = p.Indeterminate ? 26 : 26 * p.Value;
            _progressFill.SetResourceReference(Border.BackgroundProperty,
                p.Error ? "AccentOrangeBrush" : p.Indeterminate ? "TextSecondaryBrush" : "AccentGreenBrush");
        }

        UpdateBadge(running ? (window is not null ? new[] { window.Title ?? "" } : group!.Windows.Select(w => w.Title)) : null, overlay);

        // Live thumbnail preview already shows open windows; otherwise the name label.
        DockLabel.Set(this, running ? null : Title);
        System.Windows.Automation.AutomationProperties.SetName(this, Title);
        System.Windows.Automation.AutomationProperties.SetHelpText(this, !running ? L.T("Not running")
            : flashing ? L.T("Needs attention")
            : windowCount == 1 ? L.T("Running") : L.T("Running, {0} windows", windowCount));
    }

    private void ShowThumbnailPreview()
    {
        if (_group is not { WindowCount: > 0 }) return;
        WindowPreviewWindow.Instance.ShowFor(this, _group, DockWindow.EdgeAt(this), _window);
    }

    /// <param name="titles">The titles of the windows the button stands for (null: not running).</param>
    private void UpdateBadge(IEnumerable<string>? titles, ImageSource? overlay)
    {
        if (titles is null)
        {
            _badgeBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var (badgeText, hasDot) = AppButtonBadge.FromTitles(titles);

        if (!string.IsNullOrEmpty(badgeText))
        {
            _badgeText.Text = badgeText;
            _badgeText.Visibility = Visibility.Visible;
            _badgeBorder.MinWidth = 16;
            _badgeBorder.MinHeight = 16;
            _badgeBorder.CornerRadius = new CornerRadius(8);
            _badgeBorder.Padding = new Thickness(3.5, 0, 3.5, 0);
            _badgeBorder.Visibility = Visibility.Visible;
        }
        else if (hasDot || (overlay is not null && _overlay.Source is null))
        {
            _badgeText.Text = "";
            _badgeText.Visibility = Visibility.Collapsed;
            _badgeBorder.MinWidth = 10;
            _badgeBorder.MinHeight = 10;
            _badgeBorder.CornerRadius = new CornerRadius(5);
            _badgeBorder.Padding = new Thickness(0);
            _badgeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            _badgeBorder.Visibility = Visibility.Collapsed;
        }
    }

    private static string Trim(string text, int max) => text.Length > max ? text[..(max - 1)] + "…" : text;

    private const double HoverScale = 1.08;

    private void AnimatePress(double scale)
    {
        IEasingFunction easing = scale < 1
            ? new CubicEase { EasingMode = EasingMode.EaseOut }
            : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        Motion.Scale(_pressScale, scale, scale < 1 ? 90 : 260, easing);
    }

    /// <summary>Newly added dock button animates in from small to full size.</summary>
    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        Motion.Appear(this);
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        AnimatePress(IsMouseOver ? HoverScale : 1);
        // In edit mode a click only picks the button up for moving.
        if (DockDragHelper.JustDragged || DockWindow.IsEditingAt(this)) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && Item is not null)
        {
            BeginLaunchFeedback();
            AppLauncher.Launch(Item, newInstance: true);
            return;
        }
        if (_window is { } window)
        {
            AppLauncher.ActivateWindow(window);
            return;
        }
        if (_group is not { WindowCount: > 0 } && Item is not null) BeginLaunchFeedback();
        AppLauncher.Activate(Item, _group);
    }

    // ------------------------------------------------------------------ Launch feedback

    private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(12);
    private bool _launching;
    private int _launchBaseline;
    private DispatcherTimer? _launchTimer;

    /// <summary>
    /// The icon bounces (macOS style) until the app's window appears, so a slow app still shows the click landed.
    /// With reduced motion it gently pulses instead; with animations off it just dims.
    /// </summary>
    private void BeginLaunchFeedback()
    {
        _launchBaseline = _group?.WindowCount ?? 0;
        if (_launchTimer is null)
        {
            _launchTimer = new DispatcherTimer { Interval = LaunchTimeout };
            _launchTimer.Tick += (_, _) => EndLaunchFeedback();
        }
        _launchTimer.Stop();
        _launchTimer.Start();
        if (_launching) return;
        _launching = true;
        Services.DockSounds.Play(DockSound.Launch);

        switch (Motion.Level)
        {
            case MotionLevel.Full:
                var bounce = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280)),
                    new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(560)),
                    new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                bounce.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(760))));
                _launchOffset.BeginAnimation(TranslateTransform.YProperty, bounce);
                break;
            case MotionLevel.Reduced:
                _icon.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(650))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                });
                break;
            default:
                _icon.Opacity = 0.55;
                break;
        }
        System.Windows.Automation.AutomationProperties.SetHelpText(this, L.T("Starting"));
    }

    private void EndLaunchFeedback()
    {
        _launchTimer?.Stop();
        if (!_launching) return;
        _launching = false;
        _launchOffset.BeginAnimation(TranslateTransform.YProperty, null);
        _launchOffset.Y = 0;
        _icon.BeginAnimation(OpacityProperty, null);
        _icon.Opacity = 1;
    }

    // ------------------------------------------------------------------ Wheel

    private int _wheel;

    /// <summary>
    /// The wheel over the app brings its windows forward one after another (down: the next, up: the previous). A
    /// touchpad sends small steps; they add up to one notch first. False when the app has no window.
    /// </summary>
    internal bool CycleWindows(int delta)
    {
        var windows = _window is { } own ? new List<ApplicationWindow> { own } : _group?.Windows.ToList();
        if (windows is not { Count: > 0 } || DockWindow.IsEditingAt(this)) return false;
        _wheel += delta;
        if (Math.Abs(_wheel) < Mouse.MouseWheelDeltaForOneLine) return true;
        int notch = _wheel;
        _wheel = 0;
        int active = windows.FindIndex(w => w.State == ApplicationWindow.WindowState.Active && !w.IsMinimized);
        var window = windows[WindowCycle.Next(active, windows.Count, notch)];
        if (window.IsMinimized) window.Restore();
        window.BringToFront();
        return true;
    }

    private void OnMiddleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || DockWindow.IsEditingAt(this)) return;
        e.Handled = true;
        _previewTimer.Stop();
        WindowPreviewWindow.Instance.HidePreview();
        // A window's button: middle click closes that window (as in a window preview).
        if (_window is { } window) window.Close();
        else StartNewInstance();
    }

    private void StartNewInstance()
    {
        BeginLaunchFeedback();
        if (Item is not null)
            AppLauncher.Launch(Item, newInstance: true);
        else if (_group is not null && AppLauncher.PinnablePath(_group) is { } path)
            AppLauncher.Launch(path, newInstance: true);
    }

    private string? LaunchPath => Item?.Path ?? (_group is null ? null : AppLauncher.PinnablePath(_group));

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e) => BuildContextMenu();

    public void Detach()
    {
        EndLaunchFeedback();
        _previewTimer.Stop();
        _dragActivateTimer.Stop();
        _iconRetryTimer?.Stop();
        if (_group is not null) _group.PropertyChanged -= OnGroupChanged;
        if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
    }
}

/// <summary>Which window the wheel brings forward next.</summary>
internal static class WindowCycle
{
    /// <param name="active">Index of the window in front (-1: none of them).</param>
    /// <param name="count">How many windows there are.</param>
    /// <param name="delta">The wheel: negative (down) moves on, positive (up) goes back.</param>
    public static int Next(int active, int count, int delta)
    {
        if (count <= 1) return 0;
        if (active < 0) return delta < 0 ? 0 : count - 1;
        return delta < 0 ? (active + 1) % count : (active - 1 + count) % count;
    }
}

/// <summary>Position for newly pinned applications: immediately after the last app item.</summary>
public static class DockItemsIndex
{
    public static int EndOfApps()
    {
        var items = AppServices.Config.Items;
        int last = items.FindLastIndex(i => i.Kind == DockItemKind.App);
        return last < 0 ? 0 : last + 1;
    }
}

internal static class ElementExtensions
{
    public static T WithResource<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }
}
