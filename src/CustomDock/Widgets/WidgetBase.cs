using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using CustomDock.Core;

namespace CustomDock.Widgets;

/// <summary>Host environment where widgets are hosted (dock or settings gallery).</summary>
public interface IWidgetHost
{
    DockEdge Edge { get; }

    bool IsVertical { get; }

    Window Window { get; }

    /// <summary>Is this a gallery preview? (previews do not write persistent data or send notifications)</summary>
    bool IsPreview { get; }

    /// <summary>Suppresses auto-hide while a popup or menu is open.</summary>
    void BeginInteraction();

    void EndInteraction();

    /// <summary>Activates the dock window for text input.</summary>
    void ActivateForInput();

    /// <summary>The dock is used with the keyboard (keyboard mode): panels take the focus when they open.</summary>
    bool IsKeyboardNavigating => false;

    /// <summary>A window of desktop widgets, not a dock.</summary>
    bool IsDesktop => false;

    /// <summary>A full-screen app (a game, a video) is on this host's display, whether or not the dock hides for it.</summary>
    bool IsFullscreenActive => false;
}

/// <summary>
/// Base class for all widgets.
/// Lifecycle: instantiate → <see cref="OnAttached"/> (subscribe to services) → <see cref="OnVariantChanged"/> →
/// <see cref="OnDetached"/> (unsubscribe, persist data).
/// </summary>
public abstract class WidgetBase : UserControl
{
    public static readonly DependencyProperty CardBackgroundProperty = DependencyProperty.Register(
        nameof(CardBackground), typeof(Brush), typeof(WidgetBase),
        new PropertyMetadata(null, (d, _) => ((WidgetBase)d).CardAppearanceChanged?.Invoke()));

    public static readonly DependencyProperty CardPaddingProperty = DependencyProperty.Register(
        nameof(CardPadding), typeof(Thickness), typeof(WidgetBase),
        new PropertyMetadata(new Thickness(11, 0, 11, 0), (d, _) => ((WidgetBase)d).CardAppearanceChanged?.Invoke()));

    private IWidgetHost? _host;
    private CompactTile? _compact;

    protected WidgetBase()
    {
        Focusable = false;
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = true;
    }

    public WidgetDescriptor Descriptor { get; internal set; } = null!;

    public DockItem Item { get; internal set; } = null!;

    public string Variant
    {
        get
        {
            var variant = Item.Variant;
            return Descriptor.Variants.Any(v => v.Id == variant) ? variant! : Descriptor.DefaultVariant;
        }
    }

    /// <summary>null if card uses default glass background.</summary>
    public Brush? CardBackground { get => (Brush?)GetValue(CardBackgroundProperty); set => SetValue(CardBackgroundProperty, value); }

    public Thickness CardPadding { get => (Thickness)GetValue(CardPaddingProperty); set => SetValue(CardPaddingProperty, value); }

    public event Action? CardAppearanceChanged;

    protected IWidgetHost Host => _host ?? throw new InvalidOperationException("Widget is not attached yet.");

    public bool IsAttached { get; private set; }

    protected bool IsPreview => _host?.IsPreview ?? false;

    /// <summary>Name of widget-specific persistent state key.</summary>
    protected string StateKey => $"{Descriptor.Id}-{Item.Id}";

    // ------------------------------------------------------------------ Idle state

    private bool _isIdle;

    /// <summary>
    /// Nothing to show right now (no media playing, empty note, no reminders, timer not started). With
    /// <see cref="DockItem.CollapseWhenIdle"/> the dock shows the small tile instead of the full card.
    /// </summary>
    public bool IsIdle => _isIdle && !IsPreview;

    /// <summary>True once the widget has reported an idle state (only those widgets offer "Collapse when idle").</summary>
    public bool SupportsIdle { get; private set; }

    public event Action? IdleChanged;

    /// <summary>Widgets call this whenever their content changes.</summary>
    protected void SetIdle(bool idle)
    {
        SupportsIdle = true;
        if (_isIdle == idle) return;
        _isIdle = idle;
        IdleChanged?.Invoke();
    }

