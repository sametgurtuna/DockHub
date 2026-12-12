using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Services;
using MediaState = CustomDock.Services.MediaState;

namespace CustomDock.Notch;

/// <summary>The media views: covers, texts, progress, transport and volume controls, level bars and the player list.</summary>
public sealed partial class MediaNotchWindow
{
    private Border _collapsedCover = null!;
    private Border _compactCover = null!;
    private Border _expandedCover = null!;
    private LevelBars _collapsedBars = null!;
    private LevelBars _compactBars = null!;
    private StackPanel _compactText = null!;
    private MarqueeText _compactTitle = null!;
    private TextBlock _compactSubtitle = null!;
    private StackPanel _expandedText = null!;
    private MarqueeText _expandedTitle = null!;
    private TextBlock _expandedArtist = null!;
    private TextBlock _expandedAlbum = null!;
    private Button _playerButton = null!;
    private TextBlock _playerName = null!;
    private Border _progressTrack = null!;
    private Border _progressFill = null!;
    private TextBlock _elapsed = null!;
    private TextBlock _remaining = null!;
    private Button _shuffleButton = null!;
    private Button _previousButton = null!;
    private Button _playPauseButton = null!;
    private Button _nextButton = null!;
    private Button _repeatButton = null!;
    private Button _muteButton = null!;
    private Slider _volumeSlider = null!;
    private TextBlock _volumePercent = null!;

    private string _trackKey = "";
    private ImageSource? _coverImage;
    private Color? _coverColor;
    private bool _secondTickSubscribed;
    private bool _menuOpen;
    private bool _settingVolume;

    // Level meter: the real peak level of the playing app, read while the bars are on screen.
    private readonly DispatcherTimer _meterTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private AudioPeakMeter? _meter;
    private string _meterAppId = "";
    private DateTime _meterRetryAt;

    // ------------------------------------------------------------------ Views

