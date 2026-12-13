using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;
using CustomDock.Services;

namespace CustomDock.Widgets;

public sealed class SportsSettings : ObservableObject
{
    private string _league = "soccer/tur.1";
    private string _teams = "";
    private bool _notify = true;

    /// <summary>"soccer/eng.1", "basketball/nba" or "f1".</summary>
    public string League { get => _league; set => Set(ref _league, Leagues.Any(l => l.Value == value) ? value : "soccer/tur.1"); }

    /// <summary>Teams to follow, separated by commas; empty: the whole league.</summary>
    public string Teams { get => _teams; set => Set(ref _teams, value ?? ""); }

    /// <summary>A notch alert when a followed team scores.</summary>
    public bool Notify { get => _notify; set => Set(ref _notify, value); }

    public IReadOnlyList<string> TeamList => Teams.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool IsF1 => League == "f1";

    public static IReadOnlyList<Choice<string>> Leagues { get; } = new[]
    {
        new Choice<string>("soccer/tur.1", "Süper Lig"),
        new Choice<string>("soccer/eng.1", "Premier League"),
        new Choice<string>("soccer/esp.1", "LaLiga"),
        new Choice<string>("soccer/ger.1", "Bundesliga"),
        new Choice<string>("soccer/ita.1", "Serie A"),
        new Choice<string>("soccer/fra.1", "Ligue 1"),
        new Choice<string>("soccer/uefa.champions", "UEFA Champions League"),
        new Choice<string>("soccer/uefa.europa", "UEFA Europa League"),
        new Choice<string>("basketball/nba", "NBA"),
        new Choice<string>("f1", "Formula 1"),
    };
}

/// <summary>Scores and schedules: ESPN's public scoreboards and Jolpica's Formula 1 data, no keys.</summary>
public static class SportsService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, (DateTime At, string Json)> Cache = new();
    private static readonly Dictionary<string, (DateTime At, List<MatchInfo> Matches)> Days = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    private static async Task<string> GetAsync(string url, TimeSpan keep)
    {
        if (Cache.TryGetValue(url, out var cached) && DateTime.Now - cached.At < keep) return cached.Json;
        string json = await Http.GetStringAsync(url);
        Cache[url] = (DateTime.Now, json);
        return json;
    }

    /// <summary>
    /// The league's matches from three days ago to a week ahead. ESPN's scoreboards refuse a range of days, so each day
    /// is asked for on its own; see <see cref="SportsParser.DayKeep"/> for how often.
    /// </summary>
    public static async Task<List<MatchInfo>> MatchesAsync(string league, TimeSpan keep)
    {
        var today = DateTime.Today;
        string baseUrl = $"https://site.api.espn.com/apis/site/v2/sports/{league}/scoreboard";
        var days = Enumerable.Range(-3, 11).Select(i => today.AddDays(i)).ToList();
        var results = await Task.WhenAll(days.Select(async day =>
        {
            string key = $"{league}:{day:yyyyMMdd}";
            Days.TryGetValue(key, out var cached);
            if (cached.Matches is not null && DateTime.Now - cached.At < SportsParser.DayKeep(day, today, cached.Matches, DateTime.UtcNow, keep))
                return (Ok: true, cached.Matches);
            try
            {
                string json = await Http.GetStringAsync($"{baseUrl}?dates={day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}");
                var matches = SportsParser.Scoreboard(json, league);
                Days[key] = (DateTime.Now, matches);
                return (Ok: true, matches);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                // A day that fails keeps what it had; the others still show.
                Log.Debug($"Scores for {key} failed: {ex.Message}");
                return (Ok: cached.Matches is not null, cached.Matches ?? new List<MatchInfo>());
            }
        }));
        if (!results.Any(r => r.Ok)) throw new HttpRequestException("No scoreboard could be loaded.");
        return results.SelectMany(r => r.Item2).GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Start).ToList();
    }

    public static async Task<(RaceInfo? Next, RaceResult? Last, List<DriverStanding> Standings)> FormulaOneAsync()
    {
        var keep = TimeSpan.FromHours(1);
        var schedule = SportsParser.Schedule(await GetAsync("https://api.jolpi.ca/ergast/f1/current.json", keep));
        var next = schedule.FirstOrDefault(r => r.Start > DateTime.UtcNow.AddHours(-2));
        RaceResult? last = null;
        var standings = new List<DriverStanding>();
        try
        {
            last = SportsParser.LastResult(await GetAsync("https://api.jolpi.ca/ergast/f1/current/last/results.json", keep));
            standings = SportsParser.Standings(await GetAsync("https://api.jolpi.ca/ergast/f1/current/driverStandings.json", keep));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            Log.Debug($"F1 results failed: {ex.Message}");
        }
        return (next, last, standings);
    }
}

