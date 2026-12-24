using DockHub.Core.Design;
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
using Microsoft.UI.Xaml.Controls.Primitives;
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
/// opens the cover, the progress (click or drag it to move in the song), the controls, the player's volume and the
/// lyrics; with several players, the player's name opens a list to choose one. A new song opens the title for a moment;
/// a paused player keeps the notch for half a minute. Off by default, as in 1.x.
/// <para>
/// The window is as large as the expanded pill and see-through around it; a window region the size of the pill makes
/// only the pill take the pointer. The pill is a rounded rectangle whose size follows springs; the three views are laid
/// out once at their own sizes and fade in as the pill reaches theirs, so a frame costs no layout of text. The level
/// bars move on the compositor, so the UI thread sleeps while music plays.
/// </para>
/// </summary>
internal sealed partial class NotchWindow
{
    private const double W = NotchRules.WindowWidth, H = NotchRules.WindowHeight;
    private static readonly double[] BarPeriods = [0.62, 0.48, 0.71];
    private static readonly FontFamily IconFont = Kit.IconFont;
    private readonly Kit _kit = new(NotchPalette.For(NotchStyle.Black, Palette.Dark, null, null));
    private const double VolumeTop = 164, VolumeSliderLeft = 54;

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
    private readonly DispatcherQueueTimer _hoverTimer, _leaveTimer, _peekTimer, _lingerTimer, _clockTimer, _lyricsTimer;
    private readonly NotchPresence _presence = new();

    private readonly List<Border> _covers = [];
    private readonly List<FontIcon> _coverGlyphs = [];
    private readonly List<Rectangle> _bars = [];
    private readonly TextBlock _compactTitle, _compactArtist, _title, _artist, _app, _elapsed, _length;
    private readonly Rectangle _track, _fill;
    private readonly Border _previous, _play, _next;
    private readonly FontIcon _playGlyph;

    // The player's name (a list when several play), the place to seek, the volume row and the lyrics.
    private readonly Border _player;
    private readonly FontIcon _playerChevron;
    private readonly Canvas _seekArea;
    private readonly Border _mute;
    private readonly FontIcon _muteGlyph;
    private readonly Rectangle _volumeTrack, _volumeFill;
    private readonly Ellipse _volumeKnob;
    private readonly TextBlock _volumePercent;
    private readonly FrameworkElement _volumeRow;
    private readonly Canvas _lyricsHost;
    private readonly StackPanel _lyricsLines = new();
    private readonly Vector3Transition _lyricsSlide = new() { Duration = TimeSpan.FromMilliseconds(320) };

    // A notice (a device, the charger, the battery, the wheel's volume): the compact size for a moment, over the music.
    private sealed record Activity(string Glyph, string Title, string Detail, double? Level, NotchAction? Action = null);
    private static readonly TimeSpan ActivityFor = TimeSpan.FromSeconds(1.8);
    /// <summary>A message with a button stays long enough to reach it.</summary>
    private static readonly TimeSpan MessageFor = TimeSpan.FromSeconds(8);
    private const double ActivityTrackWidth = 72;
    private readonly Canvas _activityView;
    private readonly FontIcon _activityIcon;
    private readonly TextBlock _activityTitle, _activityDetail;
    private readonly Rectangle _activityTrack, _activityFill;
    private readonly Border _activityButton;
    private readonly TextBlock _activityButtonText;
    private readonly DispatcherQueueTimer _activityTimer;
    private Activity? _activity;
    private DeviceNoticeSource? _devices;
    private DesktopWatch? _desktop;

    private Spring _width = new(NotchRules.Hidden.Width), _height = new(NotchRules.Hidden.Height), _radius = new(NotchRules.Hidden.Radius);
    private NotchState _state = NotchState.Hidden;
    private MediaInfo _media = MediaInfo.None;
    private MediaInfo? _simulated;
    private string _coverKey = "";
    private byte[]? _coverBytes;
    private uint? _coverColor;
    private bool _shown, _pointerIn, _peeking, _barsMoving, _closed, _menuOpen, _seeking, _volumeDragging, _volumeMuted;
    private float? _volume;
    private Lyrics _lyrics = Lyrics.None;
    private string _lyricsKey = "";
    private int _lyricsIndex = int.MinValue;
    private double _lyricsScroll;
    private CancellationTokenSource? _lyricsSearch;
    private LyricsSource? _lyricsSource;
    private float _barsStill = 0.3f;
    private double _scale = 1, _dpi = 1;
    private (int X, int Y, int W, int H) _region = (-1, -1, -1, -1);
    private uint _text = 0xFFFFFFFF, _dim = 0xFFA6ADB7, _faint = 0x40FFFFFF, _accent = NotchPalette.Green;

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
        _window.AppWindow.HideFromSwitchers();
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
        _hoverTimer = Timer(ui, 90, () => { if (_pointerIn && _activity is null && _state == NotchState.Collapsed) GoTo(NotchState.Compact); });
        _leaveTimer = Timer(ui, 300, () => { if (!_pointerIn && !_menuOpen && !_volumeDragging && !_seeking && _state is NotchState.Compact or NotchState.Expanded) GoTo(NotchState.Collapsed); });
        _peekTimer = Timer(ui, NotchRules.PeekFor.TotalMilliseconds, () =>
        {
            _peeking = false;
            if (!_pointerIn && _state == NotchState.Compact) GoTo(NotchState.Collapsed);
        });
        _lingerTimer = Timer(ui, 1000, Decide);
        _clockTimer = Timer(ui, 1000, UpdateClock);
        _clockTimer.IsRepeating = true;
        _lyricsTimer = Timer(ui, 120, () => FollowLyrics(animate: true));
        _lyricsTimer.IsRepeating = true;
        _activityTimer = Timer(ui, ActivityFor.TotalMilliseconds, EndActivity);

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

