using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Dev;
using DockHub.Core.Protocol;
using DockHub.Core.Settings;

namespace DockHub.Widgets.BuiltIn;

/// <summary>
/// Widget tokens in Windows Credential Manager under "DockHub/&lt;name&gt;", where 1.x keeps them: never in
/// config.json, a backup or sync. Tests keep them in memory.
/// </summary>
public static class Secrets
{
    private const string Prefix = "DockHub/";
    private const int Generic = 1, LocalMachine = 2;
    private static readonly Dictionary<string, string> Memory = [];

    /// <summary>Tests: secrets in memory instead of Credential Manager.</summary>
    public static bool InMemory { get; set; } = !OperatingSystem.IsWindows();

    public static string? Get(string name)
    {
        if (InMemory) lock (Memory) return Memory.GetValueOrDefault(name);
        if (!CredRead(Prefix + name, Generic, 0, out nint pointer)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(pointer);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == 0) return null;
            return Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public static void Set(string name, string? value)
    {
        value = value?.Trim();
        if (InMemory)
        {
            lock (Memory)
            {
                if (string.IsNullOrEmpty(value)) Memory.Remove(name);
                else Memory[name] = value;
            }
            return;
        }
        if (string.IsNullOrEmpty(value))
        {
            CredDelete(Prefix + name, Generic, 0);
            return;
        }
        byte[] blob = Encoding.Unicode.GetBytes(value);
        nint buffer = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, buffer, blob.Length);
            var cred = new Credential
            {
                Type = Generic,
                TargetName = Prefix + name,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = buffer,
                Persist = LocalMachine,
                UserName = "DockHub",
            };
            CredWrite(ref cred, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out nint credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);
}

internal static class Web
{
    /// <summary>A browser for a web page; nothing else is opened.</summary>
    public static void Open(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public static HttpClient Client(TimeSpan timeout)
    {
        var client = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Net.Agent);
        return client;
    }

    /// <summary>Tests: answers for requests that carry a token (method, address, body) instead of the network.</summary>
    public static Func<HttpMethod, string, string?, (int Status, string Body)>? Fake { get; set; }

    public static async Task<(int Status, string Body)> Send(HttpClient http, HttpMethod method, string url, string token, string? body = null, string accept = "application/json")
    {
        if (Fake is { } fake) return fake(method, url, body);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd(accept);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }
}

/// <summary>
/// 1.x's "github" (showReviews): notifications, your open pull requests with their checks, and the reviews asked of
/// you, with a personal access token in Credential Manager ("DockHub/github").
/// </summary>
public sealed class GitHubWidget : Widget
{
    private const string SecretName = "github";
    private static readonly HttpClient Http = Web.Client(TimeSpan.FromSeconds(20));
    private List<GitHubNotification> _notes = [];
    private List<GitHubPull> _mine = [], _reviews = [];
    private string? _error;
    private bool _loading;
    private readonly List<string> _links = [];

    /// <summary>Actions are short words: a link is pressed by its number in this list.</summary>
    private string Link(string url)
    {
        _links.Add(url);
        return "open:" + (_links.Count - 1).ToString(CultureInfo.InvariantCulture);
    }

