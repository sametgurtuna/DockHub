using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Native;
using NAudio.Wave;

namespace CustomDock.Widgets;

public sealed class PetSettings : ObservableObject
{
    private string _kind = "cat";
    private string _color = "ginger";
    private string _name = "";
    private bool _walks = true;
    private bool _sound;

    /// <summary>"cat" or "dog".</summary>
    public string Kind { get => _kind; set => Set(ref _kind, value == "dog" ? "dog" : "cat"); }

    public string Color { get => _color; set => Set(ref _color, PetSprite.Palettes.ContainsKey(value ?? "") ? value! : "ginger"); }

    public string Name { get => _name; set => Set(ref _name, (value ?? "").Trim()); }

    /// <summary>Now and then the pet takes a walk along the dock (never with reduced motion).</summary>
    public bool Walks { get => _walks; set => Set(ref _walks, value); }

    /// <summary>A little sound when you pet it.</summary>
    public bool Sound { get => _sound; set => Set(ref _sound, value); }

    public string DisplayName => Name.Length > 0 ? Name : Kind == "dog" ? L.T("Your dog") : L.T("Your cat");

    public static IReadOnlyList<Choice<string>> Kinds { get; } = new[] { new Choice<string>("cat", "Cat"), new Choice<string>("dog", "Dog") };

    public static IReadOnlyList<Choice<string>> Colors { get; } = new[]
    {
        new Choice<string>("ginger", "Ginger"), new Choice<string>("gray", "Gray"), new Choice<string>("black", "Black"),
        new Choice<string>("cream", "Cream"), new Choice<string>("brown", "Brown"),
    };
}

public sealed class PetData
{
    public DateOnly Day { get; set; }
    public int PetsToday { get; set; }
    public int PetsTotal { get; set; }
}

/// <summary>An original pixel cat or dog drawn cell by cell: two walking frames and a blink.</summary>
public sealed class PetSprite : FrameworkElement
{
    public const int Columns = 16, Rows = 11;

    // . empty, B body, D darker body, E eye, P pink, W light belly.
    private static readonly string[] CatStand =
    {
        "..........D...D.",
        "..........DD.DD.",
        "..........DBBBD.",
        "D.........BEBEB.",
        "D.........BBPBB.",
        ".D...BBBBBBBBBD.",
        ".DBBBBBBBBBBBD..",
        "..BBBBWWWBBBB...",
        "..BBBBWWWBBBB...",
        "..BB.BB...BB.BB.",
        "..DD.DD...DD.DD.",
    };

    private static readonly string[] CatStep =
    {
        "..........D...D.",
        "..........DD.DD.",
        "..........DBBBD.",
        ".D........BEBEB.",
        "D.........BBPBB.",
        "D....BBBBBBBBBD.",
        ".DBBBBBBBBBBBD..",
        "..BBBBWWWBBBB...",
        "..BBBBWWWBBBB...",
        "...BB.BB.BB.BB..",
        "...DD.DD.DD.DD..",
    };

    private static readonly string[] DogStand =
    {
        "..........BBB...",
        ".........BBBBB..",
        "D.......DBEBBB..",
        "D.......DBBBBBD.",
        ".D......DBBBBBBD",
        ".DBBBBBBBBBBBBP.",
        "..BBBBBBBBBBBB..",
        "..BBBWWWWBBBB...",
        "..BBBBBBBBBBB...",
        "..BB.BB...BB.BB.",
        "..DD.DD...DD.DD.",
    };

    private static readonly string[] DogStep =
    {
        "..........BBB...",
        ".........BBBBB..",
        ".D......DBEBBB..",
        "D.......DBBBBBD.",
        "D.......DBBBBBBD",
        ".DBBBBBBBBBBBBP.",
        "..BBBBBBBBBBBB..",
        "..BBBWWWWBBBB...",
        "..BBBBBBBBBBB...",
        "...BB.BB.BB.BB..",
        "...DD.DD.DD.DD..",
    };

    private static readonly string[] CatSit =
    {
        "..........D...D.",
        "..........DD.DD.",
        "..........DBBBD.",
        "..........BEBEB.",
        "..........BBPBB.",
        "........BBBBBBD.",
        ".......BBBBWWB..",
        "......BBBBBWWB..",
        "..DD..BBBBBWWB..",
        "...DDDBBBBBBBB..",
        "......DD.DD.DD..",
    };