        // Expanded: a larger cover, the words, the progress, the controls, the volume and the lyrics below.
        _expanded = View(NotchRules.ExpandedWithLyrics);
        var e = NotchRules.Expanded;
        Place(_expanded, Cover(64, 12), 18, 14);
        double textLeft = 96, textWidth = e.Width - textLeft - 18;
        _title = Text(15, bold: true, width: textWidth);
        _artist = Text(13, bold: false, width: textWidth);
        _app = Text(11, bold: false, width: textWidth);
        _app.Width = double.NaN;
        _app.MaxWidth = textWidth - 20;
        _playerChevron = new FontIcon { Glyph = Glyphs.Down, FontFamily = IconFont, FontSize = 9, Visibility = Visibility.Collapsed };
        _player = new Border
        {
            Background = Brushes.Of(0x00000000),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { _app, _playerChevron } },
        };
        // With several players the name opens the list; with one it is just its name.
        _player.PointerReleased += (_, args) =>
        {
            if (_playerChevron.Visibility != Visibility.Visible) return;
            args.Handled = true;
            OpenPlayerMenu();
        };
        Place(_expanded, _title, textLeft, 18);
        Place(_expanded, _artist, textLeft, 40);
        Place(_expanded, _player, textLeft, 60);
        _track = new Rectangle { Width = e.Width - 36, Height = 4, RadiusX = 2, RadiusY = 2 };
        _fill = new Rectangle { Width = 0, Height = 4, RadiusX = 2, RadiusY = 2 };
        Place(_expanded, _track, 18, 92);
        Place(_expanded, _fill, 18, 92);
        // A taller strip over the bar takes the pointer: a click or a drag moves in the song.
        _seekArea = new Canvas { Width = e.Width - 36, Height = 18, Background = Brushes.Of(0x00000000) };
        Place(_expanded, _seekArea, 18, 85);
        HookSeek();
        _elapsed = Text(11, bold: false, width: 80);
        _length = Text(11, bold: false, width: 80);
        _length.TextAlignment = TextAlignment.Right;
        Place(_expanded, _elapsed, 18, 100);
        Place(_expanded, _length, e.Width - 18 - 80, 100);
        double middle = e.Width / 2, row = 120;
        _previous = Button(Glyphs.Previous, 16, () => _ = _sessions.PreviousAsync());
        (_play, _playGlyph) = PlayButton();
        _next = Button(Glyphs.Next, 16, () => _ = _sessions.NextAsync());
        Place(_expanded, _previous, middle - 64 - 18, row);
        Place(_expanded, _play, middle - 20, row - 2);
        Place(_expanded, _next, middle + 64 - 18, row);

        // The player's volume (the system's when it has no audio of its own): mute, a slider, the percent.
        (_mute, _muteGlyph) = MuteButton();
        Place(_expanded, _mute, 18, VolumeTop);
        double sliderWidth = e.Width - VolumeSliderLeft - 18 - 44;
        _volumeTrack = new Rectangle { Width = sliderWidth, Height = 4, RadiusX = 2, RadiusY = 2 };
        _volumeFill = new Rectangle { Width = 0, Height = 4, RadiusX = 2, RadiusY = 2 };
        _volumeKnob = new Ellipse { Width = 12, Height = 12 };
        var slider = new Canvas { Width = sliderWidth, Height = 28, Background = Brushes.Of(0x00000000) };
        Canvas.SetTop(_volumeTrack, 12);
        Canvas.SetTop(_volumeFill, 12);
        Canvas.SetTop(_volumeKnob, 8);
        slider.Children.Add(_volumeTrack);
        slider.Children.Add(_volumeFill);
        slider.Children.Add(_volumeKnob);
        HookVolumeSlider(slider, sliderWidth);
        _volumeRow = slider;
        Place(_expanded, slider, VolumeSliderLeft, VolumeTop);
        _volumePercent = Text(11, bold: false, width: 40);
        _volumePercent.TextAlignment = TextAlignment.Right;
        Place(_expanded, _volumePercent, e.Width - 18 - 40, VolumeTop + 6);

        // Lyrics: three lines under the volume, the one being sung in the middle; they slide on the compositor.
        double lyricsWidth = e.Width - 36, lyricsHeight = NotchRules.LyricLineHeight * NotchRules.LyricRows;
        _lyricsLines.Width = lyricsWidth;
        _lyricsHost = new Canvas
        {
            Width = lyricsWidth,
            Height = lyricsHeight,
            Background = Brushes.Of(0x00000000),
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, lyricsWidth, lyricsHeight) },
            Visibility = Visibility.Collapsed,
            Children = { _lyricsLines },
        };
        _lyricsHost.PointerWheelChanged += OnLyricsWheel;
        _lyricsHost.PointerReleased += (_, args) => args.Handled = true;
        Place(_expanded, _lyricsHost, 18, NotchRules.Expanded.Height - 4);

        // A notice: its icon, a title and a detail, and a level (a battery's, the volume's) on the right.
        _activityView = View(NotchRules.Compact);
        var c = NotchRules.Compact;
        _activityIcon = new FontIcon { Glyph = DeviceGlyphs.Other, FontFamily = IconFont, FontSize = 18, Width = 28 };
        Place(_activityView, _activityIcon, 14, 16);
        _activityTitle = Text(12.5, bold: true, width: c.Width - 52 - 16);
        _activityDetail = Text(11, bold: false, width: c.Width - 52 - 16);
        Place(_activityView, _activityTitle, 52, 8);
        Place(_activityView, _activityDetail, 52, 26);
        _activityTrack = new Rectangle { Width = ActivityTrackWidth, Height = 4, RadiusX = 2, RadiusY = 2 };
        _activityFill = new Rectangle { Width = 0, Height = 4, RadiusX = 2, RadiusY = 2 };
        Place(_activityView, _activityTrack, c.Width - 18 - ActivityTrackWidth, 23);
        Place(_activityView, _activityFill, c.Width - 18 - ActivityTrackWidth, 23);

        // What a message offers to do, on the right.
        _activityButtonText = _kit.Text("", 11.5, strong: true);
        _activityButtonText.HorizontalAlignment = HorizontalAlignment.Center;
        _activityButtonText.VerticalAlignment = VerticalAlignment.Center;
        _activityButton = new Border { Height = 26, CornerRadius = new CornerRadius(13), Child = _activityButtonText, Visibility = Visibility.Collapsed };
        _activityButton.PointerReleased += (_, args) =>
        {
            args.Handled = true;
            var action = _activity?.Action;
            EndActivity();
            action?.Run();
        };
        Place(_activityView, _activityButton, 0, 12);

        foreach (var view in new[] { _collapsed, _compact, _expanded, _activityView })
        {
            view.Opacity = 0;
            view.Visibility = Visibility.Collapsed;
            _views.Children.Add(view);
        }

        _root.PointerEntered += (_, _) => OnPointer(true);
        _root.PointerExited += (_, _) => OnPointer(false);
        _root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPressed), false);
        _root.PointerWheelChanged += OnWheel;

        _sessions.Changed += OnSessionsChanged;
        _host.Dock.FullscreenChanged += Decide;
        _host.Dock.PaletteChanged += Recolor;
        _host.Dock.DisplaysChanged += Place;
        Recolor();
        Place();
        OnNoticeSettingsChanged();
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

    /// <summary>The cover's color now (the side indicator takes its colors from it, as in 1.x).</summary>
    public uint? CoverColor => _coverColor;

    public bool HasCover => _coverBytes is not null && _covers.Count > 0 && _covers[0].Background is ImageBrush;
    public uint PillColor { get; private set; } = NotchPalette.BlackPill;

    /// <summary>The notch's accent now (the measurement reads it).</summary>
    public uint Accent => _accent;

    /// <summary>Shows made-up media instead of what plays (measurement); null goes back to the real player.</summary>
    public void Simulate(MediaInfo? media)
    {
        _simulated = media;
        Update(media ?? _sessions.Current);
    }

    /// <summary>Gives made-up media made-up lyrics and players (measurement).</summary>
    public void SimulateExtras(Lyrics lyrics, int players)
    {
        _simulatedPlayers = players;
        UpdatePlayers();
        SetLyrics(Lyrics.Key(_media.Artist, _media.Title, _media.Duration), lyrics);
    }

    /// <summary>The lyric line lit now (-1 before the first), and how many there are (measurement).</summary>
    public (int Index, int Count, bool Shown) LyricsState => (_lyricsIndex, _lyrics.Lines.Count, LyricsShown && _lyricsHost.Visibility == Visibility.Visible);

    /// <summary>What the volume row shows (measurement).</summary>
    public string VolumeText => _volume is null ? "no output" : $"{Math.Round(_volume.Value * 100)}%{(_volumeMuted ? " muted" : "")}";

    public bool PlayerListShown => _playerChevron.Visibility == Visibility.Visible;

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
        _playGlyph.Glyph = media.Playing ? Glyphs.Pause : Glyphs.Play;
        _play.Opacity = media.CanPlayPause ? 1 : 0.4;
        _previous.Opacity = media.CanPrevious ? 1 : 0.4;
        _next.Opacity = media.CanNext ? 1 : 0.4;
        UpdateClock();
        if (media.TrackKey != _coverKey || (media.Cover is not null && !ReferenceEquals(media.Cover, _coverBytes)))
        {
            _coverKey = media.TrackKey;
            _ = LoadCoverAsync(media.Cover, media.TrackKey);
        }
        if (_state == NotchState.Expanded) LoadLyrics();
        UpdateLyricsTimer();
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

    /// <summary>A notice shows (never over a full-screen app); the music as the player, full screen and the desktop rule say.</summary>
    private bool Shows(DateTimeOffset now) => _activity is not null ? !_host.Dock.FullscreenApp : MediaShows(now);

    private bool MediaShows(DateTimeOffset now) => (_desktop?.DesktopInFront ?? true) && (_simulated is not null
        ? _simulated.HasSession && !_host.Dock.FullscreenApp
        : _presence.Shows(_media, now, _host.Dock.FullscreenApp));

    /// <summary>Out or in, as the player and a full-screen app say; a paused player is looked at again when its time is up.</summary>
    private void Decide()
    {
        if (_closed) return;
        var now = DateTimeOffset.Now;
        TendLive(now);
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
        // The bar follows the pointer while it moves in the song.
        if (_seeking) return;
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
            if (state == NotchState.Expanded)
            {
                // Before the size is chosen: another song's lyrics go at once, so the pill doesn't grow for them.
                LoadLyrics();
                ReadVolume();
                UpdatePlayers();
            }
            if (state != NotchState.Hidden) EnsureShown();
            Retarget();
        }
        if (state == NotchState.Expanded && _media.Playing) _clockTimer.Start();
        else _clockTimer.Stop();
        if (state == NotchState.Expanded) UpdateClock();
        UpdateMovement();
        UpdateLyricsTimer();
        if (!_loop.Running)
        {
            if (Step(0)) _loop.Start();
        }
    }

    /// <summary>The size of a view now: the expanded one is taller while it has lyrics, and a notice is compact.</summary>
    private PillSize SizeFor(NotchState state) => _activity is not null && state != NotchState.Hidden
        ? ActivitySize
        : NotchRules.SizeOf(state, LyricsShown);

    private PillSize ActivitySize => _activity?.Action is null ? NotchRules.Compact : NotchRules.Message;

    /// <summary>The springs head for the current view's size (again, when the lyrics come or go).</summary>
    private void Retarget()
    {
        var size = SizeFor(_state);
        _width.Target = size.Width;
        _height.Target = size.Height;
        _radius.Target = size.Radius;
        if (_host.Dock.MotionOff)
        {
            _width.Snap();
            _height.Snap();
            _radius.Snap();
        }
        if (!_loop.Running && Step(0)) _loop.Start();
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
        bool music = _activity is null;
        Fade(_collapsed, music && _state == NotchState.Collapsed, SizeFor(NotchState.Collapsed), w, h);
        Fade(_compact, music && _state == NotchState.Compact, SizeFor(NotchState.Compact), w, h);
        Fade(_expanded, music && _state == NotchState.Expanded, SizeFor(NotchState.Expanded), w, h);
        Fade(_activityView, !music && _state != NotchState.Hidden, ActivitySize, w, h);
        double f = _scale * _dpi;
        SetRegion((int)Math.Floor(left * f), 0, (int)Math.Ceiling(w * f), (int)Math.Ceiling(h * f));
    }

    /// <summary>The view being reached shows as the pill gets near its size; the others go at once.</summary>
    private static void Fade(Canvas view, bool current, PillSize size, double w, double h)
    {
        double opacity = 0;
        if (current)
        {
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
        bool moving = _shown && _activity is null && _media.Playing && !_host.Dock.MotionReduced && _state is NotchState.Collapsed or NotchState.Compact;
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

    // ---------------------------------------------------------------- Moving in the song

    private void HookSeek()
    {
        _seekArea.PointerPressed += (_, e) =>
        {
            if (_media.Duration <= TimeSpan.Zero) return;
            _seeking = _seekArea.CapturePointer(e.Pointer);
            ShowSeek(e.GetCurrentPoint(_seekArea).Position.X);
            e.Handled = true;
        };
        _seekArea.PointerMoved += (_, e) =>
        {
            if (_seeking) ShowSeek(e.GetCurrentPoint(_seekArea).Position.X);
        };
        _seekArea.PointerReleased += (_, e) =>
        {
            if (!_seeking) return;
            e.Handled = true;
            double f = Math.Clamp(e.GetCurrentPoint(_seekArea).Position.X / _seekArea.Width, 0, 1);
            _seekArea.ReleasePointerCapture(e.Pointer);
            _seeking = false;
            _ = _sessions.SeekAsync(_media.Duration * f);
        };
        _seekArea.PointerCaptureLost += (_, _) =>
        {
            if (!_seeking) return;
            _seeking = false;
            UpdateClock();
        };
    }

    private void ShowSeek(double x)
    {
        double f = Math.Clamp(x / _seekArea.Width, 0, 1);
        _fill.Width = Math.Round(_track.Width * f);
        _elapsed.Text = MediaInfo.Clock(_media.Duration * f);
    }

    // ---------------------------------------------------------------- Volume

    private (Border, FontIcon) MuteButton()
    {
        var glyph = new FontIcon { Glyph = "\uE995", FontFamily = IconFont, FontSize = 13 };
        var button = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Brushes.Of(0x00FFFFFF), Child = glyph };
        Hook(button, () =>
        {
            if (_volume is null) return;
            AppVolume.ToggleMute(_media.AppId);
            ReadVolume();
        }, 0x00FFFFFF, 0x22FFFFFF);
        return (button, glyph);
    }

    private void HookVolumeSlider(Canvas slider, double width)
    {
        void SetFrom(double x)
        {
            float level = (float)Math.Clamp(x / width, 0, 1);
            if (_volume is { } old && Math.Abs(old - level) < 0.005f && !_volumeMuted) return;
            var (set, _) = AppVolume.Set(_media.AppId, _ => level);
            _volume = set;
            if (level > 0) _volumeMuted = false;
            RenderVolume();
        }
        slider.PointerPressed += (_, e) =>
        {
            if (_volume is null) return;
            _volumeDragging = slider.CapturePointer(e.Pointer);
            SetFrom(e.GetCurrentPoint(slider).Position.X);
            e.Handled = true;
        };
        slider.PointerMoved += (_, e) =>
        {
            if (_volumeDragging) SetFrom(e.GetCurrentPoint(slider).Position.X);
        };
        slider.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            if (!_volumeDragging) return;
            slider.ReleasePointerCapture(e.Pointer);
            _volumeDragging = false;
        };
        slider.PointerCaptureLost += (_, _) => _volumeDragging = false;
    }

    /// <summary>The player's level (or the system's), read when the controls open and after a change.</summary>
    private void ReadVolume()
    {
        var (level, muted, _) = AppVolume.Read(_media.AppId);
        _volume = level;
        _volumeMuted = muted;
        RenderVolume();
    }

    private void RenderVolume()
    {
        double width = _volumeTrack.Width;
        float level = _volume ?? 0;
        double x = level * width;
        _volumeFill.Width = Math.Max(0, x);
        _volumeFill.Opacity = _volumeMuted ? 0.35 : 1;
        Canvas.SetLeft(_volumeKnob, Math.Clamp(x - 6, 0, width - 12));
        _volumeKnob.Visibility = _volume is null ? Visibility.Collapsed : Visibility.Visible;
        _muteGlyph.Glyph = MediaPlayers.VolumeGlyph(level, _volumeMuted || _volume is null);
        _volumePercent.Text = _volume is null ? "" : _volumeMuted ? Strings.Muted : Strings.Percent((int)Math.Round(level * 100));
        // Without an output the row stays, faint, so the pill keeps its shape.
        double opacity = _volume is null ? 0.4 : 1;
        _mute.Opacity = _volumeRow.Opacity = opacity;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_state == NotchState.Hidden) return;
        e.Handled = true;
        Wheel(e.GetCurrentPoint(_root).Properties.MouseWheelDelta);
    }

    /// <summary>
    /// The wheel changes the player's volume (the system's when it has none), 4% a notch, as in 1.x: on the open
    /// controls the row follows, elsewhere on the pill the level shows as a notice, whatever the notices setting says.
    /// </summary>
    public void Wheel(int delta)
    {
        if (delta == 0 || _closed) return;
        string appId = _media.HasSession ? _media.AppId : "";
        var (set, app) = AppVolume.Set(appId, v => v + Math.Sign(delta) * 0.04f);
        if (set is not { } level) return;
        if (_state == NotchState.Expanded && _activity is null)
        {
            _volume = level;
            if (delta > 0) _volumeMuted = false;
            RenderVolume();
            return;
        }
        string title = app && _media.AppName.Length > 0 ? _media.AppName : Strings.Volume;
        ShowActivity(new Activity(MediaPlayers.VolumeGlyph(level, muted: false), title, Strings.Percent((int)Math.Round(level * 100)), level), force: true);
    }

    // ---------------------------------------------------------------- Players

    /// <summary>The name opens a list only when Windows knows more than one player.</summary>
    private void UpdatePlayers()
    {
        int count = _simulated is not null ? _simulatedPlayers : _sessions.Players().Count;
        _playerChevron.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private int _simulatedPlayers;

    private void OpenPlayerMenu()
    {
        var players = _sessions.Players();
        if (players.Count < 2) return;
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        foreach (var player in players)
        {
            string id = player.Id;
            var item = new ToggleMenuFlyoutItem
            {
                Text = player.Playing ? $"{player.Name}  ·  {Strings.Playing}" : player.Name,
                IsChecked = player.Current,
            };
            item.Click += (_, _) => _sessions.Choose(id);
            menu.Items.Add(item);
        }
        // A menu needs a window that can be active; the notch is one only while the menu is open.
        _menuOpen = true;
        WindowStyles.SetActivatable(_hwnd, true);
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            WindowStyles.SetActivatable(_hwnd, false);
            if (!_pointerIn)
            {
                _leaveTimer.Interval = TimeSpan.FromMilliseconds(500);
                _leaveTimer.Start();
            }
        };
        menu.ShowAt(_player, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }

    // ---------------------------------------------------------------- Lyrics

    private bool LyricsShown => !_lyrics.IsEmpty && !_host.Shared.NotchLyricsOff;

    /// <summary>
    /// When the controls open, and when the song changes while they are open: the song's lyrics, asked for once
    /// (LRCLIB, then the cache). Nothing is asked with the setting off, or for made-up media (measurement).
    /// </summary>
    private async void LoadLyrics()
    {
        if (_host.Shared.NotchLyricsOff || !_media.HasSession || _media.Title.Length == 0)
        {
            if (_lyricsKey.Length > 0 || !_lyrics.IsEmpty) SetLyrics("", Lyrics.None);
            return;
        }
        string key = Lyrics.Key(_media.Artist, _media.Title, _media.Duration);
        if (key == _lyricsKey) return;
        SetLyrics(key, Lyrics.None);
        if (_simulated is not null) return;
        _lyricsSearch?.Cancel();
        var search = _lyricsSearch = new CancellationTokenSource();
        _lyricsSource ??= new LyricsSource(_host.Store.Paths.Cache);
        try
        {
            var lyrics = await _lyricsSource.GetAsync(_media.Artist, _media.Title, _media.Album, _media.Duration, search.Token);
            if (!search.IsCancellationRequested && key == _lyricsKey && !_closed) SetLyrics(key, lyrics);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SetLyrics(string key, Lyrics lyrics)
    {
        bool wasShown = LyricsShown;
        _lyricsKey = key;
        _lyrics = lyrics;
        _lyricsIndex = int.MinValue;
        _lyricsScroll = 0;
        _lyricsLines.Children.Clear();
        foreach (var line in lyrics.Lines)
        {
            var text = Text(12.5, bold: false, width: _lyricsLines.Width);
            text.Text = line.Text.Length == 0 ? "\u266A" : line.Text;
            text.Height = NotchRules.LyricLineHeight;
            text.TextAlignment = TextAlignment.Center;
            text.Foreground = Brushes.Of(_dim);
            _lyricsLines.Children.Add(text);
        }
        _lyricsHost.Visibility = LyricsShown ? Visibility.Visible : Visibility.Collapsed;
        FollowLyrics(animate: false);
        UpdateLyricsTimer();
        // The pill grows or shrinks to make room.
        if (wasShown != LyricsShown && _state == NotchState.Expanded) Retarget();
    }

    /// <summary>Timed lyrics follow the song while the controls are open and it plays; otherwise nothing runs.</summary>
    private void UpdateLyricsTimer()
    {
        bool run = LyricsShown && _lyrics.Synced && _shown && _state == NotchState.Expanded && _media.Playing && !_closed;
        if (run && !_lyricsTimer.IsRunning) _lyricsTimer.Start();
        else if (!run && _lyricsTimer.IsRunning) _lyricsTimer.Stop();
    }

    /// <summary>Lights the line being sung and slides it to the middle row.</summary>
    private void FollowLyrics(bool animate)
    {
        if (_lyrics.IsEmpty) return;
        if (!_lyrics.Synced)
        {
            Slide(-_lyricsScroll, animate);
            return;
        }
        int index = _lyrics.IndexAt(_media.PositionNow(DateTimeOffset.Now) + NotchRules.LyricsLead);
        if (index == _lyricsIndex) return;
        _lyricsIndex = index;
        for (int i = 0; i < _lyricsLines.Children.Count; i++)
        {
            if (_lyricsLines.Children[i] is not TextBlock line) continue;
            bool current = i == index;
            line.Foreground = Brushes.Of(current ? _text : _dim);
            line.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            line.Opacity = current ? 1 : Math.Abs(i - index) == 1 ? 0.75 : 0.45;
        }
        Slide(NotchRules.LyricsOffset(index), animate);
    }

    private void Slide(double offset, bool animate)
    {
        _lyricsLines.TranslationTransition = animate && !_host.Dock.MotionOff ? _lyricsSlide : null;
        _lyricsLines.Translation = new Vector3(0, (float)offset, 0);
    }

    /// <summary>Plain lyrics (without times) scroll a line a notch of the wheel.</summary>
    private void OnLyricsWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_lyrics.IsEmpty || _lyrics.Synced) return;
        e.Handled = true;
        int delta = e.GetCurrentPoint(_lyricsHost).Properties.MouseWheelDelta;
        double max = Math.Max(0, (_lyrics.Lines.Count - NotchRules.LyricRows) * NotchRules.LyricLineHeight);
        _lyricsScroll = Math.Clamp(_lyricsScroll - Math.Sign(delta) * NotchRules.LyricLineHeight, 0, max);
        FollowLyrics(animate: true);
    }

    /// <summary>The lyrics setting changed: they go at once, or are asked for when the controls are open.</summary>
    public void OnLyricsSettingChanged()
    {
        if (_host.Shared.NotchLyricsOff)
        {
            _lyricsSearch?.Cancel();
            SetLyrics("", Lyrics.None);
        }
        else if (_state == NotchState.Expanded)
        {
            LoadLyrics();
        }
    }

    // ---------------------------------------------------------------- Notices

    /// <summary>
    /// Shows a notice for a moment. Notices are off with their setting unless <paramref name="force"/> (the wheel on the
    /// notch itself), never over a full-screen app, and wait while the hand is busy on the open controls.
    /// </summary>
    private void ShowActivity(Activity activity, bool force = false, bool lasting = false, TimeSpan? time = null)
    {
        if (_closed || _host.Dock.FullscreenApp) return;
        if (!force && (_host.Shared.MediaNotchNoActivities || _menuOpen || _volumeDragging || _seeking)) return;
        _activity = activity;
        _lasting = lasting;
        _activityIcon.Glyph = activity.Glyph;
        _activityTitle.Text = activity.Title;
        _activityDetail.Text = activity.Detail;
        bool detail = activity.Detail.Length > 0, level = activity.Level is not null;
        _activityDetail.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(_activityTitle, detail ? 8 : 16);
        var size = ActivitySize;
        _activityView.Width = size.Width;
        Canvas.SetLeft(_activityView, (W - size.Width) / 2);
        double button = 0;
        if (activity.Action is { } action)
        {
            _activityButtonText.Text = action.Label;
            button = Math.Clamp(Math.Ceiling(action.Label.Length * 6.4) + 24, 56, 148);
            _activityButton.Width = button;
            Canvas.SetLeft(_activityButton, size.Width - 14 - button);
        }
        _activityButton.Visibility = button > 0 ? Visibility.Visible : Visibility.Collapsed;
        double textWidth = size.Width - 52 - 18 - (level ? ActivityTrackWidth + 12 : 0) - (button > 0 ? button + 6 : 0);
        _activityTitle.Width = _activityDetail.Width = textWidth;
        _activityTrack.Visibility = _activityFill.Visibility = level ? Visibility.Visible : Visibility.Collapsed;
        _activityFill.Width = Math.Round(ActivityTrackWidth * Math.Clamp(activity.Level ?? 0, 0, 1));
        _activityTimer.Stop();
        _activityTimer.Interval = time ?? (activity.Action is null ? ActivityFor : MessageFor);
        if (!lasting) _activityTimer.Start();
        _hoverTimer.Stop();
        if (_state == NotchState.Hidden) GoTo(NotchState.Collapsed);
        else Retarget();
        UpdateMovement();
    }

    /// <summary>Back to the music (the pointer on the pill keeps it open), or in when nothing plays.</summary>
    private void EndActivity()
    {
        _activityTimer.Stop();
        if (_activity is null) return;
        _activity = null;
        _lasting = false;
        if (_state == NotchState.Collapsed && _pointerIn) GoTo(NotchState.Compact);
        Retarget();
        UpdateMovement();
        Decide();
    }

    private void OnDeviceNotice(DeviceNotice notice)
    {
        string title = notice.Kind switch
        {
            NoticeKind.Connected => Strings.Connected,
            NoticeKind.Disconnected => Strings.Disconnected,
            NoticeKind.Output => Strings.OutputDevice,
            NoticeKind.Charging => Strings.Charging,
            NoticeKind.OnBattery => Strings.OnBattery,
            NoticeKind.BatteryLow => Strings.BatteryLow,
            NoticeKind.SaverOn => Strings.BatterySaverOn,
            _ => Strings.BatterySaverOff,
        };
        string detail = notice.Kind is NoticeKind.Connected or NoticeKind.Disconnected or NoticeKind.Output
            ? notice.Name
            : notice.Percent is not { } percent ? ""
            : notice.Left is { } left ? $"{Strings.Percent(percent)} · {Strings.TimeLeft(left)}"
            : Strings.Percent(percent);
        // Focus mode: it waits, and is listed when focus ends.
        if (_host.FocusIfStarted is { HoldsNotifications: true } focus)
        {
            focus.Hold(detail.Length > 0 ? $"{title}: {detail}" : title);
            return;
        }
        ShowActivity(new Activity(notice.Glyph, title, detail, notice.Percent / 100.0));
    }

    /// <summary>Device notices run while their setting is on; the desktop rule's hook only while it is on.</summary>
    public void OnNoticeSettingsChanged()
    {
        if (_closed) return;
        bool notices = !_host.Shared.MediaNotchNoActivities;
        if (notices && _devices is null)
        {
            _devices = new DeviceNoticeSource(action => _host.Ui.TryEnqueue(() => action()))
            {
                UsbName = Strings.UsbDevice,
                BluetoothName = Strings.BluetoothDevice,
            };
            _devices.Notice += OnDeviceNotice;
            try
            {
                _devices.Start();
            }
            catch (Exception e)
            {
                Log.Error("device notices", e);
            }
        }
        else if (!notices && _devices is not null)
        {
            _devices.Notice -= OnDeviceNotice;
            _devices.Stop();
            _devices = null;
            EndActivity();
        }
        bool desktopOnly = _host.Shared.MediaNotchDesktopOnly;
        if (desktopOnly && _desktop is null) _desktop = new DesktopWatch(Decide);
        else if (!desktopOnly && _desktop is not null)
        {
            _desktop.Dispose();
            _desktop = null;
        }
        Decide();
    }

    /// <summary>A message for a moment (a widget's notification when Windows won't show it), even with notices off.</summary>
    public void ShowMessage(string glyph, string title, string detail, NotchAction? action = null) => ShowActivity(new Activity(glyph, title, detail, null, action), force: true);

    /// <summary>Presses the message's button (measurement).</summary>
    public string? PressAction()
    {
        if (_activity?.Action is not { } action) return null;
        EndActivity();
        action.Run();
        return action.Label;
    }

    /// <summary>A device notice as if a device made it (measurement: the CI machine plugs nothing in).</summary>
    public void SimulateNotice(DeviceNotice notice) => OnDeviceNotice(notice);

    /// <summary>The notice shown now, if any (measurement).</summary>
    public string? ActivityText => _activity is null ? null : _activity.Detail.Length > 0 ? $"{_activity.Title}: {_activity.Detail}" : _activity.Title;

    /// <summary>What the device notices watch (measurement).</summary>
    public string NoticesState => _devices?.Describe() ?? "off";

    /// <summary>Whether the desktop rule lets the music show now (measurement).</summary>
    public bool DesktopInFront => _desktop?.DesktopInFront ?? true;

    // ---------------------------------------------------------------- Pointer

    private void OnPointer(bool inside)
    {
        _pointerIn = inside;
        if (inside)
        {
            _leaveTimer.Stop();
            // A message with a button waits while the pointer is on it.
            if (_activity?.Action is not null) _activityTimer.Stop();
            if (_state == NotchState.Collapsed && _activity is null) _hoverTimer.Start();
        }
        else
        {
            _hoverTimer.Stop();
            if (_activity?.Action is not null)
            {
                _activityTimer.Interval = ActivityFor;
                _activityTimer.Start();
            }
            if (_peeking && _state == NotchState.Compact) return;
            _leaveTimer.Interval = TimeSpan.FromMilliseconds(_state == NotchState.Expanded ? 500 : 250);
            _leaveTimer.Start();
        }
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_state == NotchState.Hidden) return;
        // A click on a notice puts it away.
        if (_activity is not null)
        {
            if (_lasting) _putAway = _host.WebWidgets.Live?.Request.Id;
            EndActivity();
            return;
        }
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
        var palette = NotchPalette.For(_host.Shared.MediaNotchStyle, _host.Dock.Palette, _coverColor, Accents.Parse(_host.Shared.ThemeAccent));
        _kit.Palette = palette;
        (_text, _dim, _faint, _accent) = (palette.Text, palette.TextDim, palette.TextFaint, palette.Accent);
        uint pill = palette.Surface;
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
        _playerChevron.Foreground = Brushes.Of(_dim);
        _muteGlyph.Foreground = Brushes.Of(_text);
        _volumeTrack.Fill = Brushes.Of(_faint);
        _volumeFill.Fill = Brushes.Of(_accent);
        _volumeKnob.Fill = Brushes.Of(_text);
        _volumePercent.Foreground = Brushes.Of(_dim);
        foreach (var line in _lyricsLines.Children.OfType<TextBlock>()) line.Foreground = Brushes.Of(_dim);
        _activityIcon.Foreground = Brushes.Of(_text);
        _activityTitle.Foreground = Brushes.Of(_text);
        _activityDetail.Foreground = Brushes.Of(_dim);
        _activityTrack.Fill = Brushes.Of(_faint);
        _activityFill.Fill = Brushes.Of(_accent);
        _activityButton.Background = Brushes.Of(_text);
        _activityButtonText.Foreground = Brushes.Of(pill | 0xFF000000);
        _lyricsIndex = int.MinValue;
        FollowLyrics(animate: false);
    }

    /// <summary>Above the top bar, which sits on the same edge and is topmost too: the notch is drawn over it.</summary>
    public void BringToFront() =>
        Win32.SetWindowPos(_hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _loop.Stop();
        _liveTimer?.Stop();
        foreach (var timer in new[] { _hoverTimer, _leaveTimer, _peekTimer, _lingerTimer, _clockTimer, _lyricsTimer, _activityTimer }) timer.Stop();
        if (_devices is not null)
        {
            _devices.Notice -= OnDeviceNotice;
            _devices.Stop();
            _devices = null;
        }
        _desktop?.Dispose();
        _desktop = null;
        _lyricsSearch?.Cancel();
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
        var glyph = new FontIcon { Glyph = Glyphs.Music, FontFamily = IconFont, FontSize = Math.Round(size * 0.45) };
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

    private TextBlock Text(double size, bool bold, double width)
    {
        var text = _kit.Text("", size, strong: bold);
        text.Width = width;
        return text;
    }

    private Border Button(string glyph, double size, Action action)
    {
        var button = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Brushes.Of(0x00FFFFFF),
            Child = new FontIcon { Glyph = glyph, FontFamily = IconFont, FontSize = size },
        };
        Hook(button, action, 0x00FFFFFF, 0x22FFFFFF);
        return button;
    }

    private (Border, FontIcon) PlayButton()
    {
        var glyph = new FontIcon { Glyph = Glyphs.Play, FontFamily = IconFont, FontSize = 18 };
        var button = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Child = glyph };
        Hook(button, () => _ = _sessions.PlayPauseAsync(), null, null);
        return (button, glyph);
    }

    /// <summary>A notch button: lit under the pointer in the notch's own highlight (rest is its color without), used on release.</summary>
    private void Hook(Border button, Action action, uint? rest, uint? hover)
    {
        if (rest is { } r && hover is not null) _kit.Hover(button, null, () => r);
        button.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            action();
        };
    }
}