    private Grid BuildCollapsedPanel()
    {
        _collapsedCover = Cover(18, 5);
        _collapsedCover.HorizontalAlignment = HorizontalAlignment.Left;
        _collapsedBars = new LevelBars(4, 12, _accentBrush) { HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new Grid { Margin = new Thickness(14, 0, 14, 0) };
        panel.Children.Add(_collapsedCover);
        panel.Children.Add(_collapsedBars);
        panel.Children.Add(BuildCollapsedLive());
        return panel;
    }

    private Grid BuildCompactPanel()
    {
        _compactCover = Cover(32, 8);
        _compactTitle = new MarqueeText(Text(12.5, _textBrush, FontWeights.SemiBold));
        _compactSubtitle = Text(11, _dimBrush, FontWeights.Normal);
        _compactBars = new LevelBars(4, 14, _accentBrush);
        _compactText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        _compactText.Children.Add(_compactTitle);
        _compactText.Children.Add(_compactSubtitle);
        return Columns(new Thickness(10, 0, 16, 0), _compactCover, _compactText, _compactBars);
    }

    private Grid BuildExpandedPanel()
    {
        // Header: cover, texts, and the player (a list when several play).
        _expandedCover = Cover(64, 12);
        _expandedTitle = new MarqueeText(Text(14, _textBrush, FontWeights.SemiBold));
        _expandedArtist = Text(12, _dimBrush, FontWeights.Normal);
        _expandedAlbum = Text(11, _dimBrush, FontWeights.Normal);
        _expandedText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        _expandedText.Children.Add(_expandedTitle);
        _expandedText.Children.Add(_expandedArtist);
        _expandedText.Children.Add(_expandedAlbum);

        _playerName = Text(10.5, _dimBrush, FontWeights.SemiBold);
        var playerContent = new StackPanel { Orientation = Orientation.Horizontal };
        playerContent.Children.Add(_playerName);
        var chevron = IconText("", 8, _dimBrush);
        chevron.Margin = new Thickness(5, 1, 0, 0);
        playerContent.Children.Add(chevron);
        var playerFace = new Border { Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(10), Background = _faintBrush, Child = playerContent };
        _playerButton = new Button
        {
            Content = playerFace,
            Focusable = false,
            Cursor = Cursors.Hand,
            Template = PlainButtonTemplate,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = L.T("Choose player"),
        };
        AutomationProperties.SetName(_playerButton, L.T("Choose player"));
        _playerButton.Click += (_, _) => OpenPlayerMenu();
        var header = Columns(new Thickness(0), _expandedCover, _expandedText, _playerButton);

        // Progress: a 4 px track inside a taller, invisible strip that is easy to hit.
        _progressFill = new Border { Background = _textBrush, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _progressTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = _faintBrush, Child = _progressFill, Margin = new Thickness(0, 12, 0, 4) };
        var progressHit = new Border { Background = Brushes.Transparent, Child = _progressTrack, Cursor = Cursors.Hand };
        progressHit.MouseLeftButtonDown += OnProgressDown;
        progressHit.MouseMove += OnProgressMove;
        progressHit.MouseLeftButtonUp += OnProgressUp;
        progressHit.LostMouseCapture += (_, _) => _seeking = false;
        AutomationProperties.SetName(progressHit, L.T("Position"));
        _elapsed = Text(10, _dimBrush, FontWeights.Normal);
        _remaining = Text(10, _dimBrush, FontWeights.Normal);
        _remaining.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid();
        times.Children.Add(_elapsed);
        times.Children.Add(_remaining);

        // Transport: shuffle, previous, play/pause, next, repeat.
        _shuffleButton = IconButton("", 13, L.T("Shuffle"), () => _ = AppServices.Media.ToggleShuffleAsync(), 34);
        _previousButton = IconButton("", 14, L.T("Previous"), () => _ = AppServices.Media.PreviousAsync());
        _playPauseButton = IconButton("", 18, L.T("Play"), () => _ = AppServices.Media.PlayPauseAsync());
        _nextButton = IconButton("", 14, L.T("Next"), () => _ = AppServices.Media.NextAsync());
        _repeatButton = IconButton("", 13, L.T("Repeat"), () => _ = AppServices.Media.CycleRepeatAsync(), 34);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var button in new[] { _shuffleButton, _previousButton, _playPauseButton, _nextButton, _repeatButton })
            controls.Children.Add(button);

        // Volume of the playing app: mute, slider, percent.
        _muteButton = IconButton("", 13, L.T("Mute"), ToggleMute, 30);
        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            SmallChange = 2,
            LargeChange = 10,
            IsMoveToPointEnabled = true,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
        };
        AutomationProperties.SetName(_volumeSlider, L.T("Volume"));
        _volumeSlider.ValueChanged += OnVolumeSliderChanged;
        // A click on the slider must not also collapse the pill.
        _volumeSlider.MouseLeftButtonUp += (_, e) => e.Handled = true;
        _volumePercent = Text(10, _dimBrush, FontWeights.Normal);
        _volumePercent.Width = 30;
        _volumePercent.TextAlignment = TextAlignment.Right;
        _volumePercent.VerticalAlignment = VerticalAlignment.Center;
        var volume = Columns(new Thickness(0, 4, 0, 0), _muteButton, _volumeSlider, _volumePercent);

