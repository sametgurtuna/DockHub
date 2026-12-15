using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Widgets;

namespace CustomDock.Dock;

/// <summary>
/// Hosts a widget inside a card on the dock; provides right-click menu and dragging.
/// Shows a summary tile instead of widget on vertical dock; full widget opens in a panel when clicked.
/// </summary>
public sealed class WidgetItemView : WidgetCard
{
    private readonly IWidgetHost _host;
    private Popup? _flyout;
    private WidgetCard? _flyoutCard;
    private bool _compact;
    private bool _editing;
    private bool _flyoutInteraction;
    private bool _flyoutFromKeyboard;
    private DateTime _flyoutClosedAt;
    private ScaledHost? _scaled;
    private FrameworkElement? _large;

    public WidgetItemView(DockItem item, WidgetBase widget, IWidgetHost host)
    {
        // Implicit styles don't apply to derived types; explicitly attach card style.
        SetResourceReference(StyleProperty, typeof(WidgetCard));
        Item = item;
        Widget = widget;
        _host = host;
        Content = widget;
        ContextMenu = new ContextMenu();
        ContextMenuOpening += OnContextMenuOpening;
        widget.CardAppearanceChanged += ApplyAppearance;
        widget.CompactAnchor = this;
        System.Windows.Automation.AutomationProperties.SetName(this, L.T("{0} widget", widget.Descriptor?.Name ?? ""));
        widget.BeforeCompactPopup = CloseFlyout;
        widget.IdleChanged += OnWidgetIdleChanged;
        item.PropertyChanged += OnIdleSettingChanged;
        // If widget hides itself (e.g. media widget when nothing is playing), hide the card too.
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(VisibilityProperty, typeof(UIElement))
            .AddValueChanged(widget, OnWidgetVisibilityChanged);
        Visibility = widget.Visibility;
        widget.SetDesktopSize(DesktopSize);
        ApplyCardHeight();
        ApplyAppearance();
        if (widget.AllowDrop)
        {
            AllowDrop = true;
            DragOver += (_, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            };
            Drop += (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    AppServices.RecycleBin.SendToRecycleBin(files);
                    e.Handled = true;
                }
            };
        }
        // On the desktop the widget follows the pointer (see DesktopWidgetsWindow.BeginMove); on the dock it is dragged and dropped.
        DockDragHelper.Attach(this, () => DockDragHelper.StringData(DockDragHelper.ItemFormat, item.Id),
            e => _host is DesktopWidgetsWindow desktop && desktop.BeginMove(this, e));
        MouseEnter += (_, _) => WindowPreviewWindow.Instance.HidePreview();
        Loaded += OnFirstLoaded;
    }

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        Motion.Appear(this, fromScale: 0.9);
    }

    public DockItem Item { get; }

    public WidgetBase Widget { get; }

    /// <summary>"Settings…" command in the right-click menu.</summary>
    public static event Action<DockItem>? SettingsRequested;

    /// <summary>Used by widget code (e.g. gear button inside panel) to request settings page.</summary>
    public static void RequestSettings(DockItem item) => SettingsRequested?.Invoke(item);

    private bool _verticalDock;

    /// <summary>Full card on horizontal dock, summary tile on vertical dock (and while idle, if the item asks for it).</summary>
    public void SetCompact(bool vertical)
    {
        _verticalDock = vertical;
        UpdateCompactMode();
    }

    private bool CollapsedWhileIdle => Item.CollapseWhenIdle && Widget.IsIdle;

    /// <summary>In edit mode a widget that hides itself (nothing playing) shows as its tile, so it can be moved or removed.</summary>
    private bool ShownForEditing => _editing && Widget.Visibility != Visibility.Visible;

    /// <summary>A sized desktop card always shows the widget: it has room, and its size is the point.</summary>
    private void UpdateCompactMode() => SetCompactCore(!IsSized && (_verticalDock || CollapsedWhileIdle || ShownForEditing));

    private void OnWidgetIdleChanged() => Dispatcher.BeginInvoke(UpdateCompactMode);

    private void OnIdleSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DockItem.CollapseWhenIdle)) UpdateCompactMode();
        else if (e.PropertyName == nameof(DockItem.Variant)) ApplyWidthClass();
        else if (e.PropertyName == nameof(DockItem.DesktopSize)) ApplyDesktopSize();
    }

    private void SetCompactCore(bool compact)
    {
        if (compact == _compact && Content is not null) return;
        _compact = compact;
        Widget.IsCompact = compact;
        CloseFlyout();

        if (compact)
        {
            if (_flyoutCard is not null) _flyoutCard.Content = null;
            ReleaseWidget();
            Content = Widget.Compact;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            Width = double.NaN;
            Height = 46;
            ClearValue(MinHeightProperty);
        }
        else
        {
            if (_flyoutCard is not null) _flyoutCard.Content = null;
            Content = FullContent();
            ApplyCardHeight();
        }
        ApplyAppearance();
    }

    /// <summary>
    /// On the desktop a card grows with its widget (a sticky note is a square of paper there): the dock's fixed card
    /// height would leave most of it outside the card, unpainted and click-through. On the dock, the style's height.
    /// </summary>
    private void ApplyCardHeight()
    {
        if (IsSized)
        {
            var (width, height) = DesktopCells.SizeOf(DesktopSize);
            Width = width;
            Height = height;
            ClearValue(MinHeightProperty);
        }
        else if (OnDesktop)
        {
            Width = double.NaN;
            Height = double.NaN;
            MinHeight = 46;
        }
        else ClearValue(HeightProperty);
    }

    // ------------------------------------------------------------------ Desktop sizes

    private bool OnDesktop => _host is DesktopWidgetsWindow;

    private DesktopSize DesktopSize => OnDesktop ? DesktopCells.Parse(Item.DesktopSize) : DesktopSize.Natural;

    /// <summary>A small, medium or large desktop card (not a widget from before 1.5, which keeps its dock size).</summary>
    private bool IsSized => DesktopSize != DesktopSize.Natural;

    /// <summary>The widget as the card shows it: itself, scaled to fill a small or medium card, or its large layout.</summary>
    private object FullContent()
    {
        ReleaseWidget();
        switch (DesktopSize)
        {
            case DesktopSize.Natural:
                return Widget;
            case DesktopSize.Large when Widget.HasLargeView:
                if (_large is null)
                {
                    try { _large = Widget.CreateLargeView(); }
                    catch (Exception ex) { Log.Error(ex, $"Large desktop layout failed: {Widget.Descriptor.Id}"); }
                }
                if (_large is not null)
                {
                    _large.IsHitTestVisible = !_editing;
                    return _large;
                }
                goto default;
            default:
                _scaled ??= new ScaledHost();
                _scaled.Child = Widget;
                return _scaled;
        }
    }

    /// <summary>Takes the widget out of wherever the card put it, so it can go somewhere else.</summary>
    private void ReleaseWidget()
    {
        if (_scaled is not null && ReferenceEquals(_scaled.Child, Widget)) _scaled.Child = null;
        if (ReferenceEquals(Content, Widget)) Content = null;
    }

    private void ApplyDesktopSize()
    {
        Widget.SetDesktopSize(DesktopSize);
        CloseFlyout();
        if (!_compact) Content = FullContent();
        UpdateCompactMode();
        ApplyCardHeight();
        ApplyAppearance();
    }

    /// <summary>The sizes this widget offers on the desktop: Large only with a large layout.</summary>
    private IEnumerable<DesktopSize> OfferedSizes()
    {
        yield return DesktopSize.Small;
        yield return DesktopSize.Medium;
        if (Widget.HasLargeView) yield return DesktopSize.Large;
    }

    private void SetSize(DesktopSize size)
    {
        // A stack is one card: all its widgets take the size.
        foreach (var member in DesktopStacks.Members(Item.StackId)) member.DesktopSize = DesktopCells.Format(size);
        Item.DesktopSize = DesktopCells.Format(size);
        AppServices.ConfigService.ScheduleSave();
    }

    private void OnWidgetVisibilityChanged(object? sender, EventArgs e) => UpdateVisibility();

    private void UpdateVisibility()
    {
        Visibility = _editing ? Visibility.Visible : Widget.Visibility;
        UpdateCompactMode();
    }

    /// <summary>
    /// Snaps the card to the grid and gives it its variant's minimum width while "Even widget widths" is on (the card
    /// style then centers the widget in any extra room).
    /// </summary>
    private void ApplyWidthClass()
    {
        SnapToGrid = AlignWidths && !_compact && !OnDesktop;
        var width = Widget.Descriptor.Variants.FirstOrDefault(v => v.Id == Widget.Variant)?.Width ?? WidgetWidth.Auto;
        MinWidth = SnapToGrid ? WidgetWidths.MinCardWidth(width) : 0;
    }

    private void ApplyAppearance()
    {
        ApplyWidthClass();
        Apply(this, compact: _compact);
        if (_flyoutCard is not null) Apply(_flyoutCard, compact: false);
    }

    private void Apply(WidgetCard card, bool compact)
    {
        // Seamless style: no card on the dock (the panel of a tile keeps its card). A widget with a color of its own
        // (sticky note, water) keeps it, a little fainter.
        if (OnDesktop && !ReferenceEquals(card, _flyoutCard))
        {
            ApplyDesktopLook(card);
            card.Padding = compact ? new Thickness(0) : Widget.CardPadding;
            return;
        }
        bool seamless = AppServices.Config.WidgetStyle == WidgetStyle.Seamless && !ReferenceEquals(card, _flyoutCard);
        if (Widget.CardBackground is { } background)
        {
            card.Background = seamless ? Faded(background) : background;
            card.BorderBrush = seamless ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        }
        else if (seamless)
        {
            // Transparent, not null: the whole card still takes the mouse (drag, menu, hover).
            card.Background = Brushes.Transparent;
            card.BorderBrush = Brushes.Transparent;
        }
        else
        {
            card.SetResourceReference(BackgroundProperty, "CardBrush");
            card.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
        }
        card.Padding = compact ? new Thickness(0) : Widget.CardPadding;
    }

    /// <summary>The desktop look (Settings › Widgets): glass or solid cards, or none with a shadow under the text.</summary>
    private void ApplyDesktopLook(WidgetCard card)
    {
        var config = AppServices.Config;
        card.CornerRadius = new CornerRadius(config.DesktopWidgetCorner);
        card.ClearValue(EffectProperty);
        if (Widget.CardBackground is { } own && config.DesktopWidgetLook != DesktopWidgetLook.Clear)
        {
            card.Background = own;
            card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            return;
        }
        switch (config.DesktopWidgetLook)
        {
            case DesktopWidgetLook.Solid:
                card.SetResourceReference(BackgroundProperty, "DockSolidBrush");
                card.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                break;
            case DesktopWidgetLook.Clear:
                // Transparent, not null: the card still takes the mouse. A soft shadow keeps text readable on any wallpaper.
                card.Background = Brushes.Transparent;
                card.BorderBrush = Brushes.Transparent;
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.65, Color = Colors.Black };
                break;
            default:
                card.SetResourceReference(BackgroundProperty, "CardBrush");
                card.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                break;
        }
    }

    /// <summary>A little fainter, so the colored card sits on the dock; its dark text keeps enough contrast. Contrast themes keep their colors.</summary>
    private static Brush Faded(Brush brush)
    {
        if (SystemParameters.HighContrast) return brush;
        var faded = brush.CloneCurrentValue();
        faded.Opacity = brush.Opacity * 0.8;
        faded.Freeze();
        return faded;
    }

    /// <summary>Picks up changed look settings (widget style, even widths).</summary>
    public void RefreshLook() => ApplyAppearance();

    // ------------------------------------------------------------------ Compact mode: click and panel

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_compact || DockDragHelper.JustDragged || e.Handled || _editing) return;
        e.Handled = true;
        if (Widget.OnCompactClick()) return;
        if (_flyout?.IsOpen == true || (_flyout is not null && PopupAnimationHelper.IsClosing(_flyout))) CloseFlyout();
        else if (DateTime.UtcNow - _flyoutClosedAt > TimeSpan.FromMilliseconds(250) && !PopupAnimationHelper.IsClosing(_flyout!)) OpenFlyout();
    }

    private void OpenFlyout()
    {
        if (_flyout is not null && (_flyout.IsOpen || PopupAnimationHelper.IsClosing(_flyout)))
            return;

        if (_flyout is null)
        {
            _flyoutCard = new WidgetCard { HoverEnabled = false };
            _flyoutCard.SetResourceReference(StyleProperty, typeof(WidgetCard));
            // The shared panel frame around the full widget; it is as wide as the widget's card.
            var frame = new WidgetFlyout
            {
                Title = Widget.Descriptor.Name,
                Padding = new Thickness(8, 8, 8, 6),
                Width = double.NaN,
                Content = _flyoutCard,
            };
            _flyout = new Popup
            {
                Child = frame,
                AllowsTransparency = true,
                StaysOpen = true,
                PopupAnimation = PopupAnimation.None,
                PlacementTarget = this,
            };
            _flyout.Closed += (_, _) =>
            {
                _flyoutClosedAt = DateTime.UtcNow;
                // Keyboard mode goes on at the tile.
                if (_flyoutFromKeyboard) WidgetFlyoutHost.ReturnFocus(_flyout, _host.Window);
                if (!_flyoutInteraction) return;
                _flyoutInteraction = false;
                _host.EndInteraction();
            };
        }

        if (_flyoutCard!.Content is null)
        {
            ReleaseWidget();
            Content = Widget.Compact;
            _flyoutCard.Content = Widget;
            Apply(_flyoutCard, compact: false);
        }

        PopupPlacement.PlacePopup(_flyout, this, _host.Edge, gap: 2);
        _flyoutInteraction = true;
        _host.BeginInteraction();
        WidgetFlyoutHost.Attach(_flyout, CloseFlyout);
        GlobalPopupDismissHook.RegisterPopup(_flyout);
        PopupAnimationHelper.AnimateOpen(_flyout, _host.Edge, this);
        _flyoutFromKeyboard = _host.IsKeyboardNavigating;
        if (_flyoutFromKeyboard) WidgetFlyoutHost.FocusFirst(_flyout);
    }

    private void CloseFlyout()
    {
        if (_flyout is { IsOpen: true } && !PopupAnimationHelper.IsClosing(_flyout))
            PopupAnimationHelper.ClosePopup(_flyout, _host.Edge, this);
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e) => BuildContextMenu();

    /// <summary>Edit mode: the panel closes and the widget's own controls stop taking clicks (the card is dragged instead).</summary>
    public void SetEditing(bool editing)
    {
        if (_editing == editing) return;
        _editing = editing;
        if (editing) CloseFlyout();
        Widget.SetEditing(editing);
        if (_large is not null) _large.IsHitTestVisible = !editing;
        UpdateVisibility();
    }

    /// <summary>Enter on the focused widget: runs its main action or opens its panel (compact), otherwise its menu.</summary>
    public void ActivateFromKeyboard()
    {
        if (!_compact) { OpenContextMenu(); return; }
        if (_flyout?.IsOpen == true) { CloseFlyout(); return; }
        if (Widget.OnCompactClick()) return;
        OpenFlyout();
    }

    /// <summary>Opens the right-click menu from the keyboard, or at the pointer for a right-click WPF never saw (a web widget's page).</summary>
    public void OpenContextMenu(bool atPointer = false)
    {
        BuildContextMenu();
        ContextMenu.PlacementTarget = this;
        ContextMenu.Placement = atPointer ? PlacementMode.MousePoint : PlacementMode.Top;
        ContextMenu.IsOpen = true;
    }

    private void BuildContextMenu()
    {
        CloseFlyout();
        var menu = ContextMenu;
        menu.Items.Clear();
        var descriptor = Widget.Descriptor;
        menu.Items.Add(DockMenu.Header(descriptor.Name));

        int before = menu.Items.Count;
        Widget.AddContextMenuItems(menu.Items);
        if (menu.Items.Count > before)
            menu.Items.Insert(before, DockMenu.Separator());

        menu.Items.Add(DockMenu.Separator());
        if (descriptor.Variants.Count > 1)
        {
            menu.Items.Add(DockMenu.Submenu("Appearance", "\uE8A9", descriptor.Variants.Select(v =>
                DockMenu.Check(v.Name, Widget.Variant == v.Id, () =>
                {
                    Item.Variant = v.Id;
                    AppServices.ConfigService.ScheduleSave();
                }))));
        }
        if (OnDesktop)
        {
            var size = DesktopSize;
            var sizes = OfferedSizes().Select(s => DockMenu.Check(SizeName(s), s == size, () => SetSize(s))).ToList();
            sizes.Add(DockMenu.Check("As on the dock", size == DesktopSize.Natural, () => SetSize(DesktopSize.Natural)));
            menu.Items.Add(DockMenu.Submenu("Size", "\uE740", sizes));
            menu.Items.Add(DockMenu.Check("Edit widgets", DesktopWidgets.IsEditing, () => DesktopWidgets.SetEditing(!DesktopWidgets.IsEditing)));
            if (StackPartners() is { Count: > 0 } partners)
            {
                menu.Items.Add(DockMenu.Submenu("Stack with", "\uE8A4", partners.Select(target =>
                    DockMenu.Item(WidgetRegistry.Find(target.Widget)?.Name ?? target.Widget ?? "", null, () =>
                    {
                        DesktopStacks.Join(Item, target);
                        AppServices.ConfigService.ScheduleSave();
                        AppServices.Config.NotifyItemsChanged();
                    }))));
            }
            if (Item.StackId is { } stackId)
            {
                menu.Items.Add(DockMenu.Check("Smart stack", Item.StackSmart, () => DesktopStacks.SetSmart(stackId, !Item.StackSmart)));
                menu.Items.Add(DockMenu.Item("Take out of the stack", "\uE8E6", () => DesktopStacks.Leave(Item)));
            }
        }
        menu.Items.Add(DockMenu.Item("Widget settings…", "\uE713", () => SettingsRequested?.Invoke(Item)));
        if (Widget.SupportsIdle)
            menu.Items.Add(DockMenu.Check("Collapse when idle", Item.CollapseWhenIdle, () =>
            {
                Item.CollapseWhenIdle = !Item.CollapseWhenIdle;
                AppServices.ConfigService.ScheduleSave();
            }));
        // Widgets inside a folder stay with their folder.
        if (AppServices.Config.Items.Contains(Item) && WidgetDisplays.Choices() is { Count: > 1 } displays)
        {
            var current = WidgetDisplays.Current(displays, Item);
            menu.Items.Add(DockMenu.Submenu("Show on", "\uE7F4", displays.Select(choice =>
                DockMenu.Check(choice.Label, ReferenceEquals(choice, current), () => WidgetDisplays.Move(Item, choice)))));
        }
        menu.Items.Add(DockMenu.Check("Pin to right edge", Item.PinnedEnd, () =>
        {
            Item.PinnedEnd = !Item.PinnedEnd;
            AppServices.Config.NotifyItemsChanged();
        }));
        menu.Items.Add(DockMenu.Item("Edit dock", "\uE70F", () => (Window.GetWindow(this) as DockWindow)?.EnterEditMode()));
        menu.Items.Add(DockMenu.Item("Remove from dock", "\uE77A", () => AppServices.ConfigService.RemoveItem(Item.Id)));
    }

    /// <summary>
    /// The other cards on this widget's display it can share a card with: one entry per stack (its front widget),
    /// not this widget's own stack.
    /// </summary>
    private List<DockItem> StackPartners()
    {
        var others = AppServices.Config.Items
            .Where(i => i.Kind == DockItemKind.Widget && WidgetDisplays.IsOnDesktop(i) && i.Id != Item.Id
                        && string.Equals(i.Display, Item.Display, StringComparison.OrdinalIgnoreCase)
                        && (Item.StackId is null || i.StackId != Item.StackId))
            .ToList();
        return others.Where(i => i.StackId is null)
            .Concat(others.Where(i => i.StackId is not null).GroupBy(i => i.StackId).Select(g => g.FirstOrDefault(m => m.StackFront) ?? g.First()))
            .ToList();
    }

    private static string SizeName(DesktopSize size) => size switch
    {
        DesktopSize.Small => "Small",
        DesktopSize.Medium => "Medium",
        _ => "Large",
    };

    public void Detach()
    {
        CloseFlyout();
        Widget.CardAppearanceChanged -= ApplyAppearance;
        Widget.IdleChanged -= OnWidgetIdleChanged;
        Item.PropertyChanged -= OnIdleSettingChanged;
        Widget.CompactAnchor = null;
        Widget.BeforeCompactPopup = null;
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(VisibilityProperty, typeof(UIElement))
            .RemoveValueChanged(Widget, OnWidgetVisibilityChanged);
    }
}

