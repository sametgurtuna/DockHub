using System.Globalization;
using System.Text.Json.Nodes;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;
using DockHub.Core.Sports;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// 1.x's "sports" (league, teams, notify): your teams' next match and live score from ESPN's public scoreboards, or
/// the next Formula 1 race from Jolpica, with a notification when a followed team scores and at full time.
/// </summary>
public sealed class SportsWidget : Widget
{
    public static readonly (string Id, string Name)[] Leagues =
    [
        ("soccer/tur.1", "Süper Lig"),
        ("soccer/eng.1", "Premier League"),
        ("soccer/esp.1", "LaLiga"),
        ("soccer/ger.1", "Bundesliga"),
        ("soccer/ita.1", "Serie A"),
        ("soccer/fra.1", "Ligue 1"),
        ("soccer/uefa.champions", "Champions League"),
        ("soccer/uefa.europa", "Europa League"),
        ("basketball/nba", "NBA"),
        ("f1", "Formula 1"),
    ];

    private List<MatchInfo> _matches = [];
    private readonly Dictionary<string, MatchInfo> _seen = [];
    private (RaceInfo? Next, RaceResult? Last, List<DriverStanding> Standings) _f1 = (null, null, []);
    private string? _error;
    private bool _loading;
    private DateTime _loaded;

    private string League => Context.Settings.GetString("league") is { } l && Leagues.Any(x => x.Id == l) ? l : "soccer/tur.1";
    private bool IsF1 => League == "f1";
    private string[] Teams => (Context.Settings.GetString("teams") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private bool Alerts => Context.Settings.GetBool("notify", true);

    public override void Start()
    {
        Render();
        Refresh();
        // Every minute while a followed match is on or about to start, otherwise every quarter hour.
        Context.Every(TimeSpan.FromMinutes(1), () =>
        {
            if (DateTime.UtcNow - _loaded > (Busy ? TimeSpan.FromSeconds(50) : IsF1 ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(15))) Refresh();
            else Render();
        });
    }

    /// <summary>The followed matches, or the whole league when no team is followed.</summary>
    private List<MatchInfo> Followed => Teams.Length == 0 ? _matches : [.. _matches.Where(m => m.Involves(Teams))];

    private bool Busy => !IsF1 && Followed.Any(m => m.State == MatchState.Live || m.State == MatchState.Scheduled && m.Start - DateTime.UtcNow < TimeSpan.FromMinutes(10));

    /// <summary>What the dock shows: a live match, else the next one, else the last result.</summary>
    public static MatchInfo? Featured(IReadOnlyList<MatchInfo> matches) =>
        matches.FirstOrDefault(m => m.State == MatchState.Live)
        ?? matches.Where(m => m.State == MatchState.Scheduled).OrderBy(m => m.Start).FirstOrDefault()
        ?? matches.Where(m => m.State == MatchState.Finished).OrderByDescending(m => m.Start).FirstOrDefault();

    /// <summary>
    /// Three days back to a week ahead. ESPN's scoreboards refuse a range of days, so each day is asked for on its own,
    /// kept as long as <see cref="SportsParser.DayKeep"/> says.
    /// </summary>
    private static async Task<List<MatchInfo>> Matches(string league, TimeSpan keep)
    {
        var today = DateTime.Today;
        var days = Enumerable.Range(-3, 11).Select(i => today.AddDays(i)).ToList();
        var results = await Task.WhenAll(days.Select(async day =>
        {
            try
            {
                string url = $"https://site.api.espn.com/apis/site/v2/sports/{league}/scoreboard?dates={day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";
                string json = await Net.Text(url, SportsParser.DayKeep(day, today, null, DateTime.UtcNow, keep)).ConfigureAwait(false);
                return (Ok: true, List: SportsParser.Scoreboard(json, league));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                return (Ok: false, List: new List<MatchInfo>());
            }
        })).ConfigureAwait(false);
        if (!results.Any(r => r.Ok)) throw new HttpRequestException("No scoreboard could be loaded.");
        return [.. results.SelectMany(r => r.List).GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Start)];
    }

