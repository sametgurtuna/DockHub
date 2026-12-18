using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using DockHub.Core.Motion;
using DockHub.Platform;
using DockHub.UI.Design;
using DockHub.UI.Glass;
using DockHub.UI.Motion;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DockHub.Notch;

/// <summary>
/// 1.x's media notch: a pill at the top center of a display that shows what plays (any player that reports to
/// Windows' media controls). Collapsed it is a cover and level bars; resting the pointer on it shows the title; a click
/// opens the cover, the progress and the controls. A new song opens the title for a moment; a paused player keeps the
/// notch for half a minute. Off by default, as in 1.x.
/// <para>
/// The window is as large as the expanded pill and see-through around it; a window region the size of the pill makes
/// only the pill take the pointer. The pill is a rounded rectangle whose size follows springs; the three views are laid
/// out once at their own sizes and fade in as the pill reaches theirs, so a frame costs no layout of text. The level
/// bars move on the compositor, so the UI thread sleeps while music plays.
/// </para>
/// </summary>
internal sealed class NotchWindow
{
    private const double W = NotchRules.WindowWidth, H = NotchRules.WindowHeight;
    private const uint BlackPill = 0xFF0E0F12, GreenAccent = 0xFF63E68A;
    private static readonly double[] BarPeriods = [0.62, 0.48, 0.71];
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppHost _host;
    private readonly MediaSessions _sessions;
    private readonly Window _window = new();
    private readonly Canvas _root = new() { Background = Brushes.Of(0x00000000) };
    private readonly Canvas _scaled = new();
    private readonly Border _shape = new();
    private readonly Canvas _views = new();
    private readonly RectangleGeometry _viewsClip = new();
    private readonly Canvas _collapsed, _compact, _expanded;
    private readonly nint _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly FrameLoop _loop;
    private readonly DispatcherQueueTimer _hoverTimer, _leaveTimer, _peekTimer, _lingerTimer, _clockTimer;
    private readonly NotchPresence _presence = new();

    private readonly List<Border> _covers = [];
    private readonly List<FontIcon> _coverGlyphs = [];
    private readonly List<Rectangle> _bars = [];
    private readonly TextBlock _compactTitle, _compactArtist, _title, _artist, _app, _elapsed, _length;
    private readonly Rectangle _track, _fill;
    private readonly Border _previous, _play, _next;
    private readonly FontIcon _playGlyph;

    private Spring _width = new(NotchRules.Hidden.Width), _height = new(NotchRules.Hidden.Height), _radius = new(NotchRules.Hidden.Radius);
    private NotchState _state = NotchState.Hidden;
    private MediaInfo _media = MediaInfo.None;
    private MediaInfo? _simulated;
    private string _coverKey = "";
    private byte[]? _coverBytes;
    private uint? _coverColor;
    private bool _shown, _pointerIn, _peeking, _barsMoving, _closed;
    private float _barsStill = 0.3f;
    private double _scale = 1, _dpi = 1;
    private (int X, int Y, int W, int H) _region = (-1, -1, -1, -1);
    private uint _text = 0xFFFFFFFF, _dim = 0xFFA6ADB7, _faint = 0x40FFFFFF, _accent = GreenAccent;