    internal void Attach(IWidgetHost host)
    {
        if (IsAttached) return;
        _host = host;
        IsAttached = true;
        Item.PropertyChanged += OnItemPropertyChanged;
        try
        {
            OnAttached();
            OnVariantChanged();
            OnLayoutChanged();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Failed to start widget: {Descriptor.Id}");
        }
    }

    internal void Detach()
    {
        if (!IsAttached) return;
        IsAttached = false;
        Item.PropertyChanged -= OnItemPropertyChanged;
        StopWatchingAway();
        try
        {
            OnDetached();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Failed to stop widget: {Descriptor.Id}");
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DockItem.Variant))
            OnVariantChanged();
    }

    // ------------------------------------------------------------------ Hidden dock and sleep

    private List<(DispatcherTimer Timer, Action? CatchUp)>? _awayTimers;
    private readonly HashSet<DispatcherTimer> _pausedTimers = new();
    private bool _sleeping;
    private bool _away;

    /// <summary>
    /// True while this widget's dock is hidden (auto-hide, a full-screen app) or the PC is going to sleep. Always false
    /// for desktop widgets and gallery previews.
    /// </summary>
    protected bool IsAway => _away;

    /// <summary>
    /// Stops <paramref name="timer"/> while the dock is hidden or the PC sleeps, and starts it again when the dock is back,
    /// calling <paramref name="catchUp"/> then (a refresh that was missed). Only timers that were running are restarted.
    /// Call it in <see cref="OnAttached"/>, after starting the timer.
    /// </summary>
    protected void PauseWhileAway(DispatcherTimer timer, Action? catchUp = null)
    {
        if (_awayTimers is null)
        {
            _awayTimers = new();
            DockVisibility.Changed += OnDockVisibilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        _awayTimers.Add((timer, catchUp));
        UpdateAway();
    }

    private void StopWatchingAway()
    {
        if (_awayTimers is null) return;
        DockVisibility.Changed -= OnDockVisibilityChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _awayTimers = null;
        _pausedTimers.Clear();
        _away = false;
        _sleeping = false;
    }

    private void OnDockVisibilityChanged(object dock, bool shown)
    {
        if (_host is not null && ReferenceEquals(dock, _host.Window)) UpdateAway();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is not (PowerModes.Suspend or PowerModes.Resume)) return;
        Dispatcher.BeginInvoke(() =>
        {
            _sleeping = e.Mode == PowerModes.Suspend;
            UpdateAway();
        });
    }

    /// <summary>
    /// True while the widget needs its timers even with the dock hidden, for an alert in the notch (a followed match is
    /// on). Call <see cref="RefreshAway"/> when the answer changes. Sleep pauses the timers all the same.
    /// </summary>
    protected virtual bool KeepRunningWhileHidden => false;

    /// <summary>Applies a change of <see cref="KeepRunningWhileHidden"/>.</summary>
    protected void RefreshAway() => UpdateAway();

    private void UpdateAway()
    {
        if (_awayTimers is null || _host is null) return;
        bool away = !_host.IsPreview && (_sleeping || !DockVisibility.IsShown(_host.Window) && !KeepRunningWhileHidden);
        if (away == _away) return;
        _away = away;
        if (away)
        {
            foreach (var (timer, _) in _awayTimers)
            {
                if (!timer.IsEnabled) continue;
                timer.Stop();
                _pausedTimers.Add(timer);
            }
            return;
        }
        foreach (var (timer, catchUp) in _awayTimers)
        {
            if (!_pausedTimers.Remove(timer)) continue;
            timer.Start();
            try
            {
                catchUp?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Widget failed to catch up: {Descriptor.Id}");
            }
        }
    }

    protected virtual void OnAttached()
    {
    }

    protected virtual void OnDetached()
    {
    }

    /// <summary>Called when variant changes (and on initial attach).</summary>
    protected virtual void OnVariantChanged()
    {
    }

    /// <summary>Called when dock edge or orientation changes.</summary>
    public virtual void OnLayoutChanged()
    {
    }

    /// <summary>True while the dock is in edit mode; the widget's own controls don't take clicks then.</summary>
    public bool IsEditing { get; private set; }

    /// <summary>Enters or leaves the dock's edit mode.</summary>
    internal void SetEditing(bool editing)
    {
        if (IsEditing == editing) return;
        IsEditing = editing;
        IsHitTestVisible = !editing;
        try
        {
            OnEditingChanged(editing);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Widget failed to switch edit mode: {Descriptor.Id}");
        }
    }

    /// <summary>
    /// Edit mode started or ended. Widgets that host a window of their own (web widgets) swap it for a picture, since
    /// nothing WPF draws can cover a hosted window.
    /// </summary>
    protected virtual void OnEditingChanged(bool editing)
    {
    }

    // ------------------------------------------------------------------ Desktop sizes

    /// <summary>The widget's size on the desktop (Natural on the dock and the top bar).</summary>
    public DesktopSize DesktopSize { get; private set; }

    /// <summary>
    /// The large desktop layout: used directly, without opening a panel (a list of headlines, the drawing board
    /// itself). Built once, when the widget is first made large; null when the widget has none.
    /// </summary>
    public virtual FrameworkElement? CreateLargeView() => null;

    /// <summary>Does the widget have a large desktop layout? Only those offer the Large size.</summary>
    public virtual bool HasLargeView => false;

    internal void SetDesktopSize(DesktopSize size)
    {
        if (DesktopSize == size) return;
        DesktopSize = size;
        try
        {
            OnDesktopSizeChanged(size);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Widget failed to change its desktop size: {Descriptor.Id}");
        }
    }

    /// <summary>The desktop size changed (the large view, if any, is on screen when this is Large).</summary>
    protected virtual void OnDesktopSizeChanged(DesktopSize size)
    {
        if (size == DesktopSize.Large) RefreshLarge();
    }

    /// <summary>
    /// How much the widget matters right now, 0-100, for a smart stack on the desktop: the time of day by default;
    /// widgets that know more (a followed match is on, a meeting starts soon) say so.
    /// </summary>
    public virtual int Relevance(DateTime now) => StackRules.TimeScore(Descriptor.Id, now);

    /// <summary>Is the large desktop layout on screen?</summary>
    protected bool IsLarge => DesktopSize == DesktopSize.Large;

    private StackPanel? _largePanel;
    private Action<StackPanel>? _fillLarge;

    /// <summary>
    /// A large layout that shows what the widget's panel shows, right on the card: a title and the panel's content,
    /// scrolling when it is long. <paramref name="fill"/> builds the content (usually the same code as the panel's);
    /// the widget calls <see cref="RefreshLarge"/> when its data changes.
    /// </summary>
    protected FrameworkElement PanelLargeView(string title, Action<StackPanel> fill, FrameworkElement? footer = null)
    {
        _fillLarge = fill;
        _largePanel = new StackPanel();
        var heading = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        var icon = new System.Windows.Shapes.Path
        {
            Data = Descriptor.Icon,
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.6,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, Descriptor.AccentKey);
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        heading.Children.Add(icon);
        heading.Children.Add(WidgetUi.Text("TitleText", title, 14));
        var scroll = new ScrollViewer
        {
            Content = _largePanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false,
        };
        var root = new DockPanel { LastChildFill = true, Margin = new Thickness(4, 6, 4, 4) };
        DockPanel.SetDock(heading, System.Windows.Controls.Dock.Top);
        root.Children.Add(heading);
        if (footer is not null)
        {
            // Stays put under the list (a box to type into keeps its text and focus when the list is built again).
            DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
            root.Children.Add(footer);
        }
        root.Children.Add(scroll);
        // Made when the card turns large, after the size was set: fill it now, not at the next update.
        RefreshLarge();
        return root;
    }

    /// <summary>Builds the large layout again (only while it is on screen).</summary>
    protected void RefreshLarge()
    {
        if (!IsLarge || _largePanel is null || _fillLarge is null) return;
        try
        {
            _largePanel.Children.Clear();
            _fillLarge(_largePanel);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Large desktop layout failed to refresh: {Descriptor.Id}");
        }
    }

    // ------------------------------------------------------------------ Vertical dock (compact tile)

    /// <summary>Summary tile shown in vertical dock (created on first access).</summary>
    public CompactTile Compact
    {
        get
        {
            if (_compact is null)
            {
                _compact = new CompactTile();
                _compact.ShowGlyph(Descriptor.Icon, Descriptor.AccentKey);
                RefreshCompact();
            }
            return _compact;
        }
    }

    /// <summary>Is the widget shown as a compact tile in vertical dock?</summary>
    public bool IsCompact { get; internal set; }

    /// <summary>Anchor element for inner popups in compact mode; closes panel before opening.</summary>
    internal FrameworkElement? CompactAnchor { get; set; }

    internal Action? BeforeCompactPopup { get; set; }

    /// <summary>Called after widget updates its appearance; updates tile if present.</summary>
    protected void RefreshCompact()
    {
        if (_compact is null) return;
        try
        {
            UpdateCompact(_compact);
            _compact.ToolTip = ToolTip;
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Failed to update compact view: {Descriptor.Id}");
        }
    }

    /// <summary>Fills tile with widget's current state. Default: icon only.</summary>
    protected virtual void UpdateCompact(CompactTile tile)
    {
    }

    /// <summary>
    /// Called when tile is clicked. Widgets that perform primary action directly return true;
    /// if false is returned, the full widget is opened in a flyout panel.
    /// </summary>
    public virtual bool OnCompactClick() => false;

    /// <summary>Adds widget-specific commands to the top of the context menu.</summary>
    public virtual void AddContextMenuItems(ItemCollection items)
    {
    }

    protected T GetSettings<T>() where T : ObservableObject, new()
        => AppServices.ConfigService.GetItemSettings<T>(Item);

    /// <summary>Shows the named variant layout and hides others (e.g. "Layout_full").</summary>
    protected void ShowLayout(params FrameworkElement[] layouts)
    {
        foreach (var layout in layouts)
            layout.Visibility = layout.Name == "Layout_" + Variant ? Visibility.Visible : Visibility.Collapsed;
    }

    private DateTime _lastPopupClosedAt = DateTime.MinValue;

    /// <summary>Closes popup with smooth macOS-style animation.</summary>
    protected void ClosePopup(Popup popup)
    {
        if (popup is null) return;
        Dock.PopupAnimationHelper.ClosePopup(popup, Host.Edge, popup.PlacementTarget as FrameworkElement ?? this);
    }

    /// <summary>Opens popup or closes it if already open (toggle).</summary>
    protected void TogglePopup(Popup popup, UIElement? target = null)
    {
        if (popup.IsOpen || Dock.PopupAnimationHelper.IsClosing(popup))
        {
            ClosePopup(popup);
            return;
        }
        OpenPopup(popup, target);
    }

    /// <summary>Opens popup in correct direction according to dock edge and prevents auto-hide while open.</summary>
    protected void OpenPopup(Popup popup, UIElement? target = null)
    {
        if (popup.IsOpen || Dock.PopupAnimationHelper.IsClosing(popup))
        {
            ClosePopup(popup);
            return;
        }

        // Prevent reopening if dismiss hook just closed it on click (toggle feel)
        if (DateTime.UtcNow - _lastPopupClosedAt < TimeSpan.FromMilliseconds(250))
            return;

        if (IsCompact && CompactAnchor is not null)
        {
            BeforeCompactPopup?.Invoke();
            target = CompactAnchor;
        }
        var anchor = target as FrameworkElement ?? this;
        if (!IsPreview) Services.DockSounds.Play(Core.DockSound.Open);
        WidgetFlyoutHost.Open(popup, anchor, Host, IsPreview ? 6 : 8, () => ClosePopup(popup), () => _lastPopupClosedAt = DateTime.UtcNow);
    }

    /// <summary>Shows notification (suppressed in preview mode).</summary>
    protected void Notify(string title, string body, string? tag = null, params Services.ToastAction[] actions)
    {
        if (IsPreview) return;
        AppServices.Notifications.Show(title, body, tag, actions);
    }
}