/// <summary>Thin separator between items.</summary>
public sealed class SeparatorView : Border
{
    private readonly Border _line;

    public SeparatorView(DockItem item, bool vertical)
    {
        Item = item;
        Background = Brushes.Transparent;
        _line = new Border { CornerRadius = new CornerRadius(0.5) };
        _line.SetResourceReference(BackgroundProperty, "SeparatorBrush");
        Child = _line;
        SetOrientation(vertical);
        ContextMenu = new ContextMenu();
        ContextMenu.Items.Add(DockMenu.Item("Remove separator", "\uE77A", () => AppServices.ConfigService.RemoveItem(item.Id)));
        DockDragHelper.Attach(this, () => DockDragHelper.StringData(DockDragHelper.ItemFormat, item.Id));
    }

    public DockItem? Item { get; }

    public SeparatorView() : this(false)
    {
    }

    /// <summary>For the automatic separator at the beginning of the running applications section.</summary>
    public SeparatorView(bool vertical)
    {
        Background = Brushes.Transparent;
        _line = new Border();
        _line.SetResourceReference(BackgroundProperty, "SeparatorBrush");
        Child = _line;
        SetOrientation(vertical);
    }

    public void SetOrientation(bool vertical)
    {
        if (vertical)
        {
            Width = 46;
            Height = 13;
            _line.Width = 28;
            _line.Height = 1;
        }
        else
        {
            Width = 13;
            Height = 46;
            _line.Width = 1;
            _line.Height = 28;
        }
    }
}