/// <summary>Your teams' next match and live score (football, basketball), or the next Formula 1 race, with a notch alert for goals.</summary>
public sealed class SportsWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 Z M12,7.5 L15.8,10.2 L14.4,14.6 H9.6 L8.2,10.2 Z M12,3 V7.5 M15.8,10.2 L20.5,9 M14.4,14.6 L17,19 M9.6,14.6 L7,19 M8.2,10.2 L3.5,9";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly StackPanel _scoreLayout;
    private readonly TextBlock _scoreTeams;
    private readonly TextBlock _scoreLine;
    private readonly StackPanel _compactLayout;
    private readonly TextBlock _compactValue;
    private readonly TextBlock _compactCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private SportsSettings _settings = new();
    private List<MatchInfo> _matches = new();
    private readonly Dictionary<string, MatchInfo> _seen = new();
    private (RaceInfo? Next, RaceResult? Last, List<DriverStanding> Standings) _f1;
    private string? _error;
    private bool _loading;

    public SportsWidget()
    {
        Background = Brushes.Transparent;
        _scoreTeams = WidgetUi.Text("TitleText", L.T("Scores"), 13);
        _scoreTeams.MaxWidth = 190;
        _scoreTeams.TextTrimming = TextTrimming.CharacterEllipsis;
        _scoreLine = WidgetUi.Text("CaptionText");
        _scoreLine.MaxWidth = 190;
        _scoreLine.TextTrimming = TextTrimming.CharacterEllipsis;
        _scoreLayout = new StackPanel { Name = "Layout_score", VerticalAlignment = VerticalAlignment.Center, Children = { _scoreTeams, _scoreLine } };
        _compactValue = WidgetUi.Text("TitleText", "-", 14);
        _compactValue.HorizontalAlignment = HorizontalAlignment.Center;
        _compactCaption = WidgetUi.Text("CaptionText");
        _compactCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _compactLayout = new StackPanel { Name = "Layout_compact", VerticalAlignment = VerticalAlignment.Center, Children = { _compactValue, _compactCaption } };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Scores"), null);
        Content = new Grid { Background = Brushes.Transparent, Children = { _scoreLayout, _compactLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _timer.Tick += (_, _) => _ = LoadAsync();
    }

    protected override void OnAttached()
    {
        if (IsPreview)
        {
            _matches = new() { new MatchInfo("1", "soccer/tur.1", DateTime.UtcNow.AddMinutes(-60), MatchState.Live, "63'", "Galatasaray", "Fenerbahçe", 2, 1, "GS", "FB") };
            Render();
            return;
        }
        _settings = GetSettings<SportsSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        _timer.Start();
        PauseWhileAway(_timer, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    /// <summary>
    /// With the dock hidden the scores still come in on match days of a followed team when goal alerts are on (the notch
    /// shows them); otherwise nothing is asked for until the dock is back.
    /// </summary>
    protected override bool KeepRunningWhileHidden =>
        !IsPreview && _settings.Notify && !_settings.IsF1 && _settings.TeamList.Count > 0
        && Followed.Any(m => m.State == MatchState.Live || m.State == MatchState.Scheduled && m.Start - DateTime.UtcNow < TimeSpan.FromHours(12));

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SportsSettings.Notify)) return;
        _seen.Clear();
        _matches = new();
        _ = LoadAsync();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_scoreLayout, _compactLayout);
        Render();
    }

    /// <summary>The matches of the followed teams, or the whole league when none are followed.</summary>
    private List<MatchInfo> Followed => _settings.TeamList.Count == 0 ? _matches : _matches.Where(m => m.Involves(_settings.TeamList)).ToList();

    /// <summary>What the dock shows: a live match, else the next one, else the last result.</summary>
    private MatchInfo? Featured
    {
        get
        {
            var matches = Followed;
            return matches.FirstOrDefault(m => m.State == MatchState.Live)
                   ?? matches.Where(m => m.State == MatchState.Scheduled).OrderBy(m => m.Start).FirstOrDefault()
                   ?? matches.Where(m => m.State == MatchState.Finished).OrderByDescending(m => m.Start).FirstOrDefault();
        }
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            if (_settings.IsF1)
            {
                _f1 = await SportsService.FormulaOneAsync();
                _timer.Interval = TimeSpan.FromMinutes(30);
            }
            else
            {
                bool live = Followed.Any(m => m.State == MatchState.Live || m.State == MatchState.Scheduled && m.Start - DateTime.UtcNow < TimeSpan.FromMinutes(10));
                _matches = await SportsService.MatchesAsync(_settings.League, live ? TimeSpan.FromSeconds(50) : TimeSpan.FromMinutes(10));
                Announce();
                bool liveNow = Followed.Any(m => m.State == MatchState.Live || m.State == MatchState.Scheduled && m.Start - DateTime.UtcNow < TimeSpan.FromMinutes(10));
                _timer.Interval = liveNow ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(15);
            }
            _error = null;
        }
        catch (Exception ex)
        {
            _error = L.T("Scores couldn't be loaded.");
            Log.Warn($"Sports failed: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
        Render();
        RefreshAway();
    }

    /// <summary>A goal (or basket) for a followed match, and the final whistle.</summary>
    private void Announce()
    {
        foreach (var match in Followed)
        {
            _seen.TryGetValue(match.Id, out var before);
            _seen[match.Id] = match;
            if (!_settings.Notify || before is null || _settings.TeamList.Count == 0) continue;
            string score = $"{match.Home} {match.HomeScore} - {match.AwayScore} {match.Away}";
            bool football = match.League.StartsWith("soccer", StringComparison.Ordinal);
            if (football && SportsParser.Scored(before, match))
            {
                bool home = (match.HomeScore ?? 0) > (before.HomeScore ?? 0);
                string title = L.T("Goal for {0}!", home ? match.Home : match.Away);
                LiveActivities.Raise(new LiveAlert("", title, $"{score} · {match.Detail}", TimeSpan.FromSeconds(10), Array.Empty<LiveAction>()));
                AppServices.Notifications.Show(title, score, "sports-" + Item.Id);
            }
            else if (before.State == MatchState.Live && match.State == MatchState.Finished)
            {
                LiveActivities.Raise(new LiveAlert("", L.T("Full time"), score, TimeSpan.FromSeconds(8), Array.Empty<LiveAction>()));
            }
        }
    }

    private static string Score(MatchInfo m) => m.State == MatchState.Scheduled ? "-" : $"{m.HomeScore} - {m.AwayScore}";

    private static string When(MatchInfo m)
    {
        var local = m.Start.ToLocalTime();
        if (m.State == MatchState.Live) return m.Detail;
        if (m.State == MatchState.Finished) return L.T("Final · {0}", local.ToString("d MMM", CultureInfo.CurrentCulture));
        string day = local.Date == DateTime.Today ? L.T("Today") : local.Date == DateTime.Today.AddDays(1) ? L.T("Tomorrow") : local.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        return $"{day} {local.ToString("t", CultureInfo.CurrentCulture)}";
    }

    private static string Countdown(DateTime utc)
    {
        var span = utc - DateTime.UtcNow;
        if (span <= TimeSpan.Zero) return L.T("now");
        if (span.TotalHours < 24) return L.T("{0} h {1} min", (int)span.TotalHours, span.Minutes);
        return L.T("{0} d", (int)span.TotalDays);
    }

    /// <summary>A smart stack shows the scores while a followed match is on, and in the hour before one.</summary>
    public override int Relevance(DateTime now)
    {
        int score = base.Relevance(now);
        if (_settings.IsF1 || _settings.TeamList.Count == 0) return score;
        var utc = now.ToUniversalTime();
        foreach (var m in Followed)
        {
            if (m.State == MatchState.Live) return 95;
            if (m.State == MatchState.Scheduled && m.Start > utc && m.Start - utc < TimeSpan.FromHours(1)) score = Math.Max(score, 70);
        }
        return score;
    }

    private void Render()
    {
        if (!IsPreview && _settings.IsF1)
        {
            var race = _f1.Next;
            _scoreTeams.Text = race?.Name ?? (_error ?? L.T("Formula 1"));
            _scoreLine.Text = race is null ? (_loading ? L.T("Loading…") : L.T("No race left this season")) : L.T("{0} · in {1}", race.Start.ToLocalTime().ToString("ddd d MMM, t", CultureInfo.CurrentCulture), Countdown(race.Start));
            _compactValue.Text = race is null ? "-" : Countdown(race.Start);
            _compactCaption.Text = "F1";
            ToolTip = race is null ? L.T("Formula 1") : $"{race.Name}\n{race.Circuit}, {race.Country}";
        }
        else
        {
            var match = Featured;
            if (match is null)
            {
                _scoreTeams.Text = _error ?? (_loading ? L.T("Loading…") : L.T("No matches this week"));
                _scoreLine.Text = _settings.TeamList.Count > 0 ? string.Join(", ", _settings.TeamList) : "";
                _compactValue.Text = "-";
                _compactCaption.Text = "";
            }
            else
            {
                _scoreTeams.Text = match.State == MatchState.Scheduled ? $"{match.Home} - {match.Away}" : $"{match.HomeShort ?? match.Home} {Score(match)} {match.AwayShort ?? match.Away}";
                _scoreLine.Text = (match.State == MatchState.Live ? "● " : "") + When(match);
                _scoreLine.SetResourceReference(TextBlock.ForegroundProperty, match.State == MatchState.Live ? "AccentRedBrush" : "TextSecondaryBrush");
                _compactValue.Text = match.State == MatchState.Scheduled ? match.Start.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) : Score(match);
                _compactCaption.Text = $"{match.HomeShort ?? "?"}-{match.AwayShort ?? "?"}";
            }
            ToolTip = match is null ? L.T("Scores") : $"{match.Home} {Score(match)} {match.Away}\n{When(match)}";
        }
        if (_popup.IsOpen) BuildPanel();
        RefreshLarge();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        Fill(_panel);
    }

    public override bool HasLargeView => true;

    /// <summary>Large on the desktop: what the panel shows, right on the card.</summary>
    public override FrameworkElement CreateLargeView() => PanelLargeView(L.T("Scores"), Fill);

    private void Fill(StackPanel panel)
    {
        if (!IsPreview && _settings.IsF1)
        {
            BuildF1(panel);
            return;
        }
        var matches = Followed.OrderBy(m => m.State == MatchState.Live ? 0 : 1).ThenBy(m => m.State == MatchState.Finished ? DateTime.MaxValue - m.Start : m.Start - DateTime.MinValue).ToList();
        if (matches.Count == 0)
            panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("No matches this week"), _settings.TeamList.Count > 0 ? L.T("Check the team names in the widget settings.") : null));
        foreach (var m in matches.Take(12))
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var home = WidgetUi.Text("TitleText", m.Home, 12.5);
            home.TextTrimming = TextTrimming.CharacterEllipsis;
            home.HorizontalAlignment = HorizontalAlignment.Right;
            grid.Children.Add(home);
            var middle = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var score = WidgetUi.Text("TitleText", Score(m), 14);
            score.HorizontalAlignment = HorizontalAlignment.Center;
            if (m.State == MatchState.Live) score.SetResourceReference(TextBlock.ForegroundProperty, "AccentRedBrush");
            middle.Children.Add(score);
            Grid.SetColumn(middle, 1);
            grid.Children.Add(middle);
            var away = WidgetUi.Text("TitleText", m.Away, 12.5);
            away.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(away, 2);
            grid.Children.Add(away);
            var when = WidgetUi.Text("CaptionText", (m.State == MatchState.Live ? "● " : "") + When(m));
            when.HorizontalAlignment = HorizontalAlignment.Center;
            if (m.State == MatchState.Live) when.SetResourceReference(TextBlock.ForegroundProperty, "AccentRedBrush");
            panel.Children.Add(new Border { Padding = new Thickness(6, 6, 6, 6), Child = new StackPanel { Children = { grid, when } } });
        }
        panel.Children.Add(WidgetUi.Note(L.T("Scores from ESPN's public scoreboards; they can be a minute behind.")));
        panel.Children.Add(WidgetUi.Buttons((L.T("Refresh"), () => _ = LoadAsync())));
    }

    private void BuildF1(StackPanel panel)
    {
        var (next, last, standings) = _f1;
        if (next is not null)
        {
            panel.Children.Add(WidgetUi.Text("CaptionText", L.T("Next race")));
            panel.Children.Add(WidgetUi.Text("TitleText", next.Name, 15));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Circuit"), $"{next.Circuit}, {next.Country}"));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Start"), next.Start.ToLocalTime().ToString("dddd d MMMM, t", CultureInfo.CurrentCulture)));
            panel.Children.Add(WidgetUi.InfoRow(L.T("Starts in"), Countdown(next.Start), "AccentRedBrush"));
        }
        else
        {
            panel.Children.Add(WidgetUi.EmptyState("", _error ?? L.T("No race left this season")));
        }
        if (last is not null)
        {
            var header = WidgetUi.Text("CaptionText", L.T("Last race: {0}", last.Name));
            header.Margin = new Thickness(4, 12, 0, 2);
            panel.Children.Add(header);
            string[] medals = { "🥇", "🥈", "🥉" };
            for (int i = 0; i < last.Podium.Count; i++) panel.Children.Add(WidgetUi.InfoRow(medals[i], last.Podium[i]));
        }
        if (standings.Count > 0)
        {
            var header = WidgetUi.Text("CaptionText", L.T("Drivers' championship"));
            header.Margin = new Thickness(4, 12, 0, 2);
            panel.Children.Add(header);
            foreach (var s in standings.Take(5))
                panel.Children.Add(WidgetUi.InfoRow($"{s.Position}. {s.Driver}", L.T("{0} pts · {1}", s.Points.ToString("0.#", CultureInfo.CurrentCulture), s.Team)));
        }
        panel.Children.Add(WidgetUi.Note(L.T("Formula 1 data from Jolpica (the Ergast archive).")));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowLabel(_compactValue.Text, 12, Featured?.State == MatchState.Live ? "AccentRedBrush" : "TextPrimaryBrush");
        tile.Text = _compactCaption.Text;
    }

    /// <summary>The settings page: league, teams to follow and goal alerts.</summary>
    public static FrameworkElement SettingsView(SportsSettings settings)
    {
        var panel = new StackPanel();
        var league = new ComboBox { Width = 220, DisplayMemberPath = nameof(Choice<string>.Label), SelectedValuePath = nameof(Choice<string>.Value), ItemsSource = SportsSettings.Leagues };
        league.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new System.Windows.Data.Binding(nameof(SportsSettings.League)) { Source = settings });
        panel.Children.Add(new SettingRow { Header = L.T("League"), Content = league });
        var teams = new TextBox { Width = 240 };
        teams.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(SportsSettings.Teams)) { Source = settings, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus });
        panel.Children.Add(new SettingRow
        {
            Header = L.T("Teams to follow"),
            Description = L.T("Separated by commas, e.g. Galatasaray, Real Madrid. Empty: every match of the league."),
            Content = teams,
        });
        panel.Children.Add(PetWidget.Toggle(L.T("Goal alerts in the notch"), L.T("When a team you follow scores, and at full time. Only for the teams you follow, so add at least one above."), nameof(SportsSettings.Notify), settings));
        return panel;
    }
}