    private static readonly string[] DogSit =
    {
        "..........BBB...",
        ".........BBBBB..",
        "........DBEBBB..",
        "........DBBBBBD.",
        "........DBBBBBBD",
        "........BBBBBBP.",
        ".......BBBBWWB..",
        "......BBBBBWWB..",
        "..D...BBBBBWWB..",
        "...DDDBBBBBBBB..",
        "......DD.DD.DD..",
    };

    /// <summary>Body, darker shade, eye.</summary>
    public static readonly Dictionary<string, (Color Body, Color Dark, Color Eye)> Palettes = new()
    {
        ["ginger"] = (Rgb(0xE8, 0x95, 0x4A), Rgb(0xB0, 0x62, 0x24), Rgb(0x2A, 0x22, 0x1C)),
        ["gray"] = (Rgb(0x9A, 0xA3, 0xAD), Rgb(0x63, 0x6B, 0x75), Rgb(0x22, 0x2A, 0x30)),
        ["black"] = (Rgb(0x3A, 0x3A, 0x42), Rgb(0x1E, 0x1E, 0x24), Rgb(0xF2, 0xD0, 0x4A)),
        ["cream"] = (Rgb(0xEB, 0xD9, 0xB4), Rgb(0xC2, 0xA6, 0x78), Rgb(0x2E, 0x26, 0x20)),
        ["brown"] = (Rgb(0x8B, 0x5A, 0x3C), Rgb(0x5E, 0x3A, 0x24), Rgb(0x1E, 0x16, 0x10)),
    };

    private static Color Rgb(byte r, byte g, byte b) => System.Windows.Media.Color.FromRgb(r, g, b);

    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new();

    private static SolidColorBrush Brush(Color color)
    {
        string key = color.ToString();
        if (BrushCache.TryGetValue(key, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        brush.Freeze();
        return BrushCache[key] = brush;
    }

    private string _kind = "cat", _color = "ginger";
    private bool _step, _blink, _faceLeft, _sit;

    public PetSprite()
    {
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        SnapsToDevicePixels = true;
    }

    public string Kind { get => _kind; set { _kind = value; InvalidateVisual(); } }

    public string ColorName { get => _color; set { _color = value; InvalidateVisual(); } }

    public bool Step { get => _step; set { if (_step == value) return; _step = value; InvalidateVisual(); } }

    public bool Blink { get => _blink; set { if (_blink == value) return; _blink = value; InvalidateVisual(); } }

    public bool FaceLeft { get => _faceLeft; set { if (_faceLeft == value) return; _faceLeft = value; InvalidateVisual(); } }

    /// <summary>Sitting (on a dock icon); wins over <see cref="Step"/>.</summary>
    public bool Sit { get => _sit; set { if (_sit == value) return; _sit = value; InvalidateVisual(); } }

    protected override Size MeasureOverride(Size availableSize) => new(Columns * 2, Rows * 2);

    protected override void OnRender(DrawingContext dc)
    {
        var rows = (_kind, _step) switch
        {
            ("dog", _) when _sit => DogSit,
            (_, _) when _sit => CatSit,
            ("dog", false) => DogStand,
            ("dog", true) => DogStep,
            (_, false) => CatStand,
            _ => CatStep,
        };
        var (body, dark, eye) = Palettes.TryGetValue(_color, out var p) ? p : Palettes["ginger"];
        double cell = Math.Floor(Math.Min(ActualWidth / Columns, ActualHeight / Rows) * 2) / 2;
        if (cell <= 0) return;
        double left = Math.Round((ActualWidth - cell * Columns) / 2), top = Math.Round(ActualHeight - cell * Rows);
        for (int y = 0; y < Rows; y++)
        {
            for (int x = 0; x < Columns; x++)
            {
                char c = rows[y][x];
                Color? color = c switch
                {
                    'B' => body,
                    'D' => dark,
                    'E' => _blink ? dark : eye,
                    'P' => Rgb(0xF2, 0x9A, 0xA8),
                    'W' => Rgb(0xF6, 0xEE, 0xE0),
                    _ => null,
                };
                if (color is null) continue;
                int column = _faceLeft ? Columns - 1 - x : x;
                dc.DrawRectangle(Brush(color.Value), null, new Rect(left + column * cell, top + y * cell, cell + 0.5, cell + 0.5));
            }
        }
    }
}

/// <summary>Short synthesized sounds for petting: a "mrrp" for the cat and a soft "boof" for the dog.</summary>
internal static class PetSounds
{
    private const int Rate = 22050;
    private static int s_playing;

    /// <summary>Plays the sound unless one is still playing (quick clicks don't stack sounds).</summary>
    public static void Play(string kind)
    {
        if (Interlocked.Exchange(ref s_playing, 1) == 1) return;
        try
        {
            var samples = kind == "dog" ? Boof() : Mrrp();
            var bytes = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                short value = (short)Math.Clamp(samples[i] * 32767 * 0.35, short.MinValue, short.MaxValue);
                bytes[2 * i] = (byte)value;
                bytes[2 * i + 1] = (byte)(value >> 8);
            }
            var stream = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(Rate, 16, 1));
            var output = new WaveOut { BufferMilliseconds = 80, NumberOfBuffers = 2 };
            output.Init(stream);
            output.PlaybackStopped += (_, _) =>
            {
                output.Dispose();
                stream.Dispose();
                Volatile.Write(ref s_playing, 0);
            };
            output.Play();
        }
        catch (Exception ex)
        {
            Volatile.Write(ref s_playing, 0);
            Log.Debug($"Pet sound: {ex.Message}");
        }
    }

