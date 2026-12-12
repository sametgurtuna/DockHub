using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;

namespace CustomDock.Notch;

/// <summary>
/// Lyrics under the player in the expanded notch: three lines, the one being sung bright and the others dim, sliding
/// up as the song goes on. Plain lyrics (no times) scroll with the wheel. Asked for when the notch first opens on a
/// song (see <see cref="LyricsService"/>).
/// </summary>
public sealed partial class MediaNotchWindow
{
    private const double LyricLineHeight = 22;
    private const int LyricRows = 3;
    /// <summary>Lines light up a moment early: the eye reads ahead of the voice.</summary>
    private static readonly TimeSpan LyricsLead = TimeSpan.FromMilliseconds(250);

    private static PillSize ExpandedLyricsSize => new(ExpandedSize.W, ExpandedSize.H + LyricLineHeight * LyricRows + 10, ExpandedSize.R);

    private Border _lyricsHost = null!;
    private readonly StackPanel _lyricsLines = new();
    private readonly TranslateTransform _lyricsShift = new();
    private readonly DispatcherTimer _lyricsTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(120) };
    private Lyrics _lyrics = Lyrics.None;
    private string _lyricsKey = "";
    private int _lyricsIndex = int.MinValue;
    private double _lyricsScroll;
    private CancellationTokenSource? _lyricsSearch;

    private bool LyricsShown => !_lyrics.IsEmpty && !AppServices.Config.NotchLyricsOff;

    private FrameworkElement BuildLyrics()
    {
        _lyricsLines.RenderTransform = _lyricsShift;
        _lyricsHost = new Border
        {
            Height = LyricLineHeight * LyricRows,
            Margin = new Thickness(0, 8, 0, 0),
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Child = _lyricsLines,
            Visibility = Visibility.Collapsed,
        };
        _lyricsHost.MouseWheel += OnLyricsWheel;
        _lyricsTimer.Tick += (_, _) => FollowLyrics(animate: true);
        return _lyricsHost;
    }

    /// <summary>Called when the expanded view opens and when the song changes: asks for its lyrics once.</summary>
    private async void LoadLyrics()
    {
        var media = AppServices.Media.Current;
        if (AppServices.Config.NotchLyricsOff || !media.HasSession || media.Title.Length == 0)
        {
            SetLyrics("", Lyrics.None);
            return;
        }
        string key = Lyrics.Key(media.Artist, media.Title, media.Duration);
        if (key == _lyricsKey) return;
        SetLyrics(key, Lyrics.None);
        _lyricsSearch?.Cancel();
        var search = _lyricsSearch = new CancellationTokenSource();
        try
        {
            var lyrics = await LyricsService.GetAsync(media.Artist, media.Title, media.Album, media.Duration, search.Token);
            if (!search.IsCancellationRequested && key == _lyricsKey) SetLyrics(key, lyrics);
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
            var text = Text(12.5, _dimBrush, FontWeights.Normal);
            text.Text = line.Text.Length == 0 ? "♪" : line.Text;
            text.Height = LyricLineHeight;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Stretch;
            _lyricsLines.Children.Add(text);
        }
        _lyricsHost.Visibility = LyricsShown ? Visibility.Visible : Visibility.Collapsed;
        _lyricsHost.ToolTip = lyrics.IsEmpty ? null : L.T("Lyrics from LRCLIB");
        FollowLyrics(animate: false);
        UpdateLyricsTimer();
        // The pill grows or shrinks to make room.
        if (wasShown != LyricsShown && _state == NotchState.Expanded && _activity is null) ApplyView(animate: true);
    }

    private void UpdateLyricsTimer()
    {
        bool run = LyricsShown && _lyrics.Synced && _shown && !_hiding && _activity is null && _state == NotchState.Expanded &&
                   AppServices.Media.Current.IsPlaying;
        if (run && !_lyricsTimer.IsEnabled) _lyricsTimer.Start();
        else if (!run && _lyricsTimer.IsEnabled) _lyricsTimer.Stop();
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
        int index = _lyrics.IndexAt(AppServices.Media.Current.EstimatedPosition + LyricsLead);
        if (index == _lyricsIndex) return;
        _lyricsIndex = index;
        for (int i = 0; i < _lyricsLines.Children.Count; i++)
        {
            if (_lyricsLines.Children[i] is not TextBlock line) continue;
            bool current = i == index;
            line.Foreground = current ? _textBrush : _dimBrush;
            line.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            line.Opacity = current ? 1 : Math.Abs(i - index) == 1 ? 0.75 : 0.45;
        }
        // The current line sits in the middle row; before the first line, the first waits there.
        Slide(LyricLineHeight * (1 - Math.Max(index, 0)), animate);
    }

    private void Slide(double offset, bool animate)
    {
        if (!animate || !Animated)
        {
            _lyricsShift.BeginAnimation(TranslateTransform.YProperty, null);
            _lyricsShift.Y = offset;
            return;
        }
        _lyricsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    /// <summary>Plain lyrics scroll a line per notch of the wheel.</summary>
    private void OnLyricsWheel(object sender, MouseWheelEventArgs e)
    {
        if (_lyrics.IsEmpty || _lyrics.Synced) return;
        double max = Math.Max(0, (_lyrics.Lines.Count - LyricRows) * LyricLineHeight);
        _lyricsScroll = Math.Clamp(_lyricsScroll - Math.Sign(e.Delta) * LyricLineHeight, 0, max);
        FollowLyrics(animate: true);
        e.Handled = true;
    }
}