    public NotchWindow(AppHost host, MediaSessions sessions)
    {
        _host = host;
        _sessions = sessions;
        _window.Content = _root;
        _window.SystemBackdrop = new ClearBackdrop();
        _hwnd = Win32Interop.GetWindowFromWindowId(_window.AppWindow.Id);
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        _window.AppWindow.SetPresenter(presenter);
        _window.AppWindow.IsShownInSwitchers = false;
        _window.AppWindow.Title = "DockHub notch";
        WindowStyles.MakeToolWindow(_hwnd);
        _subclass = WndProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        WindowStyles.MakeFrameless(_hwnd);
        WindowStyles.MakeSeeThrough(_hwnd);
        WindowStyles.SetCorners(_hwnd, rounded: false);
        WindowStyles.HideBorder(_hwnd);
        SetRegion(0, 0, 0, 0);

        var ui = host.Ui;
        _loop = new FrameLoop(Step);
        _hoverTimer = Timer(ui, 90, () => { if (_pointerIn && _state == NotchState.Collapsed) GoTo(NotchState.Compact); });
        _leaveTimer = Timer(ui, 300, () => { if (!_pointerIn && _state is NotchState.Compact or NotchState.Expanded) GoTo(NotchState.Collapsed); });
        _peekTimer = Timer(ui, NotchRules.PeekFor.TotalMilliseconds, () =>
        {
            _peeking = false;
            if (!_pointerIn && _state == NotchState.Compact) GoTo(NotchState.Collapsed);
        });
        _lingerTimer = Timer(ui, 1000, Decide);
        _clockTimer = Timer(ui, 1000, UpdateClock);
        _clockTimer.IsRepeating = true;

        _scaled.Children.Add(_shape);
        _scaled.Children.Add(_views);
        _views.Clip = _viewsClip;
        _root.Children.Add(_scaled);

        // Collapsed: the cover on the left, the bars on the right.
        _collapsed = View(NotchRules.Collapsed);
        Place(_collapsed, Cover(20, 6), 10, 5);
        Place(_collapsed, Bars(), NotchRules.Collapsed.Width - 26, 9);

        // Compact: the cover, the title and the artist, the bars.
        _compact = View(NotchRules.Compact);
        Place(_compact, Cover(34, 9), 10, 8);
        _compactTitle = Text(13, bold: true, width: NotchRules.Compact.Width - 56 - 36);
        _compactArtist = Text(12, bold: false, width: NotchRules.Compact.Width - 56 - 36);
        Place(_compact, _compactTitle, 56, 7);
        Place(_compact, _compactArtist, 56, 25);
        Place(_compact, Bars(), NotchRules.Compact.Width - 28, 19);

        // Expanded: a larger cover, the words, the progress and the controls.
        _expanded = View(NotchRules.Expanded);
        var e = NotchRules.Expanded;
        Place(_expanded, Cover(64, 12), 18, 14);
        double textLeft = 96, textWidth = e.Width - textLeft - 18;
        _title = Text(15, bold: true, width: textWidth);
        _artist = Text(13, bold: false, width: textWidth);
        _app = Text(11, bold: false, width: textWidth);
        Place(_expanded, _title, textLeft, 18);
        Place(_expanded, _artist, textLeft, 40);
        Place(_expanded, _app, textLeft, 60);
        _track = new Rectangle { Width = e.Width - 36, Height = 4, RadiusX = 2, RadiusY = 2 };
        _fill = new Rectangle { Width = 0, Height = 4, RadiusX = 2, RadiusY = 2 };
        Place(_expanded, _track, 18, 92);
        Place(_expanded, _fill, 18, 92);
        _elapsed = Text(11, bold: false, width: 80);
        _length = Text(11, bold: false, width: 80);
        _length.TextAlignment = TextAlignment.Right;
        Place(_expanded, _elapsed, 18, 100);
        Place(_expanded, _length, e.Width - 18 - 80, 100);
        double middle = e.Width / 2, row = 120;
        _previous = Button("\uE892", 16, () => _ = _sessions.PreviousAsync());
        (_play, _playGlyph) = PlayButton();
        _next = Button("\uE893", 16, () => _ = _sessions.NextAsync());
        Place(_expanded, _previous, middle - 64 - 18, row);
        Place(_expanded, _play, middle - 20, row - 2);
        Place(_expanded, _next, middle + 64 - 18, row);

        foreach (var view in new[] { _collapsed, _compact, _expanded })
        {
            view.Opacity = 0;
            view.Visibility = Visibility.Collapsed;
            _views.Children.Add(view);
        }

        _root.PointerEntered += (_, _) => OnPointer(true);
        _root.PointerExited += (_, _) => OnPointer(false);
        _root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPressed), false);

        _sessions.Changed += OnSessionsChanged;
        _host.Dock.FullscreenChanged += Decide;
        _host.Dock.PaletteChanged += Recolor;
        _host.Dock.DisplaysChanged += Place;
        Recolor();
        Place();
        Update(_sessions.Current);
    }

    private void OnSessionsChanged()
    {
        if (_simulated is null) Update(_sessions.Current);
    }

    public NotchState State => _state;
    public bool Shown => _shown;

    /// <summary>Where the window is, in physical pixels (measurement).</summary>
    public RectInt32 Rect { get; private set; }

    /// <summary>The pill now, in physical pixels on the screen (measurement).</summary>
    public RectInt32 PillRect => new(Rect.X + _region.X, Rect.Y + _region.Y, Math.Max(0, _region.W), Math.Max(0, _region.H));

    public bool HasCover => _coverBytes is not null && _covers.Count > 0 && _covers[0].Background is ImageBrush;
    public uint PillColor { get; private set; } = BlackPill;

    /// <summary>Shows made-up media instead of what plays (measurement); null goes back to the real player.</summary>
    public void Simulate(MediaInfo? media)
    {
        _simulated = media;
        Update(media ?? _sessions.Current);
    }

    /// <summary>Opens a view as the pointer would (measurement).</summary>
    public void ShowView(NotchState state)
    {
        if (_state != NotchState.Hidden) GoTo(state);
    }

    // ---------------------------------------------------------------- What plays

    public void Update(MediaInfo media)
    {
        if (_closed) return;
        var now = DateTimeOffset.Now;
        _media = media;
        _presence.Update(media, now);
        _compactTitle.Text = _title.Text = media.Title;
        _compactArtist.Text = _artist.Text = media.Artist;
        _app.Text = media.AppName;
        _playGlyph.Glyph = media.Playing ? "\uE769" : "\uE768";
        _play.Opacity = media.CanPlayPause ? 1 : 0.4;
        _previous.Opacity = media.CanPrevious ? 1 : 0.4;
        _next.Opacity = media.CanNext ? 1 : 0.4;
        UpdateClock();
        if (media.TrackKey != _coverKey || (media.Cover is not null && !ReferenceEquals(media.Cover, _coverBytes)))
        {
            _coverKey = media.TrackKey;
            _ = LoadCoverAsync(media.Cover, media.TrackKey);
        }
        bool shows = Shows(now);
        if (_presence.NewTrack && shows && _state is NotchState.Hidden or NotchState.Collapsed)
        {
            _peeking = true;
            _peekTimer.Stop();
            _peekTimer.Start();
            GoTo(NotchState.Compact);
        }
        Decide();
        UpdateMovement();
    }

    private bool Shows(DateTimeOffset now) => _simulated is not null
        ? _simulated.HasSession && !_host.Dock.FullscreenApp
        : _presence.Shows(_media, now, _host.Dock.FullscreenApp);

    /// <summary>Out or in, as the player and a full-screen app say; a paused player is looked at again when its time is up.</summary>
    private void Decide()
    {
        if (_closed) return;
        var now = DateTimeOffset.Now;
        if (!Shows(now)) GoTo(NotchState.Hidden);
        else if (_state == NotchState.Hidden) GoTo(_peeking ? NotchState.Compact : NotchState.Collapsed);
        _lingerTimer.Stop();
        if (_simulated is null && _presence.GoesIn(_media, now) is { } left && left > TimeSpan.Zero)
        {
            _lingerTimer.Interval = left + TimeSpan.FromMilliseconds(100);
            _lingerTimer.Start();
        }
    }

    private void UpdateClock()
    {
        var now = DateTimeOffset.Now;
        _fill.Width = Math.Round(_track.Width * Math.Clamp(_media.Progress(now), 0, 1));
        _elapsed.Text = _media.Duration > TimeSpan.Zero ? MediaInfo.Clock(_media.PositionNow(now)) : "";
        _length.Text = _media.Duration > TimeSpan.Zero ? MediaInfo.Clock(_media.Duration) : "";
    }

    // ---------------------------------------------------------------- Views and motion

    private void GoTo(NotchState state)
    {
        if (_closed) return;
        if (state != _state)
        {
            _state = state;
            var size = NotchRules.SizeOf(state);
            _width.Target = size.Width;
            _height.Target = size.Height;
            _radius.Target = size.Radius;
            if (state != NotchState.Hidden) EnsureShown();
            if (_host.Dock.MotionOff)
            {
                _width.Snap();
                _height.Snap();
                _radius.Snap();
            }
        }
        if (state == NotchState.Expanded && _media.Playing) _clockTimer.Start();
        else _clockTimer.Stop();
        if (state == NotchState.Expanded) UpdateClock();
        UpdateMovement();
        if (!_loop.Running)
        {
            if (Step(0)) _loop.Start();
        }
    }

    private bool Step(double dt)
    {
        var spec = _host.Dock.MotionReduced ? SpringSpec.Smooth : SpringSpec.Lively;
        bool moving = _width.Step(spec, dt, 0.05) | _height.Step(spec, dt, 0.05) | _radius.Step(spec, dt, 0.05);
        Apply();
        if (!moving && _state == NotchState.Hidden) HideWindow();
        return moving;
    }

    private void Apply()
    {
        double w = Math.Max(0, _width.Value), h = Math.Max(0, _height.Value);
        double r = Math.Clamp(_radius.Value, 0, h / 2);
        double left = (W - w) / 2;
        _shape.Width = w;
        _shape.Height = h;
        _shape.CornerRadius = new CornerRadius(0, 0, r, r);
        Canvas.SetLeft(_shape, left);
        _viewsClip.Rect = new Windows.Foundation.Rect(left, 0, w, h);
        Fade(_collapsed, NotchState.Collapsed, w, h);
        Fade(_compact, NotchState.Compact, w, h);
        Fade(_expanded, NotchState.Expanded, w, h);
        double f = _scale * _dpi;
        SetRegion((int)Math.Floor(left * f), 0, (int)Math.Ceiling(w * f), (int)Math.Ceiling(h * f));
    }

    /// <summary>The view of the state being reached shows as the pill gets near its size; the others go at once.</summary>
    private void Fade(Canvas view, NotchState state, double w, double h)
    {
        double opacity = 0;
        if (state == _state)
        {
            var size = NotchRules.SizeOf(state);
            double near = Math.Clamp(1 - Math.Abs(w - size.Width) / (0.3 * size.Width), 0, 1)
                * Math.Clamp(1 - Math.Abs(h - size.Height) / (0.4 * size.Height), 0, 1);
            opacity = Math.Round(near * near, 3);
        }
        if (Math.Abs(view.Opacity - opacity) > 0.001) view.Opacity = opacity;
        var visibility = opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (view.Visibility != visibility) view.Visibility = visibility;
        view.IsHitTestVisible = opacity > 0.6;
    }

    private void UpdateMovement()
    {
        bool moving = _shown && _media.Playing && !_host.Dock.MotionReduced && _state is NotchState.Collapsed or NotchState.Compact;
        // Still bars stand half up while something plays (reduced motion), low when paused.
        float still = _media.Playing ? 0.6f : 0.3f;
        if (moving == _barsMoving && (moving || still == _barsStill)) return;
        _barsMoving = moving;
        _barsStill = still;
        for (int i = 0; i < _bars.Count; i++)
        {
            var visual = ElementCompositionPreview.GetElementVisual(_bars[i]);
            if (moving)
            {
                var c = visual.Compositor;
                var swing = c.CreateVector3KeyFrameAnimation();
                double period = BarPeriods[i % BarPeriods.Length];
                swing.InsertKeyFrame(0f, new Vector3(1, 0.3f, 1));
                swing.InsertKeyFrame(0.35f, new Vector3(1, 1f, 1));
                swing.InsertKeyFrame(0.6f, new Vector3(1, 0.45f, 1));
                swing.InsertKeyFrame(0.8f, new Vector3(1, 0.85f, 1));
                swing.InsertKeyFrame(1f, new Vector3(1, 0.3f, 1));
                swing.Duration = TimeSpan.FromSeconds(period * 2);
                swing.IterationBehavior = AnimationIterationBehavior.Forever;
                visual.StartAnimation("Scale", swing);
            }
            else
            {
                visual.StopAnimation("Scale");
                visual.Scale = new Vector3(1, still, 1);
            }
        }
    }

    // ---------------------------------------------------------------- Pointer

    private void OnPointer(bool inside)
    {
        _pointerIn = inside;
        if (inside)
        {
            _leaveTimer.Stop();
            if (_state == NotchState.Collapsed) _hoverTimer.Start();
        }
        else
        {
            _hoverTimer.Stop();
            if (_peeking && _state == NotchState.Compact) return;
            _leaveTimer.Interval = TimeSpan.FromMilliseconds(_state == NotchState.Expanded ? 500 : 250);
            _leaveTimer.Start();
        }
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_state == NotchState.Hidden) return;
        _peeking = false;
        GoTo(_state == NotchState.Expanded ? NotchState.Compact : NotchState.Expanded);
    }

    // ---------------------------------------------------------------- Window

    private void EnsureShown()
    {
        if (_shown) return;
        Place();
        _window.AppWindow.Show(false);
        _shown = true;
        UpdateMovement();
    }

    private void HideWindow()
    {
        if (!_shown) return;
        _shown = false;
        _window.AppWindow.Hide();
        UpdateMovement();
    }

    /// <summary>Top center of the notch's display (1.x's "mediaNotchDisplay", else the dock's), at its scale.</summary>
    public void Place()
    {
        if (_closed) return;
        var device = _host.Shared.MediaNotchDisplay ?? _host.Dock.DisplayDevice;
        if (Displays.Find(device) is not { } display) return;
        _scale = NotchRules.Scale(_host.Shared.MediaNotchSize);
        _scaled.RenderTransform = new ScaleTransform { ScaleX = _scale, ScaleY = _scale };
        var b = display.Bounds;
        for (int pass = 0; pass < 2; pass++)
        {
            _dpi = Win32.GetDpiForWindow(_hwnd) is var dpi and > 0 ? dpi / 96.0 : 1;
            int width = (int)Math.Ceiling(W * _scale * _dpi), height = (int)Math.Ceiling(H * _scale * _dpi);
            Rect = new RectInt32(b.Left + (b.Width - width) / 2, b.Top, width, height);
            _window.AppWindow.MoveAndResize(Rect);
            // Moving onto a display with another scale changes the window's DPI: sized again for it.
            if (Win32.GetDpiForWindow(_hwnd) is var after and > 0 && Math.Abs(after / 96.0 - _dpi) < 0.01) break;
        }
        _region = (-1, -1, -1, -1);
        Apply();
    }

    /// <summary>Colors from the style setting: the cover's, black, or the dock's theme.</summary>
    public void Recolor()
    {
        var palette = _host.Dock.Palette;
        uint pill = BlackPill, accent = GreenAccent;
        (_text, _dim, _faint) = (0xFFFFFFFF, 0xFFA6ADB7, 0x40FFFFFF);
        switch (_host.Shared.MediaNotchStyle)
        {
            case NotchStyle.Theme:
                pill = palette.Surface | 0xFF000000;
                accent = palette.Accent;
                (_text, _dim, _faint) = (palette.Text, palette.TextDim, palette.TextFaint);
                break;
            case NotchStyle.CoverColor when _coverColor is { } color:
                pill = CoverColors.Background(color);
                accent = CoverColors.Accent(color);
                break;
        }
        _accent = accent;
        PillColor = pill;
        _shape.Background = Brushes.Of(pill);
        foreach (var t in new[] { _compactTitle, _title }) t.Foreground = Brushes.Of(_text);
        foreach (var t in new[] { _compactArtist, _artist, _elapsed, _length }) t.Foreground = Brushes.Of(_dim);
        _app.Foreground = Brushes.Of(_faint | 0x60000000);
        _track.Fill = Brushes.Of(_faint);
        _fill.Fill = Brushes.Of(_accent);
        foreach (var bar in _bars) bar.Fill = Brushes.Of(_accent);
        foreach (var glyph in _coverGlyphs) glyph.Foreground = Brushes.Of(_dim);
        foreach (var button in new[] { _previous, _next }) ((FontIcon)button.Child).Foreground = Brushes.Of(_text);
        _play.Background = Brushes.Of(_text);
        _playGlyph.Foreground = Brushes.Of(pill);
        foreach (var cover in _covers)
            if (cover.Background is not ImageBrush) cover.Background = Brushes.Of(_faint);
    }

    /// <summary>Above the top bar, which sits on the same edge and is topmost too: the notch is drawn over it.</summary>
    public void BringToFront() =>
        Win32.SetWindowPos(_hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _loop.Stop();
        foreach (var timer in new[] { _hoverTimer, _leaveTimer, _peekTimer, _lingerTimer, _clockTimer }) timer.Stop();
        _sessions.Changed -= OnSessionsChanged;
        _host.Dock.FullscreenChanged -= Decide;
        _host.Dock.PaletteChanged -= Recolor;
        _host.Dock.DisplaysChanged -= Place;
        try
        {
            _window.Close();
        }
        catch (Exception)
        {
            // Closing as the app ends.
        }
    }

    private void SetRegion(int x, int y, int w, int h)
    {
        if (_region == (x, y, w, h)) return;
        _region = (x, y, w, h);
        nint region = w > 0 && h > 0 ? Win32.CreateRectRgn(x, y, x + w, y + h) : Win32.CreateRectRgn(0, 0, 0, 0);
        if (Win32.SetWindowRgn(_hwnd, region, true) == 0) Win32.DeleteObject(region);
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        switch (msg)
        {
            case Win32.WM_NCCALCSIZE when wParam != 0:
                return 0;
            case Win32.WM_MOUSEACTIVATE:
                return Win32.MA_NOACTIVATE;
            case Win32.WM_ERASEBKGND:
                if (WindowStyles.EraseTransparent(hwnd, wParam)) return 1;
                break;
        }
        return Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    // ---------------------------------------------------------------- Cover

    private async Task LoadCoverAsync(byte[]? bytes, string key)
    {
        ImageBrush? brush = null;
        uint? color = null;
        if (bytes is not null)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var image = new BitmapImage { DecodePixelWidth = 128 };
                await image.SetSourceAsync(stream);
                brush = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    new BitmapTransform { ScaledWidth = 24, ScaledHeight = 24, InterpolationMode = BitmapInterpolationMode.Fant },
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                color = CoverColors.Dominant(pixels.DetachPixelData());
            }
            catch (Exception e)
            {
                Log.Warn("notch cover: " + e.Message);
            }
        }
        if (key != _coverKey || _closed) return;
        _coverBytes = brush is null ? null : bytes;
        _coverColor = color;
        foreach (var cover in _covers) cover.Background = (Brush?)brush ?? Brushes.Of(_faint);
        foreach (var glyph in _coverGlyphs) glyph.Visibility = brush is null ? Visibility.Visible : Visibility.Collapsed;
        Recolor();
    }

    // ---------------------------------------------------------------- Parts

    private static DispatcherQueueTimer Timer(DispatcherQueue ui, double ms, Action tick)
    {
        var timer = ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    private static Canvas View(PillSize size)
    {
        var view = new Canvas { Width = size.Width, Height = size.Height };
        Canvas.SetLeft(view, (W - size.Width) / 2);
        return view;
    }

    private static void Place(Canvas parent, FrameworkElement child, double x, double y)
    {
        Canvas.SetLeft(child, x);
        Canvas.SetTop(child, y);
        parent.Children.Add(child);
    }

    private Border Cover(double size, double radius)
    {
        var glyph = new FontIcon { Glyph = "\uE8D6", FontFamily = Glyphs, FontSize = Math.Round(size * 0.45) };
        var cover = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Child = glyph,
        };
        _covers.Add(cover);
        _coverGlyphs.Add(glyph);
        return cover;
    }

    private StackPanel Bars()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2.5, Height = 12 };
        for (int i = 0; i < 3; i++)
        {
            var bar = new Rectangle { Width = 3, Height = 12, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Bottom };
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            visual.CenterPoint = new Vector3(1.5f, 12, 0);
            visual.Scale = new Vector3(1, 0.3f, 1);
            _bars.Add(bar);
            panel.Children.Add(bar);
        }
        return panel;
    }

    private static TextBlock Text(double size, bool bold, double width) => new()
    {
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Width = width,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
    };

    private Border Button(string glyph, double size, Action action)
    {
        var button = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Brushes.Of(0x00FFFFFF),
            Child = new FontIcon { Glyph = glyph, FontFamily = Glyphs, FontSize = size },
        };
        Hook(button, action, 0x00FFFFFF, 0x22FFFFFF);
        return button;
    }

    private (Border, FontIcon) PlayButton()
    {
        var glyph = new FontIcon { Glyph = "\uE768", FontFamily = Glyphs, FontSize = 18 };
        var button = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Child = glyph };
        Hook(button, () => _ = _sessions.PlayPauseAsync(), null, null);
        return (button, glyph);
    }

    private static void Hook(Border button, Action action, uint? rest, uint? hover)
    {
        if (rest is { } r && hover is { } h)
        {
            button.PointerEntered += (_, _) => button.Background = Brushes.Of(h);
            button.PointerExited += (_, _) => button.Background = Brushes.Of(r);
        }
        button.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            action();
        };
    }
}
