using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

/// <summary>
/// The assistant on the dock (1.6): a small tile; its panel is the chat. Questions can change DockHub (asked first,
/// undoable), paste the clipboard to summarize it, or show today's summary. The history stays on this PC.
/// </summary>
public sealed class AssistantWidget : WidgetBase
{
    public const string Icon = "M12,3 L13.6,8.4 L19,10 L13.6,11.6 L12,17 L10.4,11.6 L5,10 L10.4,8.4 Z M18.5,15 L19.3,17.2 L21.5,18 L19.3,18.8 L18.5,21 L17.7,18.8 L15.5,18 L17.7,17.2 Z";

    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private readonly StackPanel _messages = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input;
    private readonly TextBlock _tileText;
    private readonly TextBlock _tileDetail;
    private readonly StackPanel _statusLayout;
    private readonly Grid _iconLayout;
    private bool _built;

    private static AssistantService Chat => AssistantService.Instance;

    public AssistantWidget()
    {
        Background = Brushes.Transparent;
        var (disc, _) = WidgetUi.IconDisc("\uE99A", "AccentPurpleBrush");
        _iconLayout = new Grid { Name = "Layout_icon", Children = { disc } };

        _tileText = WidgetUi.Text("TitleText", L.T("Ask DockHub"), 12.5);
        _tileText.TextTrimming = TextTrimming.CharacterEllipsis;
        _tileDetail = WidgetUi.Text("CaptionText");
        _tileDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        var (smallDisc, _) = WidgetUi.IconDisc("\uE99A", "AccentPurpleBrush", 28);
        smallDisc.Margin = new Thickness(0, 0, 8, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 150, Children = { _tileText, _tileDetail } };
        _statusLayout = new StackPanel { Name = "Layout_status", Orientation = Orientation.Horizontal, Children = { smallDisc, words } };

        var clear = WidgetUi.IconButton("\uE74D", L.T("Delete the chat history"), 26, 12);
        clear.Click += (_, _) => Chat.Clear();
        var settings = WidgetUi.IconButton("\uE713", L.T("Assistant settings"), 26, 12);
        settings.Click += (_, _) =>
        {
            ClosePopup(_popup!);
            App.Instance.ShowSettings("assistant");
        };
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, L.T("Assistant"), null,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { clear, settings } });
        _popup.Opened += OnPopupOpened;

        _scroll = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _messages };
        _input = new TextBox
        {
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 90,
            MinHeight = 32,
            Padding = new Thickness(8, 6, 8, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _input.KeyDown += OnInputKeyDown;
        _input.PreviewKeyDown += (_, e) =>
        {
            // Shift+Enter: a new line in the question.
            if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                int caret = _input.CaretIndex;
                _input.Text = _input.Text.Insert(caret, "\n");
                _input.CaretIndex = caret + 1;
                e.Handled = true;
            }
        };

        Content = new Grid { Background = Brushes.Transparent, Children = { _statusLayout, _iconLayout, _popup } };
        Cursor = Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
    }

    private static readonly List<AssistantWidget> s_onDock = new();

    /// <summary>Opens the chat of an assistant widget on a dock (the launcher's "?"); false when there is none.</summary>
    public static bool OpenOnDock()
    {
        var widget = s_onDock.FirstOrDefault(w => w.IsVisible);
        if (widget is null) return false;
        widget.BuildPanel();
        if (!widget._popup.IsOpen) widget.OpenPopup(widget._popup);
        return true;
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _tileDetail.Text = L.T("Move the dock to the left");
            return;
        }
        Chat.Changed += OnChanged;
        s_onDock.Add(this);
        RenderTile();
    }

    protected override void OnDetached()
    {
        Chat.Changed -= OnChanged;
        s_onDock.Remove(this);
    }

    protected override void OnVariantChanged() => ShowLayout(_statusLayout, _iconLayout);

    private void OnChanged()
    {
        RenderTile();
        if (_popup.IsOpen) RenderMessages();
    }

    private void RenderTile()
    {
        var last = Chat.Messages.LastOrDefault(m => m.Role == ChatRole.Assistant && m.Text.Length > 0);
        _tileText.Text = Chat.IsBusy ? L.T("Thinking…") : Chat.Pending is not null ? L.T("Waiting for you") : L.T("Ask DockHub");
        _tileDetail.Text = Chat.Pending is not null ? Chat.Pending.Lines.FirstOrDefault() ?? "" : last?.Text.Split('\n')[0] ?? L.T("Your assistant");
        ToolTip = Chat.Pending is not null ? L.T("The assistant waits for your answer.") : L.T("Assistant");
        RefreshCompact();
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, "AccentPurpleBrush");
        tile.Text = Chat.Pending is not null ? "!" : null;
    }

    private async void OnPopupOpened(object? sender, EventArgs e)
    {
        if (IsPreview) return;
        Host.ActivateForInput();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
        _input.Focus();
        Keyboard.Focus(_input);
        _scroll.ScrollToEnd();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        Send(_input.Text);
    }

    private void Send(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Chat.IsBusy) return;
        _input.Text = "";
        _ = Chat.AskAsync(text);
    }

    private void BuildPanel()
    {
        if (!_built)
        {
            _built = true;
            _panel.Children.Add(_scroll);
            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
            var send = WidgetUi.IconButton("\uE724", L.T("Send"), 32, 13);
            send.Margin = new Thickness(6, 0, 0, 0);
            send.Click += (_, _) => Send(_input.Text);
            DockPanel.SetDock(send, System.Windows.Controls.Dock.Right);
            bottom.Children.Add(send);
            bottom.Children.Add(_input);
            _panel.Children.Add(bottom);
            _panel.Children.Add(WidgetUi.Buttons(
                (L.T("Summarize the clipboard"), SummarizeClipboard),
                (L.T("My day"), ShowToday)));
        }
        RenderMessages();
    }

    private void SummarizeClipboard()
    {
        string text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        }
        catch
        {
            text = "";
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            _input.Text = "";
            _messages.Children.Add(WidgetUi.Note(L.T("The clipboard has no text.")));
            return;
        }
        if (text.Length > 20000) text = text[..20000];
        Send(L.T("Summarize this in a few sentences:") + "\n\n" + text);
    }

    private void ShowToday()
    {
        if (AssistantSummary.LastText is { } today && !Chat.IsBusy)
        {
            _messages.Children.Add(Bubble(today, mine: false, L.T("Your day")));
            _scroll.ScrollToEnd();
        }
        else _ = ShowTodayAsync();
    }

    private async Task ShowTodayAsync()
    {
        if (await AssistantSummary.ShowAsync(manual: true) is { } error) _messages.Children.Add(WidgetUi.Note(error));
        else if (AssistantSummary.LastText is { } today) _messages.Children.Add(Bubble(today, mine: false, L.T("Your day")));
        _scroll.ScrollToEnd();
    }

    private void RenderMessages()
    {
        _messages.Children.Clear();
        if (AssistantService.NotReady() is { } reason)
        {
            _messages.Children.Add(WidgetUi.EmptyState("\uE99A", L.T("Set up the assistant"), reason, L.T("Open settings"), () =>
            {
                ClosePopup(_popup);
                App.Instance.ShowSettings("assistant");
            }));
            _input.IsEnabled = false;
            return;
        }
        _input.IsEnabled = true;
        var shown = Chat.Messages.Where(m => m.Role != ChatRole.Tool && (m.Text.Length > 0 || m.Role == ChatRole.User)).TakeLast(40).ToList();
        if (shown.Count == 0 && !Chat.IsBusy)
            _messages.Children.Add(WidgetUi.EmptyState("\uE99A", L.T("Ask DockHub"),
                L.T("Try: \"Move the dock to the left\", \"Remind me to call Ada at 5 pm\", \"Pin Spotify\", \"Start focus for 25 minutes\".")));
        foreach (var message in shown) _messages.Children.Add(Bubble(message.Text, message.Role == ChatRole.User));

        // Done tools, as small lines under the answer that called them.
        var lastQuestion = Chat.Messages.Select((m, i) => (m, i)).LastOrDefault(x => x.m.Role == ChatRole.User).i;
        foreach (var result in Chat.Messages.Skip(lastQuestion).Where(m => m.Role == ChatRole.Tool && !m.IsError))
            if (Chat.Messages.SelectMany(m => m.ToolCalls).FirstOrDefault(c => c.Id == result.ToolCallId) is { } call && AssistantTools.NeedsConfirmation(call.Name))
                _messages.Children.Add(WidgetUi.Note("✓ " + AssistantTools.Describe(call)));

        if (Chat.Streaming.Length > 0) _messages.Children.Add(Bubble(Chat.Streaming, mine: false));
        else if (Chat.IsBusy && Chat.Pending is null) _messages.Children.Add(WidgetUi.Note(L.T("Thinking…")));
        if (Chat.Pending is { } pending) _messages.Children.Add(ConfirmCard(pending));
        if (Chat.Error is { } error) _messages.Children.Add(WidgetUi.Note(error));
        if (Chat.CanUndo) _messages.Children.Add(WidgetUi.Buttons((L.T("Undo"), Chat.UndoLast)));
        if (Chat.IsBusy && Chat.Pending is null) _messages.Children.Add(WidgetUi.Buttons((L.T("Stop"), Chat.Stop)));
        Dispatcher.BeginInvoke(_scroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private static FrameworkElement Bubble(string text, bool mine, string? caption = null)
    {
        var words = new TextBox
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            FontSize = 13,
        };
        words.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var stack = new StackPanel();
        if (caption is not null) stack.Children.Add(WidgetUi.Text("CaptionText", caption));
        stack.Children.Add(words);
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = mine ? new Thickness(48, 3, 0, 3) : new Thickness(0, 3, 48, 3),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = stack,
        };
        bubble.SetResourceReference(Border.BackgroundProperty, mine ? "SubtleFillHoverBrush" : "SurfaceLightBrush");
        return bubble;
    }

    private static FrameworkElement ConfirmCard(AssistantPending pending)
    {
        var stack = new StackPanel();
        stack.Children.Add(WidgetUi.Text("TitleText", L.T("DockHub will:"), 13));
        foreach (var line in pending.Lines)
        {
            var row = WidgetUi.Text("CaptionText", "• " + line);
            row.TextWrapping = TextWrapping.Wrap;
            row.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(row);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var allow = new Button { Content = L.T("Do it"), Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        allow.SetResourceReference(StyleProperty, "AccentButton");
        allow.Click += (_, _) => Chat.Decide(true);
        var cancel = new Button { Content = L.T("Cancel"), Padding = new Thickness(14, 4, 14, 4) };
        cancel.Click += (_, _) => Chat.Decide(false);
        buttons.Children.Add(allow);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        stack.Children.Add(WidgetUi.Note(L.T("You can undo it afterwards.")));
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 6, 0, 4), BorderThickness = new Thickness(1), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceLightBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "AccentPurpleBrush");
        return card;
    }
}
