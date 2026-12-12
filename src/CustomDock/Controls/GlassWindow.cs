using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Controls;

/// <summary>
/// The window every DockHub window is built on: no system title bar, the dock's material behind the content (the
/// theme's tint over acrylic or blur, with the Liquid Glass rim and sheen when that is on, an opaque theme color for a
/// solid dock or a contrast theme), caption buttons of its own, dragging from any empty spot and Esc to close. It
/// follows theme and backdrop changes while open.
/// </summary>
public class GlassWindow : Window
{
    public static readonly DependencyProperty FrameCornerRadiusProperty = DependencyProperty.Register(
        nameof(FrameCornerRadius), typeof(CornerRadius), typeof(GlassWindow),
        new PropertyMetadata(new CornerRadius(WindowEffects.IsWindows11 ? 8 : 0)));

    private static readonly Uri IconUri = new("pack://application:,,,/DockHub;component/Assets/DockHub.ico");

    private readonly WindowChrome _chrome;
    private Border? _frame, _tint, _sheen, _shade, _rim, _innerRim;
    private FrameworkElement? _body, _caption;
    private Button? _minimize, _maximize, _close;
    private IntPtr _hwnd;

    public CornerRadius FrameCornerRadius
    {
        get => (CornerRadius)GetValue(FrameCornerRadiusProperty);
        set => SetValue(FrameCornerRadiusProperty, value);
    }

    /// <summary>Height of the strip at the top that moves the window (the caption buttons sit in it).</summary>
    public double CaptionHeight
    {
        get => _chrome.CaptionHeight;
        set => _chrome.CaptionHeight = value;
    }

    /// <summary>Esc closes the window (default on; the settings window turns it off).</summary>
    public bool CloseOnEscape { get; set; } = true;

    /// <summary>Shows the close button (default on; cards with their own buttons turn it off).</summary>
    public bool ShowCloseButton { get; set; } = true;

    /// <summary>Lets a press on any empty spot move the window (default on).</summary>
    public bool DragAnywhere { get; set; } = true;

    public GlassWindow()
    {
        SetResourceReference(TemplateProperty, "GlassWindowTemplate");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 13;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Background = Brushes.Transparent;
        try { Icon = BitmapFrame.Create(IconUri); }
        catch { /* the window simply has no icon */ }

        _chrome = new WindowChrome
        {
            CaptionHeight = 32,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(-1),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(this, _chrome);

        ThemeManager.ThemeChanged += OnThemeChanged;
        AppServices.Config.PropertyChanged += OnConfigChanged;
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            AppServices.Config.PropertyChanged -= OnConfigChanged;
        };
        StateChanged += (_, _) => UpdateState();
        Loaded += (_, _) => PlayOpen();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _frame = GetTemplateChild("PART_Frame") as Border;
        _tint = GetTemplateChild("PART_Tint") as Border;
        _sheen = GetTemplateChild("PART_Sheen") as Border;
        _shade = GetTemplateChild("PART_Shade") as Border;
        _rim = GetTemplateChild("PART_Rim") as Border;
        _innerRim = GetTemplateChild("PART_InnerRim") as Border;
        _body = GetTemplateChild("PART_Body") as FrameworkElement;
        _caption = GetTemplateChild("PART_Caption") as FrameworkElement;
        _minimize = GetTemplateChild("PART_Minimize") as Button;
        _maximize = GetTemplateChild("PART_Maximize") as Button;
        _close = GetTemplateChild("PART_Close") as Button;

        if (_minimize is not null)
        {
            _minimize.ToolTip = L.T("Minimize");
            _minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        }
        if (_maximize is not null)
            _maximize.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (_close is not null)
        {
            _close.ToolTip = L.T("Close");
            _close.Click += (_, _) => Close();
        }
        UpdateCaption();
        UpdateState();
        ApplyMaterial();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        bool resizable = ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        _chrome.ResizeBorderThickness = resizable ? new Thickness(6) : new Thickness(0);
        UpdateCaption();
        ApplyMaterial();
    }

    private const long WS_SYSMENU = 0x00080000;