        var stack = new StackPanel { Margin = new Thickness(18, 16, 18, 8) };
        stack.Children.Add(header);
        stack.Children.Add(progressHit);
        stack.Children.Add(times);
        stack.Children.Add(controls);
        stack.Children.Add(volume);
        stack.Children.Add(BuildLyrics());
        var panel = new Grid();
        panel.Children.Add(stack);
        return panel;
    }

    // ------------------------------------------------------------------ Media state

    private void StartMedia()
    {
        _meterTimer.Tick += OnMeterTick;
        AppServices.Media.Changed += OnMediaChanged;
        _ = AppServices.Media.EnsureStartedAsync();
        OnMediaChanged();
    }

    private void StopMedia()
    {
        AppServices.Media.Changed -= OnMediaChanged;
        _meterTimer.Stop();
        _meterTimer.Tick -= OnMeterTick;
        _lyricsTimer.Stop();
        _lyricsSearch?.Cancel();
        CloseMeter();
        SubscribeSecondTick(false);
        _collapsedBars.SetPlaying(false);
        _compactBars.SetPlaying(false);
    }

    private void OnMediaChanged()
    {
        if (_closing) return;
        var media = AppServices.Media.Current;

        if (media.IsPlaying)
        {
            _pausedTimer.Stop();
            _pausedTooLong = false;
        }
        else if (media.HasSession && !_pausedTimer.IsEnabled && !_pausedTooLong)
        {
            _pausedTimer.Start();
        }

        string key = media.HasSession ? $"{media.SourceApp}|{media.Title}|{media.Artist}" : "";
        bool newTrack = key.Length > 0 && key != _trackKey && _trackKey.Length > 0;
        _trackKey = key;
        if (media.SourceAppId != _meterAppId) CloseMeter();

        Render(media, animateCover: newTrack && _shown);
        UpdateVisibility();
        if (_state == NotchState.Expanded) LoadLyrics();
        UpdateLyricsTimer();

        if (newTrack && _shown && !_hiding && _activity is null && _state == NotchState.Collapsed && !_pill.IsMouseOver && MediaWanted)
        {
            _peeking = true;
            SetState(NotchState.Compact);
            _peekTimer.Stop();
            _peekTimer.Start();
        }
    }

    private void Render(MediaState media, bool animateCover)
    {
        string title = media.Title.Length > 0 ? media.Title : L.T("Nothing playing");
        string subtitle = string.Join(" · ", new[] { media.Artist, media.SourceApp }.Where(s => !string.IsNullOrWhiteSpace(s)));

        if (!ReferenceEquals(media.Thumbnail, _coverImage))
        {
            _coverImage = media.Thumbnail;
            SetCovers(media.Thumbnail, animateCover && Motion.Level == MotionLevel.Full);
            UpdateCoverColor(media.Thumbnail);
        }

        _compactTitle.Text = title;
        _compactSubtitle.Text = subtitle;
        _compactSubtitle.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _expandedTitle.Text = title;
        _expandedArtist.Text = media.Artist;
        _expandedArtist.Visibility = media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _expandedAlbum.Text = media.Album;
        _expandedAlbum.Visibility = media.Album.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _playerName.Text = media.SourceApp.Length > 0 ? media.SourceApp : L.T("Player");
        if (animateCover && Motion.Level == MotionLevel.Full)
        {
            FadeIn(_compactText);
            FadeIn(_expandedText);
        }

        GlyphOf(_playPauseButton).Text = media.IsPlaying ? "" : "";
        AutomationProperties.SetName(_playPauseButton, media.IsPlaying ? L.T("Pause") : L.T("Play"));
        _playPauseButton.IsEnabled = media.CanPlayPause;
        _previousButton.IsEnabled = media.CanPrevious;
        _nextButton.IsEnabled = media.CanNext;

        _shuffleButton.IsEnabled = media.CanShuffle;
        GlyphOf(_shuffleButton).Foreground = media.IsShuffleActive ? _accentBrush : _textBrush;
        _repeatButton.IsEnabled = media.CanRepeat;
        GlyphOf(_repeatButton).Text = media.RepeatMode == MediaRepeatMode.Track ? "" : "";
        GlyphOf(_repeatButton).Foreground = media.RepeatMode == MediaRepeatMode.None ? _textBrush : _accentBrush;
        AutomationProperties.SetName(_repeatButton, media.RepeatMode switch
        {
            MediaRepeatMode.Track => L.T("Repeat one"),
            MediaRepeatMode.List => L.T("Repeat all"),
            _ => L.T("Repeat"),
        });

        AutomationProperties.SetName(_pill, media.HasSession
            ? L.T("Now playing") + ": " + (subtitle.Length > 0 ? $"{title}, {subtitle}" : title)
            : L.T("Nothing playing"));

        UpdateBars();
        UpdateProgress();
    }

    private static void FadeIn(UIElement element)
        => element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(90),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });

    /// <summary>A long title scrolls only in the view on screen.</summary>
    private void UpdateMarquees()
    {
        bool onScreen = _shown && !_hiding && !_closing;
        _compactTitle.SetRunning(onScreen && ReferenceEquals(_shownPanel, _compactPanel));
        _expandedTitle.SetRunning(onScreen && ReferenceEquals(_shownPanel, _expandedPanel));
    }

    // ------------------------------------------------------------------ Covers and colors

    /// <summary>A new song's cover replaces the old one with a quick shrink and a springy grow.</summary>
    private void SetCovers(ImageSource? image, bool animate)
    {
        foreach (var cover in new[] { _collapsedCover, _compactCover, _expandedCover })
        {
            if (!animate || cover.RenderTransform is not ScaleTransform scale)
            {
                SetCover(cover, image);
                continue;
            }
            var outScale = new DoubleAnimation(0.7, TimeSpan.FromMilliseconds(110)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            outScale.Completed += (_, _) =>
            {
                SetCover(cover, image);
                var grow = new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                cover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, outScale);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, outScale);
            cover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
        }
    }

    /// <summary>Reads the cover's color on a worker thread (the cover is frozen) and fades the pill to it.</summary>
    private async void UpdateCoverColor(ImageSource? image)
    {
        Color? color = null;
        try
        {
            if (image is { IsFrozen: true }) color = await Task.Run(() => CoverColors.Dominant(image));
            else color = CoverColors.Dominant(image);
        }
        catch (Exception ex)
        {
            Log.Debug($"Cover color failed: {ex.Message}");
        }
        // A newer song may have arrived in the meantime.
        if (_closing || !ReferenceEquals(image, _coverImage)) return;
        _coverColor = color;
        ApplyColors(animate: true);
    }

    private void SetCover(Border cover, ImageSource? image)
        => cover.Background = image is null
            ? _coverPlaceholderBrush
            : new ImageBrush(image) { Stretch = Stretch.UniformToFill };

    /// <summary>Recolors the pill for the style setting (see <see cref="NotchPalette"/>) and shares the cover color.</summary>
    private void ApplyColors(bool animate)
    {
        var colors = NotchPalette.Compute(this, _coverColor);
        NotchPalette.Recolor(_pillBrush, colors.Background, animate);
        NotchPalette.Recolor(_accentBrush, colors.Accent, animate);
        NotchPalette.Recolor(_textBrush, colors.Text, false);
        NotchPalette.Recolor(_dimBrush, colors.Dim, false);
        NotchPalette.Recolor(_faintBrush, colors.Faint, false);
        NotchPalette.Recolor(_coverPlaceholderBrush, colors.Placeholder, false);
        NotchPalette.SetCover(_coverColor);
    }

    // ------------------------------------------------------------------ Progress

    private void UpdateProgress()
    {
        // The bar follows the pointer while it is dragged.
        if (_seeking) return;
        var media = AppServices.Media.Current;
        bool known = media.Duration > TimeSpan.Zero;
        var position = media.EstimatedPosition;
        double fraction = known ? Math.Clamp(position.TotalSeconds / media.Duration.TotalSeconds, 0, 1) : 0;
        double trackWidth = _progressTrack.ActualWidth;
        _progressFill.Width = trackWidth > 0 ? trackWidth * fraction : 0;
        _elapsed.Text = known ? FormatTime(position) : "";
        _remaining.Text = known ? "-" + FormatTime(media.Duration - position) : "";
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    private void OnSecondTick(object? sender, DateTime now) => UpdateProgress();

    /// <summary>The position only moves on screen while the expanded view shows it.</summary>
    private void UpdateSecondTick()
    {
        SubscribeSecondTick(_shown && _activity is null && _state == NotchState.Expanded && MediaWanted);
        UpdateLiveTick();
        UpdateLyricsTimer();
    }

    private void SubscribeSecondTick(bool on)
    {
        if (on == _secondTickSubscribed) return;
        _secondTickSubscribed = on;
        if (on) AppServices.Clock.SecondTick += OnSecondTick;
        else AppServices.Clock.SecondTick -= OnSecondTick;
    }

    private void OnExpanded()
    {
        UpdateProgress();
        LoadLyrics();
        ReadVolume();
        _playerButton.Visibility = AppServices.Media.GetPlayers().Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Seeking: press on the bar and drag; the song jumps when the button is released.
    private bool _seeking;
    private double _seekFraction;

    private void OnProgressDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (AppServices.Media.Current.Duration <= TimeSpan.Zero || _progressTrack.ActualWidth <= 0) return;
        _seeking = true;
        ((UIElement)sender).CaptureMouse();
        ShowSeek(e);
    }

    private void OnProgressMove(object sender, MouseEventArgs e)
    {
        if (_seeking) ShowSeek(e);
    }

    private void OnProgressUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_seeking) return;
        ShowSeek(e);
        var duration = AppServices.Media.Current.Duration;
        _seeking = false;
        ((UIElement)sender).ReleaseMouseCapture();
        if (duration > TimeSpan.Zero) _ = AppServices.Media.SeekAsync(TimeSpan.FromSeconds(duration.TotalSeconds * _seekFraction));
    }

    /// <summary>Moves the bar and the times to the pointer while dragging.</summary>
    private void ShowSeek(MouseEventArgs e)
    {
        var duration = AppServices.Media.Current.Duration;
        double width = _progressTrack.ActualWidth;
        if (duration <= TimeSpan.Zero || width <= 0) return;
        _seekFraction = Math.Clamp(e.GetPosition(_progressTrack).X / width, 0, 1);
        _progressFill.Width = width * _seekFraction;
        var position = TimeSpan.FromSeconds(duration.TotalSeconds * _seekFraction);
        _elapsed.Text = FormatTime(position);
        _remaining.Text = "-" + FormatTime(duration - position);
    }

    // ------------------------------------------------------------------ Volume

    /// <summary>Windows' audio sessions of the app behind the media session (empty when it has none of its own).</summary>
    private static List<AudioService.AudioSessionInfo> AppSessions()
    {
        string appId = AppServices.Media.Current.SourceAppId;
        if (appId.Length == 0) return new();
        try
        {
            return AppServices.Audio.GetAudioSessions()
                .Where(s => !s.IsSystemSounds && AudioService.BelongsTo(s.ProcessName, appId))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Debug($"Audio sessions could not be read: {ex.Message}");
            return new();
        }
    }

    /// <summary>The playing app's volume and mute, or the system's when the app has no audio session.</summary>
    private (int Percent, bool Muted, bool App) CurrentVolume()
    {
        var sessions = AppSessions();
        if (sessions.Count > 0) return ((int)Math.Round(sessions[0].Volume * 100), sessions[0].IsMuted, true);
        return (AppServices.Audio.VolumePercent, AppServices.Audio.IsMuted, false);
    }

    private void ReadVolume()
    {
        var (percent, muted, _) = CurrentVolume();
        _settingVolume = true;
        _volumeSlider.Value = percent;
        _settingVolume = false;
        ShowVolumeState(percent, muted);
    }

    private void ShowVolumeState(int percent, bool muted)
    {
        _volumePercent.Text = $"{percent}%";
        GlyphOf(_muteButton).Text = muted || percent == 0 ? "" : "";
        AutomationProperties.SetName(_muteButton, muted ? L.T("Unmute") : L.T("Mute"));
    }

    /// <summary>Sets the playing app's volume (all of its sessions), or the system volume. Returns the level set.</summary>
    private (int Percent, bool App) SetVolume(Func<float, float> change)
    {
        var sessions = AppSessions();
        Log.Debug($"Notch volume: app id '{AppServices.Media.Current.SourceAppId}', {sessions.Count} audio session(s)");
        if (sessions.Count > 0)
        {
            float volume = Math.Clamp(change(sessions[0].Volume), 0f, 1f);
            try
            {
                foreach (var session in sessions) AppServices.Audio.SetSessionVolume(session, volume);
                return ((int)Math.Round(volume * 100), true);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not set the app's volume, changing the system volume instead: {ex.Message}");
            }
        }
        AppServices.Audio.Volume = Math.Clamp(change(AppServices.Audio.Volume), 0f, 1f);
        return (AppServices.Audio.VolumePercent, false);
    }

    /// <summary>The wheel changes the playing app's volume and shows the new level as a notice.</summary>
    private void OnPillWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        float step = e.Delta > 0 ? 0.04f : -0.04f;
        var (percent, app) = SetVolume(v => v + step);
        if (_state == NotchState.Expanded && _activity is null)
        {
            ReadVolume();
            return;
        }
        ShowVolumeNotice(percent, muted: false, app ? AppServices.Media.Current.SourceApp : "", force: true);
    }

    private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_settingVolume) return;
        float target = (float)(e.NewValue / 100.0);
        var (percent, _) = SetVolume(_ => target);
        ShowVolumeState(percent, false);
    }

    private void ToggleMute()
    {
        var sessions = AppSessions();
        bool muted;
        if (sessions.Count > 0)
        {
            muted = !sessions[0].IsMuted;
            try
            {
                foreach (var session in sessions) AppServices.Audio.SetSessionMute(session, muted);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not mute the app: {ex.Message}");
            }
        }
        else
        {
            AppServices.Audio.ToggleMute();
        }
        ReadVolume();
    }

    // ------------------------------------------------------------------ Players

    /// <summary>With several players, a list to choose the one the notch (and the media widget) follows.</summary>
    private void OpenPlayerMenu()
    {
        var players = AppServices.Media.GetPlayers();
        var menu = new ContextMenu { PlacementTarget = _playerButton, Placement = PlacementMode.Bottom };
        foreach (var player in players)
        {
            string id = player.Id;
            var item = new MenuItem
            {
                Header = player.IsPlaying ? $"{player.Name}  ·  {L.T("Playing")}" : player.Name,
                IsCheckable = true,
                IsChecked = player.IsCurrent,
            };
            item.Click += (_, _) => AppServices.Media.ChoosePlayer(id);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (!_pill.IsMouseOver) _leaveTimer.Start();
        };
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ Level bars

    /// <summary>
    /// Real levels while the bars are on screen and something plays (a peak meter read about 30 times a second, which
    /// stops as soon as the bars are hidden, paused or turned to simple); otherwise a plain animation or still bars.
    /// </summary>
    private void UpdateBars()
    {
        var media = AppServices.Media.Current;
        bool barsShown = _shown && !_closing && !_hiding && _activity is null && _state != NotchState.Expanded && MediaWanted;
        bool playing = media.IsPlaying && barsShown && Motion.Level != MotionLevel.Off;
        bool live = playing && !AppServices.Config.MediaNotchSimpleBars && EnsureMeter();

        if (live)
        {
            _collapsedBars.SetPlaying(false);
            _compactBars.SetPlaying(false);
            if (!_meterTimer.IsEnabled) _meterTimer.Start();
            return;
        }
        _meterTimer.Stop();
        _collapsedBars.SetPlaying(playing);
        _compactBars.SetPlaying(playing);
        if (!playing) CloseMeter();
    }

    private bool EnsureMeter()
    {
        if (_meter is not null) return true;
        // An app without a meter is not asked again on every change.
        if (DateTime.UtcNow < _meterRetryAt) return false;
        _meterAppId = AppServices.Media.Current.SourceAppId;
        _meter = AppServices.Audio.OpenPeakMeter(_meterAppId);
        if (_meter is null) _meterRetryAt = DateTime.UtcNow.AddSeconds(10);
        return _meter is not null;
    }

    private void CloseMeter()
    {
        _meterTimer.Stop();
        _meter?.Dispose();
        _meter = null;
        _meterRetryAt = default;
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        if (_meter is null)
        {
            _meterTimer.Stop();
            return;
        }
        // Held while the pill moves, so the bars do not compete with it for frames.
        if (_springs.IsRunning) return;
        float peak = _meter.Read();
        // Square root: closer to how loud it sounds than the linear peak.
        double level = Math.Sqrt(peak);
        double time = Environment.TickCount64 / 1000.0;
        if (_state == NotchState.Collapsed) _collapsedBars.SetLevel(level, time);
        else _compactBars.SetLevel(level, time);
    }
}