    /// <summary>A rising and falling chirp with a little trill.</summary>
    private static float[] Mrrp()
    {
        int n = (int)(Rate * 0.34);
        var buffer = new float[n];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / n;
            double freq = 520 + 380 * Math.Sin(Math.PI * Math.Min(1, t * 1.3)) + 25 * Math.Sin(2 * Math.PI * 28 * t * 0.34);
            phase += 2 * Math.PI * freq / Rate;
            double envelope = Math.Min(1, t * 14) * Math.Pow(1 - t, 1.6);
            buffer[i] = (float)(envelope * (0.7 * Math.Sin(phase) + 0.2 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3 * phase)));
        }
        return buffer;
    }

    /// <summary>Two soft, low barks.</summary>
    private static float[] Boof()
    {
        int one = (int)(Rate * 0.12), gap = (int)(Rate * 0.07);
        var buffer = new float[one * 2 + gap];
        var random = new Random(7);
        for (int bark = 0; bark < 2; bark++)
        {
            double phase = 0;
            int start = bark * (one + gap);
            for (int i = 0; i < one; i++)
            {
                double t = (double)i / one;
                double freq = (bark == 0 ? 300 : 270) - 110 * t;
                phase += 2 * Math.PI * freq / Rate;
                double envelope = Math.Min(1, t * 25) * Math.Pow(1 - t, 2.2);
                double tone = 0.6 * Math.Sin(phase) + 0.25 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3.01 * phase);
                buffer[start + i] = (float)(envelope * (tone + 0.12 * (random.NextDouble() * 2 - 1)));
            }
        }
        return buffer;
    }
}

/// <summary>The little window the pet walks in, just above (or below) the dock. It never takes the focus.</summary>
internal sealed class PetWalkWindow : Window
{
    public const double Size = 44;
    public readonly PetSprite Sprite = new() { Width = Size, Height = Size * 0.75 };

    public PetWalkWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Size;
        Height = Size;
        Content = new Grid { Background = Brushes.Transparent, Children = { Sprite } };
        Sprite.VerticalAlignment = VerticalAlignment.Bottom;
        SourceInitialized += (_, _) => WindowEffects.MakeToolWindow(new WindowInteropHelper(this).Handle, noActivate: true);
    }

    /// <summary>
    /// Puts the window at a place on the screen, in pixels (the dock's display may have another scale). The size is
    /// left to WPF: on the dock's display it is <paramref name="size"/> pixels, and setting it here as well would be
    /// scaled a second time when the window moves to a display with another scale.
    /// </summary>
    public void MoveTo(double x, double y, int size)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}

/// <summary>A pixel pet on the dock: pet it for a heart; now and then it goes for a walk along the dock.</summary>
public sealed class PetWidget : WidgetBase
{
    public const string Icon = "M5,4 L8,8 H16 L19,4 V11 A7,7 0 0 1 5,11 Z M9.5,11.5 V12.5 M14.5,11.5 V12.5 M11,15 H13 L12,16 Z";