    /// <summary>
    /// With the frame stretched over the whole window for the system backdrop, Windows 11 draws its own minimize,
    /// maximize and close buttons under ours, which then look doubled. A window without a system menu gets none; ours
    /// keep working (and WPF puts the style back after some changes, so this runs with every material change).
    /// </summary>
    private void HideSystemCaptionButtons()
    {
        if (_hwnd == IntPtr.Zero) return;
        long style = Native.NativeMethods.GetStyle(_hwnd);
        if ((style & WS_SYSMENU) != 0)
            Native.NativeMethods.SetWindowLongPtr(_hwnd, Native.NativeMethods.GWL_STYLE, new IntPtr(style & ~WS_SYSMENU));
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        HideSystemCaptionButtons();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        // Without a system menu Windows doesn't turn Alt+F4 into a close by itself.
        if (e.Key == Key.System && e.SystemKey == Key.F4)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key != Key.Escape || !CloseOnEscape) return;
        e.Handled = true;
        Close();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.Handled || !DragAnywhere || WindowState != WindowState.Normal || IsInteractive(e.OriginalSource as DependencyObject)) return;
        try { DragMove(); }
        catch (InvalidOperationException) { /* the button was already up */ }
    }

    /// <summary>Presses on controls (buttons, fields, lists, scroll bars) belong to them, not to moving the window.</summary>
    private bool IsInteractive(DependencyObject? source)
    {
        for (var node = source; node is not null && node != this; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or TextBoxBase or PasswordBox or Selector or RangeBase or Thumb or ScrollBar or ScrollViewer or System.Windows.Documents.Hyperlink)
                return true;
        }
        return false;
    }

    private void UpdateCaption()
    {
        bool canMinimize = ResizeMode != ResizeMode.NoResize && WindowStyle != WindowStyle.ToolWindow;
        bool canMaximize = ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        if (_minimize is not null) _minimize.Visibility = canMinimize ? Visibility.Visible : Visibility.Collapsed;
        if (_maximize is not null) _maximize.Visibility = canMaximize ? Visibility.Visible : Visibility.Collapsed;
        if (_close is not null)
        {
            _close.Visibility = ShowCloseButton ? Visibility.Visible : Visibility.Collapsed;
            // The close button follows the window's rounded top right corner.
            double r = FrameCornerRadius.TopRight;
            Ui.SetCornerRadius(_close, new CornerRadius(0, r, 0, 0));
        }
    }

    private void UpdateState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        // A maximized chrome window reaches past the screen edge by the resize border.
        if (_frame is not null) _frame.Margin = maximized ? new Thickness(7) : new Thickness(0);
        if (_maximize is not null)
        {
            _maximize.Content = maximized ? "" : "";
            _maximize.ToolTip = L.T(maximized ? "Restore" : "Maximize");
        }
    }

    private void OnThemeChanged() => Dispatcher.BeginInvoke(ApplyMaterial);

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppConfig.Backdrop) or nameof(AppConfig.TintOpacity))
            Dispatcher.BeginInvoke(ApplyMaterial);
    }

    /// <summary>The window's material, from the dock's backdrop and the theme.</summary>
    private void ApplyMaterial()
    {
        if (_hwnd == IntPtr.Zero || _tint is null) return;
        var config = AppServices.Config;
        bool solid = ThemeManager.IsHighContrast || config.Backdrop == BackdropKind.Solid;
        bool liquid = ThemeManager.IsLiquid;

        HideSystemCaptionButtons();
        WindowEffects.ExtendGlass(_hwnd);
        WindowEffects.SetDarkMode(_hwnd, ThemeManager.IsDark);
        WindowEffects.SetCornerPreference(_hwnd, 2);

        if (solid)
        {
            WindowEffects.TrySetSystemBackdrop(_hwnd, 1);
            WindowEffects.ApplyDockBackdrop(_hwnd, BackdropKind.Solid, Colors.Transparent);
            _tint.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
            _tint.Opacity = 1;
            WindowEffects.SetBorderColor(_hwnd, TryFindResource("DockBorderColor") as Color?);
            Resources.Remove("ControlBrush");
            Resources.Remove("ControlBorderBrush");
        }
        else
        {
            // Acrylic from the system where it exists (smooth while moving), the dock's blur elsewhere.
            bool system = WindowEffects.TrySetSystemBackdrop(_hwnd, 3);
            if (!system) WindowEffects.ApplyDockBackdrop(_hwnd, BackdropKind.Blur, Colors.Transparent);
            else WindowEffects.ApplyDockBackdrop(_hwnd, BackdropKind.Solid, Colors.Transparent);
            _tint.SetResourceReference(Border.BackgroundProperty, "DockTintBrush");
            // The dock's own tint strength, kept readable: text sits on it here.
            double strength = Math.Clamp(config.TintOpacity, 0.2, 0.9);
            _tint.Opacity = system ? Math.Max(liquid ? 0.3 : 0.45, strength * 0.75) : Math.Max(0.7, strength);
            WindowEffects.SetBorderColor(_hwnd, liquid ? null : TryFindResource("DockBorderColor") as Color?);
            // Fields and buttons let the glass through instead of sitting on it as grey slabs.
            bool dark = ThemeManager.IsDark;
            Resources["ControlBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x99, 255, 255, 255));
            Resources["ControlBorderBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x1A, 0, 0, 0));
        }

        var glass = solid ? Visibility.Collapsed : Visibility.Visible;
        foreach (var layer in new[] { _sheen, _shade, _innerRim })
            if (layer is not null) layer.Visibility = glass;
        if (_rim is not null) _rim.Visibility = solid || !liquid ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The content rises into place as the window opens.</summary>
    private void PlayOpen()
    {
        if (_body is null || Motion.IsReduced) return;
        var move = new TranslateTransform(0, 8);
        _body.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }
}