    private static async Task<(RaceInfo?, RaceResult?, List<DriverStanding>)> FormulaOne()
    {
        var keep = TimeSpan.FromMinutes(55);
        var schedule = SportsParser.Schedule(await Net.Text("https://api.jolpi.ca/ergast/f1/current.json", keep).ConfigureAwait(false));
        var next = schedule.FirstOrDefault(r => r.Start > DateTime.UtcNow.AddHours(-2));
        RaceResult? last = null;
        List<DriverStanding> standings = [];
        try
        {
            last = SportsParser.LastResult(await Net.Text("https://api.jolpi.ca/ergast/f1/current/last/results.json", keep).ConfigureAwait(false));
            standings = SportsParser.Standings(await Net.Text("https://api.jolpi.ca/ergast/f1/current/driverStandings.json", keep).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
        return (next, last, standings);
    }

    private void Refresh()
    {
        if (_loading) return;
        _loading = true;
        _loaded = DateTime.UtcNow;
        string league = League;
        if (league == "f1")
        {
            Context.Run(FormulaOne, f1 => { _loading = false; _f1 = f1; _error = null; Render(); }, _ => Failed());
            return;
        }
        var keep = Busy ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(10);
        Context.Run(() => Matches(league, keep), matches =>
        {
            _loading = false;
            if (league != League) return;
            _matches = matches;
            _error = null;
            Announce();
            Render();
        }, _ => Failed());
    }

    private void Failed()
    {
        _loading = false;
        _error = T("Scores couldn't be loaded", "Skorlar alınamadı");
        Render();
    }

    /// <summary>A goal for a followed team, and the final whistle, only for the teams you follow.</summary>
    private void Announce()
    {
        foreach (var match in Followed)
        {
            _seen.TryGetValue(match.Id, out var before);
            _seen[match.Id] = match;
            if (!Alerts || before is null || Teams.Length == 0) continue;
            string score = $"{match.Home} {match.HomeScore} - {match.AwayScore} {match.Away}";
            if (match.League.StartsWith("soccer", StringComparison.Ordinal) && SportsParser.Scored(before, match))
            {
                bool home = (match.HomeScore ?? 0) > (before.HomeScore ?? 0);
                string team = home ? match.Home : match.Away;
                Context.Notify(T($"Goal for {team}!", $"{team} golü!"), $"{score}, {match.Detail}");
            }
            else if (before.State == MatchState.Live && match.State == MatchState.Finished)
                Context.Notify(T("Full time", "Maç bitti"), score);
        }
    }

    public override void OnAction(string action)
    {
        if (action.StartsWith("league:", StringComparison.Ordinal) && int.TryParse(action[7..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < Leagues.Length)
        {
            Context.Settings["league"] = Leagues[i].Id;
            Context.SaveSettings();
            Reset();
        }
        else if (action == "alerts")
        {
            Context.Settings["notify"] = !Alerts;
            Context.SaveSettings();
            Render();
        }
    }

    public override void OnInput(string action, string text)
    {
        if (action != "teams") return;
        Context.Settings["teams"] = string.Join(", ", text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8));
        Context.SaveSettings();
        _seen.Clear();
        Render();
    }

    private void Reset()
    {
        _matches = [];
        _seen.Clear();
        _f1 = (null, null, []);
        _loading = false;
        Render();
        Refresh();
    }

    private static string Score(MatchInfo m) => m.State == MatchState.Scheduled ? "-" : $"{m.HomeScore} - {m.AwayScore}";

    private string When(MatchInfo m)
    {
        var local = m.Start.ToLocalTime();
        if (m.State == MatchState.Live) return m.Detail;
        if (m.State == MatchState.Finished) return T("Final, ", "Bitti, ") + local.ToString("d MMM", CultureInfo.CurrentCulture);
        string day = local.Date == DateTime.Today ? T("Today", "Bugün") : local.Date == DateTime.Today.AddDays(1) ? T("Tomorrow", "Yarın") : local.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        return day + " " + local.ToString("t", CultureInfo.CurrentCulture);
    }

    private static string Abbr(string name, string? abbreviation) => abbreviation is { Length: > 0 } a ? a : Ui.Short(name, 4);

    private void Render()
    {
        bool compact = Context.Variant == "compact" || Context.Globals.Compact;
        JsonObject view;
        var lines = new List<JsonObject?>();
        string leagueName = Leagues.First(l => l.Id == League).Name;
        if (IsF1)
        {
            var race = _f1.Next;
            string left = race is null ? "" : Ui.Span(race.Start - DateTime.UtcNow, Context.Globals.Turkish);
            view = View.Button(View.OpenPanel, compact
                ? View.Column(0, View.Text("F1", "body", "accent"), View.Text(race is null ? "–" : left, "caption", "dim"))
                : View.Row(6, View.Text("🏁", "title"), View.Column(0, View.Text(Ui.Short(race?.Name ?? _error ?? "Formula 1", 20), "body"),
                    View.Text(race is null ? (_loading ? "…" : T("No race left", "Yarış kalmadı")) : left, "caption", "dim"))));
            lines.Add(Ui.Header("Formula 1", _error ?? (race is null ? null : $"{race.Name}, {race.Start.ToLocalTime().ToString("ddd d MMM, t", CultureInfo.CurrentCulture)}")));
            if (_f1.Last is { } last)
            {
                lines.Add(View.Text(T("Last race: ", "Son yarış: ") + last.Name, "caption", "accent"));
                for (int p = 0; p < last.Podium.Count; p++) lines.Add(View.Text($"{p + 1}. {last.Podium[p]}", "body"));
            }
            if (_f1.Standings.Count > 0) lines.Add(View.Text(T("Championship", "Şampiyona"), "caption", "accent"));
            foreach (var s in _f1.Standings.Take(5))
                lines.Add(View.Row(8, View.Text($"{s.Position}.", "caption", "dim"), View.Text(Ui.Short(s.Driver, 24), "body"), View.Text(s.Points.ToString("0.#", CultureInfo.InvariantCulture), "caption", "accent")));
        }
        else
        {
            var followed = Followed;
            var featured = Featured(followed);
            string tone = featured?.State == MatchState.Live ? "accent" : "default";
            view = featured is null
                ? View.Button(View.OpenPanel, View.Column(0, View.Text("⚽", "body"), View.Text(_error is null ? (_loading ? "…" : T("No matches", "Maç yok")) : T("Offline", "Bağlantı yok"), "caption", "dim")))
                : compact
                    ? View.Button(View.OpenPanel, View.Column(0, View.Text(Score(featured), "body", tone), View.Text($"{Abbr(featured.Home, featured.HomeShort)} {Abbr(featured.Away, featured.AwayShort)}", "caption", "dim")))
                    : View.Button(View.OpenPanel, View.Column(0,
                        View.Row(6, View.Text(Abbr(featured.Home, featured.HomeShort), "body"), View.Text(Score(featured), "body", tone), View.Text(Abbr(featured.Away, featured.AwayShort), "body")),
                        View.Text(Ui.Short(When(featured), 22), "caption", featured.State == MatchState.Live ? "accent" : "dim")));
            lines.Add(Ui.Header(leagueName, _error ?? (Teams.Length == 0 ? T("The whole league", "Bütün lig") : string.Join(", ", Teams))));
            var shown = followed.Where(m => m.State != MatchState.Finished || m.Start > DateTime.UtcNow.AddDays(-3))
                .OrderBy(m => m.State == MatchState.Live ? 0 : 1).ThenBy(m => Math.Abs((m.Start - DateTime.UtcNow).TotalHours)).Take(8).OrderBy(m => m.Start);
            foreach (var m in shown)
                lines.Add(View.Row(8, View.Text(Ui.Short(m.HomeNick ?? m.Home, 16), "body"), View.Text(Score(m), "body", m.State == MatchState.Live ? "accent" : "default"),
                    View.Text(Ui.Short(m.AwayNick ?? m.Away, 16), "body"), View.Text(Ui.Short(When(m), 18), "caption", "dim")));
            if (!shown.Any() && _error is null) lines.Add(View.Text(_loading ? "…" : T("No matches this week", "Bu hafta maç yok"), "body", "dim"));
            lines.Add(View.Input("teams", string.Join(", ", Teams), T("Teams to follow, e.g. Galatasaray, Fenerbahçe", "Takip edilecek takımlar, ör. Galatasaray, Fenerbahçe")));
            lines.Add(Ui.Chip("alerts", T("Goal notifications", "Gol bildirimleri"), Alerts));
        }
        lines.Add(Ui.Chips(Leagues.Select((l, i) => Ui.Chip("league:" + i.ToString(CultureInfo.InvariantCulture), l.Name, l.Id == League)).Take(5)));
        lines.Add(Ui.Chips(Leagues.Select((l, i) => Ui.Chip("league:" + i.ToString(CultureInfo.InvariantCulture), l.Name, l.Id == League)).Skip(5)));
        Context.Show(view, compact ? 48 : 96, Ui.Panel(6, lines));
    }
}