    private readonly PetSprite _sprite = new() { Width = 34, Height = 26, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _hearts = new() { IsHitTestVisible = false, ClipToBounds = false };
    private readonly TextBlock _name = WidgetUi.Text("CaptionText");
    private readonly StackPanel _petLayout;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private readonly DispatcherTimer _life = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Random _random = new();
    private PetSettings _settings = new();
    private PetData _data = new();
    private PetWalkWindow? _walker;
    private DateTime _nextWalk = DateTime.Now.AddMinutes(3);
    private DateTime _nextBlink = DateTime.Now.AddSeconds(4);
    private bool _wagging;

    // The yard: the large desktop card, where the pet strolls, sits and sleeps at night.
    private const double YardPetWidth = 88, YardPetHeight = 66;
    private Canvas? _yard;
    private PetSprite? _yardPet;
    private Canvas? _yardHearts;
    private TextBlock? _yardName;
    private TextBlock? _zzz;
    private readonly DispatcherTimer _stroll = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _yardX = -1, _yardTarget;
    private DateTime _strollLast, _nextStroll = DateTime.Now.AddSeconds(2);
    private double _stepClock;

    public PetWidget()
    {
        Background = Brushes.Transparent;
        _name.HorizontalAlignment = HorizontalAlignment.Center;
        _name.MaxWidth = 70;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        var stage = new Grid { Children = { _sprite, _hearts } };
        _petLayout = new StackPanel { Name = "Layout_pet", VerticalAlignment = VerticalAlignment.Center, Children = { stage, _name } };
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Narrow, L.T("Pet"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _petLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            Pet();
        };
        _life.Tick += (_, _) => Live();
        _stroll.Tick += (_, _) => Stroll();
    }

    protected override void OnAttached()
    {
        if (!IsPreview)
        {
            _settings = GetSettings<PetSettings>();
            _data = JsonStore.LoadData<PetData>(StateKey) ?? new PetData();
            _settings.PropertyChanged += OnSettingsChanged;
        }
        _nextWalk = DateTime.Now.AddMinutes(_random.Next(2, 6));
        _life.Start();
        PauseWhileAway(_life);
        PauseWhileAway(_stroll);
        Apply();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _life.Stop();
        _stroll.Stop();
        EndWalk();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PetSettings.Walks) && !_settings.Walks) EndWalk();
        Apply();
    }

    protected override void OnVariantChanged()
    {
        _name.Visibility = Variant == "named" ? Visibility.Visible : Visibility.Collapsed;
        Apply();
    }

    private void Apply()
    {
        _sprite.Kind = _settings.Kind;
        _sprite.ColorName = _settings.Color;
        if (_walker is not null)
        {
            _walker.Sprite.Kind = _settings.Kind;
            _walker.Sprite.ColorName = _settings.Color;
        }
        _name.Text = _settings.DisplayName;
        if (_yardPet is not null)
        {
            _yardPet.Kind = _settings.Kind;
            _yardPet.ColorName = _settings.Color;
        }
        if (_yardName is not null) _yardName.Text = _settings.DisplayName;
        ToolTip = L.T("{0} · click to pet, double-click for more", _settings.DisplayName);
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    /// <summary>Blinks and, every few minutes, a walk.</summary>
    private void Live()
    {
        var now = DateTime.Now;
        if (now >= _nextBlink)
        {
            _sprite.Blink = true;
            if (_walker is not null) _walker.Sprite.Blink = true;
            bool yardAwake = _yardPet is not null && !Asleep(now);
            if (yardAwake) _yardPet!.Blink = true;
            var open = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            open.Tick += (_, _) =>
            {
                open.Stop();
                _sprite.Blink = false;
                if (_walker is not null) _walker.Sprite.Blink = false;
                if (yardAwake) _yardPet!.Blink = false;
            };
            open.Start();
            _nextBlink = now.AddSeconds(_random.Next(3, 9));
        }
        if (IsLarge) YardLive(now);
        if (now >= _nextWalk)
        {
            _nextWalk = now.AddMinutes(_random.Next(6, 15));
            if (CanWalk) StartWalk();
        }
    }

    private bool CanWalk => PetMath.CanWalk(new PetWalkState(
        IsPreview, !IsPreview && Host.IsDesktop, _settings.Walks, Motion.IsReduced, _walker is not null, _popup.IsOpen,
        IsPreview ? DockEdge.Bottom : Host.Edge, !IsPreview && DockVisibility.IsShown(Host.Window) && Host.Window.IsVisible,
        !IsPreview && Host.IsFullscreenActive, IsVisible));

    private bool MustStopWalk => PetMath.MustStop(DockVisibility.IsShown(Host.Window) && Host.Window.IsVisible, Host.IsFullscreenActive, Motion.IsReduced);

    /// <summary>The dock icons' left and right edges and top, in screen pixels.</summary>
    private List<(double Left, double Right, double Top)> DockIcons()
    {
        var icons = new List<(double, double, double)>();
        var stack = new Stack<DependencyObject>();
        stack.Push(Host.Window);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is AppButton button)
            {
                if (button.IsVisible && button.ActualWidth > 0)
                {
                    var topLeft = button.PointToScreen(new Point(0, 0));
                    var bottomRight = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
                    icons.Add((topLeft.X, bottomRight.X, topLeft.Y));
                }
                continue;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) stack.Push(VisualTreeHelper.GetChild(node, i));
        }
        return icons;
    }

    /// <summary>
    /// The pet hops off the tile, wanders along the dock, sits on an icon for a moment (bottom docks) and comes back.
    /// Everything is worked out in screen pixels, so it walks right on a dock whose display has another scale.
    /// </summary>
    private void StartWalk()
    {
        var dockHandle = new WindowInteropHelper(Host.Window).Handle;
        var source = PresentationSource.FromVisual(this);
        if (dockHandle == IntPtr.Zero || source?.CompositionTarget is null || !NativeMethods.GetWindowRect(dockHandle, out var dockRect)) return;
        double scale = source.CompositionTarget.TransformToDevice.M11;
        int size = (int)Math.Round(PetWalkWindow.Size * scale);
        var tileCenter = PointToScreen(new Point(ActualWidth / 2, 0));
        var tileBottom = PointToScreen(new Point(0, ActualHeight));
        double minX = dockRect.Left + 8 * scale, maxX = dockRect.Right - size - 8 * scale;
        if (maxX - minX < 120 * scale) return;
        bool bottom = Host.Edge == DockEdge.Bottom;
        double walkY = bottom ? dockRect.Top - size + 6 * scale : tileBottom.Y + 2 * scale;
        double home = Math.Clamp(tileCenter.X - size / 2.0, minX, maxX);
        double target = Math.Clamp(home + (_random.Next(2) == 0 ? -1 : 1) * _random.Next(140, 340) * scale, minX, maxX);
        if (Math.Abs(target - home) < 60 * scale) target = Math.Clamp(home + (home - minX > maxX - home ? -200 : 200) * scale, minX, maxX);

        // On a bottom dock it looks for an icon near where it was going and sits on top of it.
        double? sitY = null;
        if (bottom)
        {
            var icons = DockIcons();
            var spot = PetMath.SitSpot(target + size / 2.0, icons.Select(i => (i.Left, i.Right)), minX + size / 2.0, maxX + size / 2.0, 120 * scale);
            if (spot is double center)
            {
                var icon = icons.First(i => Math.Abs((i.Left + i.Right) / 2 - center) < 0.5);
                double top = icon.Top + 2 * scale - size;
                if (Math.Abs(center - (tileCenter.X)) > size)
                {
                    target = center - size / 2.0;
                    sitY = top;
                }
            }
        }

        var walker = new PetWalkWindow { Opacity = 0, Left = -32000, Top = -32000 };
        walker.Sprite.Kind = _settings.Kind;
        walker.Sprite.ColorName = _settings.Color;
        walker.MouseLeftButtonUp += (_, _) => Pet(walker);
        _walker = walker;
        walker.Show();
        walker.MoveTo(home, walkY, size);
        _sprite.Opacity = 0.25;
        walker.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));

        // One clock drives the whole walk: moving, hopping, sitting and waiting, and it checks every frame whether the
        // walk has to end (the dock hid, a full-screen app started).
        var steps = new Queue<(TimeSpan Length, Action<double> Frame)>();
        double speed = 55 * scale;
        double x = home, y = walkY;

        void Move(double to)
        {
            double from = 0;
            steps.Enqueue((TimeSpan.FromSeconds(Math.Abs(to - x) / speed), t =>
            {
                if (t == 0)
                {
                    from = x;
                    walker.Sprite.Sit = false;
                    walker.Sprite.FaceLeft = to < from;
                }
                x = from + (to - from) * t;
                walker.Sprite.Step = t < 1 && (int)(t * Math.Abs(to - from) / (speed * 0.18)) % 2 == 0;
                walker.MoveTo(x, y, size);
            }));
            x = to;
        }

        void Hop(double toY, bool sit)
        {
            double fromY = 0;
            steps.Enqueue((TimeSpan.FromMilliseconds(260), t =>
            {
                if (t == 0) fromY = y;
                y = fromY + (toY - fromY) * t - Math.Sin(Math.PI * t) * 10 * scale;
                if (t >= 1) walker.Sprite.Sit = sit;
                walker.MoveTo(x, y, size);
            }));
        }

        void Wait(TimeSpan time, Action? start = null) => steps.Enqueue((time, t => { if (t == 0) start?.Invoke(); }));

        Move(target);
        if (sitY is double perch)
        {
            Hop(perch, true);
            Wait(TimeSpan.FromSeconds(_random.Next(4, 9)));
            Hop(walkY, false);
        }
        else
        {
            Wait(TimeSpan.FromSeconds(_random.Next(3, 7)));
        }
        Wait(TimeSpan.FromSeconds(2), () => walker.Sprite.FaceLeft = !walker.Sprite.FaceLeft);
        Move(home);

        x = home;
        var clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        var current = steps.Dequeue();
        var started = DateTime.UtcNow;
        current.Frame(0);
        clock.Tick += (_, _) =>
        {
            if (_walker != walker)
            {
                clock.Stop();
                return;
            }
            if (MustStopWalk)
            {
                clock.Stop();
                EndWalk(immediately: true);
                return;
            }
            double t = current.Length <= TimeSpan.Zero ? 1 : Math.Min(1, (DateTime.UtcNow - started) / current.Length);
            current.Frame(t);
            if (t < 1) return;
            if (steps.Count == 0)
            {
                clock.Stop();
                EndWalk();
                return;
            }
            current = steps.Dequeue();
            started = DateTime.UtcNow;
            current.Frame(0);
        };
        walker.Closed += (_, _) => clock.Stop();
        clock.Start();
    }

    private void EndWalk() => EndWalk(immediately: false);

    private void EndWalk(bool immediately)
    {
        var walker = _walker;
        _walker = null;
        _sprite.Opacity = 1;
        if (walker is null) return;
        if (immediately)
        {
            walker.Close();
            return;
        }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) => walker.Close();
        walker.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>A heart, a wag and (if on) a sound.</summary>
    private void Pet(PetWalkWindow? walker = null)
    {
        if (!IsPreview)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            if (_data.Day != today)
            {
                _data.Day = today;
                _data.PetsToday = 0;
            }
            _data.PetsToday++;
            _data.PetsTotal++;
            JsonStore.SaveData(StateKey, _data);
            if (_settings.Sound) PetSounds.Play(_settings.Kind);
        }
        if (walker is null) Heart(_hearts, _sprite.Width);
        else if (walker.Content is Grid grid)
        {
            var canvas = grid.Children.OfType<Canvas>().FirstOrDefault();
            if (canvas is null)
            {
                canvas = new Canvas { IsHitTestVisible = false };
                grid.Children.Add(canvas);
            }
            Heart(canvas, PetWalkWindow.Size);
        }
        Wag(walker?.Sprite ?? _sprite);
        if (_popup.IsOpen) BuildPanel();
    }

    // ------------------------------------------------------------------ The yard (large on the desktop)

    public override bool HasLargeView => true;

    public override FrameworkElement CreateLargeView()
    {
        _yardPet = new PetSprite { Width = YardPetWidth, Height = YardPetHeight, Kind = _settings.Kind, ColorName = _settings.Color, Cursor = System.Windows.Input.Cursors.Hand };
        _yardPet.MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            Pet();
            if (_yardHearts is not null) Heart(_yardHearts, YardPetWidth);
        };
        _yardHearts = new Canvas { IsHitTestVisible = false, Width = YardPetWidth };
        _zzz = WidgetUi.Text("TitleText", "z z z", 13);
        _zzz.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _zzz.Visibility = Visibility.Collapsed;
        _yard = new Canvas { ClipToBounds = true, Background = Brushes.Transparent, Children = { _yardPet, _yardHearts, _zzz } };
        _yard.SizeChanged += (_, _) => PlaceYardPet();
        var ground = new Border { Height = 22, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(8) };
        ground.SetResourceReference(Border.BackgroundProperty, "SubtleFillBrush");
        _yardName = WidgetUi.Text("TitleText", _settings.DisplayName, 14);
        _yardName.Margin = new Thickness(6, 4, 6, 0);
        return new Grid { Children = { ground, _yardName, _yard } };
    }

    protected override void OnDesktopSizeChanged(DesktopSize size)
    {
        base.OnDesktopSizeChanged(size);
        if (size != DesktopSize.Large) _stroll.Stop();
    }

    /// <summary>Asleep at night (22:00 to 07:00), like the clock on the wall says.</summary>
    private static bool Asleep(DateTime now) => now.Hour >= 22 || now.Hour < 7;

    private double YardGround => (_yard?.ActualHeight ?? 0) - YardPetHeight - 14;

    private void PlaceYardPet()
    {
        if (_yard is null || _yardPet is null || _yard.ActualWidth <= 0) return;
        double max = Math.Max(0, _yard.ActualWidth - YardPetWidth);
        if (_yardX < 0 || _yardX > max) _yardX = max / 2;
        Canvas.SetLeft(_yardPet, _yardX);
        Canvas.SetTop(_yardPet, YardGround);
        Canvas.SetLeft(_yardHearts!, _yardX);
        Canvas.SetTop(_yardHearts!, YardGround);
        Canvas.SetLeft(_zzz!, _yardX + YardPetWidth * 0.7);
        Canvas.SetTop(_zzz!, YardGround - 18);
    }

    /// <summary>Once a second: sleeps at night, otherwise now and then strolls to another spot and sits a while.</summary>
    private void YardLive(DateTime now)
    {
        if (_yardPet is null || _yard is null || _yard.ActualWidth <= 0) return;
        bool asleep = Asleep(now);
        _zzz!.Visibility = asleep ? Visibility.Visible : Visibility.Collapsed;
        if (asleep)
        {
            _stroll.Stop();
            _yardPet.Step = false;
            _yardPet.Sit = true;
            _yardPet.Blink = true;
            return;
        }
        if (_stroll.IsEnabled || now < _nextStroll) return;
        if (Motion.IsReduced)
        {
            _yardPet.Sit = _random.Next(2) == 0;
            _nextStroll = now.AddSeconds(_random.Next(6, 14));
            return;
        }
        double max = Math.Max(0, _yard.ActualWidth - YardPetWidth);
        _yardTarget = _random.NextDouble() * max;
        if (Math.Abs(_yardTarget - _yardX) < 30) _yardTarget = _yardX > max / 2 ? _yardX - max / 3 : _yardX + max / 3;
        _yardPet.Sit = false;
        _yardPet.FaceLeft = _yardTarget < _yardX;
        _strollLast = now;
        _stepClock = 0;
        _stroll.Start();
    }

    /// <summary>A frame of the stroll (only runs while the pet is walking).</summary>
    private void Stroll()
    {
        if (_yardPet is null || !IsLarge)
        {
            _stroll.Stop();
            return;
        }
        var now = DateTime.Now;
        double dt = Math.Min(0.1, (now - _strollLast).TotalSeconds);
        _strollLast = now;
        const double speed = 42;
        double step = speed * dt;
        _stepClock += dt;
        _yardPet.Step = (int)(_stepClock / 0.18) % 2 == 0;
        if (Math.Abs(_yardTarget - _yardX) <= step)
        {
            _yardX = _yardTarget;
            _yardPet.Step = false;
            _yardPet.Sit = _random.Next(3) > 0;
            _stroll.Stop();
            _nextStroll = now.AddSeconds(_random.Next(4, 12));
        }
        else _yardX += Math.Sign(_yardTarget - _yardX) * step;
        PlaceYardPet();
    }

    private static void Heart(Canvas canvas, double width)
    {
        var heart = new TextBlock { Text = "♥", FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x5A, 0x7A)) };
        Canvas.SetLeft(heart, width / 2 - 4);
        Canvas.SetTop(heart, -6);
        canvas.Children.Add(heart);
        var time = TimeSpan.FromMilliseconds(Motion.IsReduced ? 500 : 900);
        var fade = new DoubleAnimation(1, 0, time) { BeginTime = TimeSpan.FromMilliseconds(Motion.IsReduced ? 200 : 350) };
        fade.Completed += (_, _) => canvas.Children.Remove(heart);
        heart.BeginAnimation(OpacityProperty, fade);
        if (!Motion.IsReduced)
            heart.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(-6, -24, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Two quick hops of the walking frame, like a happy wiggle.</summary>
    private void Wag(PetSprite sprite)
    {
        if (_wagging || Motion.IsReduced) return;
        _wagging = true;
        int ticks = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            sprite.Step = !sprite.Step;
            if (++ticks < 4) return;
            timer.Stop();
            sprite.Step = false;
            _wagging = false;
        };
        timer.Start();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var big = new PetSprite { Kind = _settings.Kind, ColorName = _settings.Color, Width = 96, Height = 66, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 6) };
        _panel.Children.Add(big);
        var title = WidgetUi.Text("TitleText", _settings.DisplayName, 15);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _panel.Children.Add(title);
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Petted today"), _data.PetsToday.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Petted in all"), _data.PetsTotal.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        var actions = new List<(string, Action)> { (L.T("Pet"), () => Pet()) };
        if (!IsPreview && !Host.IsDesktop && _settings.Walks && !Motion.IsReduced && Host.Edge is DockEdge.Bottom or DockEdge.Top)
            actions.Add((L.T("Go for a walk"), () =>
            {
                ClosePopup(_popup);
                Dispatcher.BeginInvoke(() => { if (CanWalk) StartWalk(); }, DispatcherPriority.Background);
            }));
        actions.Add((L.T("Settings"), () =>
        {
            ClosePopup(_popup);
            WidgetItemView.RequestSettings(Item);
        }));
        _panel.Children.Add(WidgetUi.Buttons(actions.ToArray()));
        if (Motion.IsReduced) _panel.Children.Add(WidgetUi.Note(L.T("Walks are off while motion is reduced.")));
    }

    /// <summary>Opens the panel with a double click.</summary>
    protected override void OnMouseDoubleClick(System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        e.Handled = true;
        BuildPanel();
        OpenPopup(_popup);
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var sprite = new PetSprite { Kind = _settings.Kind, ColorName = _settings.Color, Width = 30, Height = 22 };
        tile.SetVisual(sprite);
        tile.Text = _settings.DisplayName;
    }

    /// <summary>The settings page: kind, color, name, walks and sound.</summary>
    public static FrameworkElement SettingsView(PetSettings settings)
    {
        var panel = new StackPanel();
        panel.Children.Add(new SettingRow { Header = L.T("Animal"), Content = Segmented(PetSettings.Kinds, () => settings.Kind, v => settings.Kind = v) });
        var colors = new WrapPanel();
        foreach (var choice in PetSettings.Colors)
        {
            var (body, _, _) = PetSprite.Palettes[choice.Value];
            var swatch = new RadioButton
            {
                GroupName = "pet-color-" + Guid.NewGuid().ToString("N"),
                IsChecked = settings.Color == choice.Value,
                ToolTip = L.T(choice.Label),
                Margin = new Thickness(0, 0, 8, 0),
                Content = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(body) },
            };
            swatch.Checked += (_, _) => settings.Color = choice.Value;
            colors.Children.Add(swatch);
        }
        panel.Children.Add(new SettingRow { Header = L.T("Color"), Content = colors });
        var name = new TextBox { Width = 200 };
        name.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(PetSettings.Name)) { Source = settings, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged });
        panel.Children.Add(new SettingRow { Header = L.T("Name"), Content = name });
        panel.Children.Add(Toggle(L.T("Walks along the dock"), L.T("Now and then it goes for a short walk on the dock. Never while motion is reduced."), nameof(PetSettings.Walks), settings));
        panel.Children.Add(Toggle(L.T("Sound when petted"), null, nameof(PetSettings.Sound), settings));
        return panel;
    }

    internal static SettingRow Toggle(string header, string? description, string property, object source)
    {
        var toggle = new CheckBox();
        toggle.SetResourceReference(StyleProperty, "ToggleSwitch");
        toggle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(property) { Source = source });
        return new SettingRow { Header = header, Description = description, Content = toggle };
    }

    internal static FrameworkElement Segmented(IReadOnlyList<Choice<string>> choices, Func<string> get, Action<string> set)
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var host = new Border { HorizontalAlignment = HorizontalAlignment.Left, Child = tabs };
        host.SetResourceReference(StyleProperty, "SegmentedHost");
        string group = "seg-" + Guid.NewGuid().ToString("N");
        foreach (var choice in choices)
        {
            var tab = new RadioButton { Content = L.T(choice.Label), GroupName = group, IsChecked = choice.Value == get() };
            tab.SetResourceReference(StyleProperty, "SegmentedItem");
            tab.Checked += (_, _) => set(choice.Value);
            tabs.Children.Add(tab);
        }
        return host;
    }
}
