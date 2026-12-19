using DockHub.Core.Apps;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DockHub.Dock;

/// <summary>
/// The windows of one running app as live pictures, beyond the dock, as 1.x and the taskbar show them. A click brings
/// that window forward; the cross closes it. DWM draws the pictures over this window's cards, so a shown preview costs
/// the dock nothing per frame. Made on first use and kept, hidden, for the next.
/// </summary>
internal sealed class PreviewWindow
{
    // Sizes in DIP. The cards sit on a canvas at places worked out here, so the pictures can be put over them
    // without waiting for a layout pass.
    private const double Pad = 8, Gap = 6;
    private const double CardWidth = 216, CardHeight = 162;
    private const double Inner = 8, TitleTop = 6, TitleHeight = 22;
    private const double ThumbTop = TitleTop + TitleHeight + 4, ThumbWidth = CardWidth - 2 * Inner, ThumbHeight = 120;
    private const double CloseSize = 22;

    private readonly Window _window = new();
    private readonly Canvas _root = new();
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly List<Thumbnail> _thumbnails = [];
    private Palette _palette = Palette.Dark;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _peekTimer;
    private nint _peekNext;
    private nint _peeking;

    public PreviewWindow()
    {
        _window.Content = _root;
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        _window.AppWindow.Title = "DockHub";
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: true);
        _root.PointerEntered += (_, _) => { HasPointer = true; PointerEntered?.Invoke(); };
        _root.PointerExited += (_, _) => { HasPointer = false; PointerLeft?.Invoke(); };
    }

    /// <summary>Resting on a card shows that window alone (1.x's "previewPeek").</summary>
    public bool PeekEnabled { get; set; } = true;

    public bool Shown { get; private set; }
    public bool HasPointer { get; private set; }

    /// <summary>The app shown now (null when hidden).</summary>
    public RunningApp? App { get; private set; }

    /// <summary>The windows shown, in order: to see whether a refresh changed anything.</summary>
    public IReadOnlyList<nint> Handles { get; private set; } = [];

    /// <summary>Where it is, in physical pixels (measurement).</summary>
    public RectInt32 Rect { get; private set; }

    /// <summary>How many cards got a live picture (measurement).</summary>
    public int LivePictures => _thumbnails.Count;

    public event Action? PointerEntered;
    public event Action? PointerLeft;

    /// <summary>A card was used (brought forward or closed): the dock hides the preview or refreshes it.</summary>
    public event Action<nint, bool>? Used;

    /// <summary>
    /// Shows the app's windows. <paramref name="tip"/> is the middle of the item's far side, in physical pixels;
    /// <paramref name="bounds"/> the display it is on.
    /// </summary>
    public void Show(RunningApp app, DockEdge edge, PointInt32 tip, RectInt32 bounds, Palette palette)
    {
        _palette = palette;
        double scale = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
        bool vertical = edge is DockEdge.Left or DockEdge.Right;
        double room = (vertical ? bounds.Height : bounds.Width) / scale - 16;
        int fit = Math.Max(1, (int)((room - 2 * Pad + Gap) / ((vertical ? CardHeight : CardWidth) + Gap)));
        var windows = app.Windows.Take(fit).ToList();
        if (windows.Count == 0)
        {
            Hide();
            return;
        }

        EndPeek();
        ClearPictures();
        _root.Children.Clear();
        _root.Background = Brushes.Of(palette.Surface);
        var places = new List<(OpenWindow Window, double X, double Y)>();
        for (int i = 0; i < windows.Count; i++)
        {
            double along = Pad + i * ((vertical ? CardHeight : CardWidth) + Gap);
            double x = vertical ? Pad : along, y = vertical ? along : Pad;
            _root.Children.Add(Card(windows[i], x, y));
            places.Add((windows[i], x, y));
        }
        double width = vertical ? CardWidth + 2 * Pad : places.Count * (CardWidth + Gap) - Gap + 2 * Pad;
        double height = vertical ? places.Count * (CardHeight + Gap) - Gap + 2 * Pad : CardHeight + 2 * Pad;
        int w = (int)Math.Ceiling(width * scale), h = (int)Math.Ceiling(height * scale);
        int left = edge switch
        {
            DockEdge.Left => tip.X,
            DockEdge.Right => tip.X - w,
            _ => tip.X - w / 2,
        };
        int top = edge switch
        {
            DockEdge.Top => tip.Y,
            DockEdge.Bottom => tip.Y - h,
            _ => tip.Y - h / 2,
        };
        left = Math.Clamp(left, bounds.X + 8, Math.Max(bounds.X + 8, bounds.X + bounds.Width - 8 - w));
        top = Math.Clamp(top, bounds.Y + 8, Math.Max(bounds.Y + 8, bounds.Y + bounds.Height - 8 - h));
        Rect = new RectInt32(left, top, w, h);
        _window.AppWindow.MoveAndResize(Rect);
        if (!Shown) _window.AppWindow.Show(false);
        Shown = true;
        App = app;
        Handles = windows.Select(window => window.Handle).ToArray();

        // The pictures, over the cards' boxes. A minimized window has no picture to give: its card says so.
        foreach (var (window, x, y) in places)
        {
            if (window.Minimized) continue;
            if (Thumbnail.Of(window.Handle, _hwnd) is not { } picture) continue;
            picture.Fit(new Win32.RECT
            {
                Left = (int)Math.Round((x + Inner) * scale),
                Top = (int)Math.Round((y + ThumbTop) * scale),
                Right = (int)Math.Round((x + Inner + ThumbWidth) * scale),
                Bottom = (int)Math.Round((y + ThumbTop + ThumbHeight) * scale),
            });
            _thumbnails.Add(picture);
        }
    }

    public void Hide()
    {
        EndPeek();
        ClearPictures();
        if (!Shown) return;
        Shown = false;
        HasPointer = false;
        App = null;
        Handles = [];
        _window.AppWindow.Hide();
    }

    public void Close()
    {
        Hide();
        try
        {
            _window.Close();
        }
        catch (Exception e)
        {
            Log.Warn($"preview window didn't close: {e.Message}");
        }
    }

    private void ClearPictures()
    {
        foreach (var picture in _thumbnails) picture.Dispose();
        _thumbnails.Clear();
    }

    private Border Card(OpenWindow window, double x, double y)
    {
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(window.Title) ? " " : window.Title,
            FontSize = 12,
            Foreground = Brushes.Of(_palette.Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Width = ThumbWidth - CloseSize - 4,
            Height = TitleHeight,
            Padding = new Thickness(2, 3, 0, 0),
        };
        Canvas.SetLeft(title, Inner);
        Canvas.SetTop(title, TitleTop);

        var cross = new Border
        {
            Width = CloseSize,
            Height = CloseSize,
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Of(0x00000000),
            Child = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily(DockHub.Core.Design.Glyphs.FontFamily),
                FontSize = 9,
                Foreground = Brushes.Of(_palette.TextDim),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Canvas.SetLeft(cross, CardWidth - Inner - CloseSize);
        Canvas.SetTop(cross, TitleTop);
        cross.PointerEntered += (_, _) => cross.Background = Brushes.Of(_palette.Bad);
        cross.PointerExited += (_, _) => cross.Background = Brushes.Of(0x00000000);
        cross.Tapped += (_, e) =>
        {
            e.Handled = true;
            EndPeek();
            WindowTracker.Close(window.Handle);
            Used?.Invoke(window.Handle, true);
        };

        var empty = new TextBlock
        {
            Text = window.Minimized ? Strings.Minimized : "",
            FontSize = 12,
            Foreground = Brushes.Of(_palette.TextFaint),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new Border
        {
            Width = ThumbWidth,
            Height = ThumbHeight,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Of(_palette.Track),
            Child = empty,
        };
        Canvas.SetLeft(box, Inner);
        Canvas.SetTop(box, ThumbTop);

        var canvas = new Canvas { Width = CardWidth, Height = CardHeight };
        canvas.Children.Add(box);
        canvas.Children.Add(title);
        canvas.Children.Add(cross);
        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Of(window.Active ? _palette.Highlight : 0x00000000),
            Child = canvas,
        };
        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);
        card.PointerEntered += (_, _) =>
        {
            card.Background = Brushes.Of(_palette.Track);
            if (!window.Minimized) LaterPeek(window.Handle);
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = Brushes.Of(window.Active ? _palette.Highlight : 0x00000000);
            EndPeek();
        };
        card.Tapped += (_, _) =>
        {
            EndPeek();
            WindowTracker.Activate(window.Handle);
            Used?.Invoke(window.Handle, false);
        };
        return card;
    }

    // ---------------------------------------------------------------- Aero Peek

    private void LaterPeek(nint window)
    {
        if (!PeekEnabled) return;
        if (_peekTimer is null)
        {
            _peekTimer = _window.DispatcherQueue.CreateTimer();
            _peekTimer.Interval = TimeSpan.FromMilliseconds(450);
            _peekTimer.IsRepeating = false;
            _peekTimer.Tick += (_, _) =>
            {
                if (!Shown || !HasPointer || _peekNext == 0) return;
                if (Thumbnail.Peek(_peekNext, _hwnd)) _peeking = _peekNext;
            };
        }
        _peekNext = window;
        _peekTimer.Stop();
        _peekTimer.Start();
    }

    /// <summary>Measurement: peeks at the first card's window at once.</summary>
    public bool PeekFirst()
    {
        if (!Shown || Handles.Count == 0 || !Thumbnail.Peek(Handles[0], _hwnd)) return false;
        _peeking = Handles[0];
        return true;
    }

    private void EndPeek()
    {
        _peekTimer?.Stop();
        _peekNext = 0;
        if (_peeking == 0) return;
        _peeking = 0;
        Thumbnail.Peek(null, _hwnd);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            // The whole window is client area, and a click doesn't take focus from the app the user works in.
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE:
                return Win32.MA_NOACTIVATE;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