    private bool ShowReviews => Context.Settings.GetBool("showReviews", true);

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromMinutes(3), Refresh);
    }

    private async Task<string> Get(string token, string url)
    {
        var (status, body) = await Web.Send(Http, HttpMethod.Get, url, token, accept: "application/vnd.github+json").ConfigureAwait(false);
        return status switch
        {
            200 => body,
            401 => throw new UnauthorizedAccessException(),
            _ => throw new HttpRequestException("GitHub " + status),
        };
    }

    private void Refresh()
    {
        if (_loading || Secrets.Get(SecretName) is not { Length: > 0 } token) { Render(); return; }
        _loading = true;
        bool reviews = ShowReviews;
        Context.Run(async () =>
        {
            var notes = GitHubData.ParseNotifications(await Get(token, GitHubData.NotificationsUrl).ConfigureAwait(false));
            var mine = GitHubData.ParsePulls(await Get(token, GitHubData.MyPullsUrl).ConfigureAwait(false));
            var asked = reviews ? GitHubData.ParsePulls(await Get(token, GitHubData.ReviewsUrl).ConfigureAwait(false)) : [];
            // The checks of the newest few of your own.
            for (int i = 0; i < Math.Min(5, mine.Count); i++)
            {
                try
                {
                    if (GitHubData.HeadSha(await Get(token, GitHubData.PullUrl(mine[i].Repo, mine[i].Number)).ConfigureAwait(false)) is { } sha)
                        mine[i] = mine[i] with { Checks = GitHubData.Summarize(await Get(token, GitHubData.CheckRunsUrl(mine[i].Repo, sha)).ConfigureAwait(false)) };
                }
                catch (HttpRequestException) { }
            }
            return (notes, mine, asked);
        }, result =>
        {
            _loading = false;
            (_notes, _mine, _reviews) = result;
            _error = null;
            Render();
        }, e =>
        {
            _loading = false;
            _error = e is UnauthorizedAccessException ? T("GitHub refused the token", "GitHub anahtarı kabul etmedi") : T("GitHub couldn't be reached", "GitHub'a ulaşılamadı");
            Render();
        });
    }

    public override void OnInput(string action, string text)
    {
        if (action != "token" || text.Trim().Length < 20) return;
        Secrets.Set(SecretName, text);
        Refresh();
    }

    public override void OnAction(string action)
    {
        switch (action)
        {
            case "new-token": Web.Open(GitHubData.NewTokenUrl); break;
            case "sign-out":
                Secrets.Set(SecretName, null);
                _notes = [];
                _mine = _reviews = [];
                Render();
                break;
            case "reviews":
                Context.Settings["showReviews"] = !ShowReviews;
                Context.SaveSettings();
                Refresh();
                break;
            default:
                if (action.StartsWith("open:", StringComparison.Ordinal) && int.TryParse(action[5..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _links.Count)
                    Web.Open(_links[i]);
                break;
        }
    }

    private static (int Glyph, string Tone) Check(CheckState state) => state switch
    {
        CheckState.Success => (0xE73E, "good"),
        CheckState.Failure => (0xE711, "bad"),
        CheckState.Pending => (0xE916, "warn"),
        _ => (0xE9AE, "dim"),
    };

    private void Render()
    {
        bool signedIn = Secrets.Get(SecretName) is { Length: > 0 };
        _links.Clear();
        int count = _notes.Count + (ShowReviews ? _reviews.Count : 0);
        bool failing = _mine.Any(p => p.Checks == CheckState.Failure);
        string tone = !signedIn || _error is not null ? "dim" : failing ? "bad" : count > 0 ? "accent" : "default";
        var view = View.Button(View.OpenPanel, Context.Globals.Compact
            ? View.Column(0, View.Glyph(0xE943, 16, tone), View.Text(signedIn ? count.ToString(CultureInfo.InvariantCulture) : "–", "caption", tone))
            : View.Row(6, View.Glyph(0xE943, 16, tone), View.Text(!signedIn ? "GitHub" : count.ToString(CultureInfo.InvariantCulture), "body", tone)));
        var lines = new List<JsonObject?> { Ui.Header("GitHub", _error ?? (signedIn ? null : T("Sign in with a personal access token", "Kişisel erişim anahtarıyla bağlanın"))) };
        if (!signedIn)
        {
            lines.Add(View.Wrap(T("The token stays in Windows Credential Manager, never in DockHub's settings.", "Anahtar Windows Kimlik Bilgisi Yöneticisi'nde kalır, DockHub'ın ayarlarına yazılmaz."), "dim"));
            lines.Add(View.Input("token", "", T("Paste a token (ghp_…)", "Bir anahtar yapıştırın (ghp_…)")));
            lines.Add(Ui.Chip("new-token", T("Make a token on GitHub", "GitHub'da anahtar oluştur"), true));
        }
        else
        {
            if (_mine.Count > 0) lines.Add(View.Text(T("Your pull requests", "Çekme istekleriniz"), "caption", "accent"));
            foreach (var p in _mine.Take(5))
            {
                var (glyph, ctone) = Check(p.Checks);
                lines.Add(View.Button(Link(p.Url), View.Row(8, View.Glyph(glyph, 12, ctone), View.Text(Ui.Short(p.Title, 36), "body", p.Draft ? "dim" : "default"), View.Text($"{p.Repo.Split('/')[^1]}#{p.Number}", "caption", "dim"))));
            }
            if (ShowReviews && _reviews.Count > 0) lines.Add(View.Text(T("Reviews asked of you", "Sizden istenen incelemeler"), "caption", "accent"));
            if (ShowReviews)
                foreach (var p in _reviews.Take(5))
                    lines.Add(View.Button(Link(p.Url), View.Row(8, View.Text(Ui.Short(p.Title, 38), "body"), View.Text($"{p.Repo.Split('/')[^1]}#{p.Number}", "caption", "dim"))));
            if (_notes.Count > 0) lines.Add(View.Text(T("Notifications", "Bildirimler"), "caption", "accent"));
            foreach (var n in _notes.Take(6))
                lines.Add(View.Button(Link(n.Url), View.Row(8, View.Text(Ui.Short(n.Title, 38), "body"), View.Text(n.Repo.Split('/')[^1], "caption", "dim"))));
            if (_notes.Count == 0 && _mine.Count == 0 && _reviews.Count == 0 && _error is null) lines.Add(View.Text(T("All caught up", "Hepsi tamam"), "body", "dim"));
            lines.Add(Ui.Chips([Ui.Chip("reviews", T("Reviews", "İncelemeler"), ShowReviews), Ui.Chip("sign-out", T("Sign out", "Çıkış"), false)]));
        }
        Context.Show(view, Context.Globals.Compact ? 48 : 70, Ui.Panel(6, lines));
    }
}

/// <summary>
/// 1.x's "home-assistant" (url, favorite, entities): the favorite's state on the dock, a tap toggles or runs it; the
/// panel has the chosen entities. The long-lived token is in Credential Manager ("DockHub/homeassistant").
/// </summary>
public sealed class HomeAssistantWidget : Widget
{
    private const string SecretName = "homeassistant";
    private static readonly HttpClient Http = Web.Client(TimeSpan.FromSeconds(10));
    private Dictionary<string, HaEntity> _states = [];
    private List<HaEntity> _all = [];
    private string? _error;
    private string _filter = "";
    private readonly List<string> _ids = [];

    /// <summary>Entity ids have dots, which actions can't: an entity is pressed by its number in this list.</summary>
    private string Key(string verb, string id)
    {
        int i = _ids.IndexOf(id);
        if (i < 0)
        {
            _ids.Add(id);
            i = _ids.Count - 1;
        }
        return verb + ":" + i.ToString(CultureInfo.InvariantCulture);
    }

    private string BaseUrl => HomeAssistantData.NormalizeUrl(Context.Settings.GetString("url"));
    private string Favorite => Context.Settings.GetString("favorite") ?? "";
    private List<string> Entities => [.. (Context.Settings.GetString("entities") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public override void Start()
    {
        Render();
        Refresh();
        Context.Every(TimeSpan.FromSeconds(30), Refresh);
    }

    private void Refresh()
    {
        string url = BaseUrl;
        if (url.Length == 0 || Secrets.Get(SecretName) is not { Length: > 0 } token) { Render(); return; }
        Context.Run(async () =>
        {
            var (status, body) = await Web.Send(Http, HttpMethod.Get, HomeAssistantData.StatesUrl(url), token).ConfigureAwait(false);
            if (status == 401) throw new UnauthorizedAccessException();
            if (status != 200) throw new HttpRequestException("Home Assistant " + status);
            return HomeAssistantData.ParseStates(body);
        }, all =>
        {
            _all = all;
            _states = all.ToDictionary(e => e.Id);
            _error = null;
            Render();
        }, e =>
        {
            _error = e is UnauthorizedAccessException ? T("Home Assistant refused the token", "Home Assistant anahtarı kabul etmedi") : T("Home Assistant couldn't be reached", "Home Assistant'a ulaşılamadı");
            Render();
        });
    }

    private void Tap(string id)
    {
        if (!_states.TryGetValue(id, out var entity) || !HomeAssistantData.CanTap(id) || Secrets.Get(SecretName) is not { } token) return;
        var (domain, service) = HomeAssistantData.TapService(entity);
        string url = BaseUrl;
        Context.Run(() => Web.Send(Http, HttpMethod.Post, HomeAssistantData.ServiceUrl(url, domain, service), token, HomeAssistantData.ServiceBody(id)), _ => Refresh(), _ => Refresh());
    }

    public override void OnAction(string action)
    {
        int colon = action.IndexOf(':');
        string? id = colon > 0 && int.TryParse(action[(colon + 1)..], CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _ids.Count ? _ids[i] : null;
        if (action == "favorite-tap" && Favorite.Length > 0) Tap(Favorite);
        else if (action.StartsWith("tap:", StringComparison.Ordinal) && id is not null) Tap(id);
        else if (action.StartsWith("star:", StringComparison.Ordinal) && id is not null)
        {
            Context.Settings["favorite"] = id;
            Context.SaveSettings();
            Render();
        }
        else if ((action.StartsWith("add:", StringComparison.Ordinal) || action.StartsWith("drop:", StringComparison.Ordinal)) && id is not null)
        {
            var list = Entities;
            if (action[0] == 'a' && !list.Contains(id)) list.Add(id);
            else list.Remove(id);
            Context.Settings["entities"] = string.Join(", ", list);
            Context.SaveSettings();
            Render();
        }
        else if (action == "sign-out")
        {
            Secrets.Set(SecretName, null);
            Render();
        }
    }

    public override void OnInput(string action, string text)
    {
        switch (action)
        {
            case "url" when HomeAssistantData.NormalizeUrl(text) is { Length: > 0 } url:
                Context.Settings["url"] = url;
                Context.SaveSettings();
                Refresh();
                break;
            case "token" when text.Trim().Length > 20:
                Secrets.Set(SecretName, text);
                Refresh();
                break;
            case "find":
                _filter = text.Trim();
                Render();
                break;
        }
    }

    private string Value(HaEntity e) => HomeAssistantData.ValueText(e, CultureInfo.CurrentCulture) switch
    {
        "on" => T("On", "Açık"),
        "off" => T("Off", "Kapalı"),
        "open" => T("Open", "Açık"),
        "closed" => T("Closed", "Kapalı"),
        "locked" => T("Locked", "Kilitli"),
        "unlocked" => T("Unlocked", "Kilit açık"),
        "unavailable" => T("Unavailable", "Ulaşılamıyor"),
        string s => s,
    };

    private JsonObject Row(HaEntity e, bool chosen) => View.Row(8,
        View.Button(HomeAssistantData.CanTap(e.Id) ? Key("tap", e.Id) : View.OpenPanel, View.Row(8,
            View.Glyph(HomeAssistantData.IsActive(e) ? 0xEA80 : 0xE7E8, 14, HomeAssistantData.IsUnavailable(e) ? "dim" : HomeAssistantData.IsActive(e) ? "accent" : "default"),
            View.Text(Ui.Short(e.Name, 26), "body"), View.Text(Value(e), "caption", "dim"))),
        View.Button(Key("star", e.Id), View.Glyph(e.Id == Favorite ? 0xE735 : 0xE734, 12, e.Id == Favorite ? "accent" : "dim")),
        View.Button(Key(chosen ? "drop" : "add", e.Id), View.Glyph(chosen ? 0xE738 : 0xE710, 12, "dim")));

    private void Render()
    {
        bool ready = BaseUrl.Length > 0 && Secrets.Get(SecretName) is { Length: > 0 };
        var fav = _states.GetValueOrDefault(Favorite);
        string tone = fav is null ? "dim" : HomeAssistantData.IsActive(fav) ? "accent" : "default";
        var view = fav is null
            ? View.Button(View.OpenPanel, View.Column(0, View.Glyph(0xE80F, 16, ready ? "default" : "dim"), Context.Globals.Compact ? null : View.Text(ready ? T("Pick", "Seçin") : T("Set up", "Kurun"), "caption", "dim")))
            : View.Row(6, View.Button("favorite-tap", View.Glyph(HomeAssistantData.IsActive(fav) ? 0xEA80 : 0xE7E8, 16, tone)),
                Context.Globals.Compact ? null : View.Button(View.OpenPanel, View.Column(0, View.Text(Ui.Short(fav.Name, 14), "caption"), View.Text(Value(fav), "caption", tone))));
        var lines = new List<JsonObject?> { Ui.Header("Home Assistant", _error ?? (BaseUrl.Length > 0 ? BaseUrl : null)) };
        if (BaseUrl.Length == 0) lines.Add(View.Input("url", "", T("Address, e.g. homeassistant.local:8123", "Adres, ör. homeassistant.local:8123")));
        else if (!ready)
        {
            lines.Add(View.Wrap(T("Make a long-lived access token on your profile page in Home Assistant. It stays in Windows Credential Manager.",
                "Home Assistant'ta profil sayfanızdan uzun ömürlü bir erişim anahtarı oluşturun. Anahtar Windows Kimlik Bilgisi Yöneticisi'nde kalır."), "dim"));
            lines.Add(View.Input("token", "", T("Paste the token", "Anahtarı yapıştırın")));
        }
        else
        {
            var chosen = Entities.Select(_states.GetValueOrDefault).OfType<HaEntity>().ToList();
            foreach (var e in chosen.Take(10)) lines.Add(Row(e, true));
            lines.Add(View.Input("find", "", T("Find a device or sensor", "Bir cihaz ya da sensör bulun")));
            if (_filter.Length > 0)
                foreach (var e in HomeAssistantData.Choosable(_all, _filter).Where(e => !chosen.Contains(e)).Take(6)) lines.Add(Row(e, false));
            lines.Add(Ui.Chip("sign-out", T("Forget the token", "Anahtarı unut"), false));
        }
        Context.Show(view, fav is null || Context.Globals.Compact ? 48 : 120, Ui.Panel(6, lines));
    }
}
