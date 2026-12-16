using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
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

public sealed class GitHubSettings : ObservableObject
{
    private bool _showReviews = true;

    /// <summary>Also list the pull requests waiting for the user's review.</summary>
    public bool ShowReviews { get => _showReviews; set => Set(ref _showReviews, value); }
}

/// <summary>Reads GitHub with the user's personal access token (Credential Manager, "DockHub/github").</summary>
public static class GitHubClient
{
    public const string SecretName = "github";

    private static readonly HttpClient Http = CreateClient();

    /// <summary>The token was saved or removed in the widget settings.</summary>
    public static event Action? TokenChanged;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public static string? Token => SecretStore.Get(SecretName);

    public static void SetToken(string? token)
    {
        SecretStore.Set(SecretName, token?.Trim());
        TokenChanged?.Invoke();
    }

    public sealed class Failure(int status) : Exception($"GitHub {status}")
    {
        public int Status { get; } = status;
    }

    private static async Task<string> SendAsync(HttpMethod method, string url, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await Http.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode) throw new Failure((int)response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellation);
    }

    public static Task<string> GetAsync(string url) => SendAsync(HttpMethod.Get, url);

    /// <summary>Marks every notification read.</summary>
    public static Task MarkAllReadAsync() => SendAsync(HttpMethod.Put, GitHubData.Api + "/notifications");

    /// <summary>The checks of a pull request's last commit; None when they can't be read.</summary>
    public static async Task<CheckState> ChecksAsync(GitHubPull pull)
    {
        try
        {
            string? sha = GitHubData.HeadSha(await GetAsync(GitHubData.PullUrl(pull.Repo, pull.Number)));
            return sha is null ? CheckState.None : GitHubData.Summarize(await GetAsync(GitHubData.CheckRunsUrl(pull.Repo, sha)));
        }
        catch (Exception ex) when (ex is Failure or HttpRequestException or TaskCanceledException)
        {
            return CheckState.None;
        }
    }

    public static string Problem(Exception ex) => ex is Failure f
        ? f.Status switch
        {
            401 => L.T("GitHub didn't accept the token."),
            403 => L.T("GitHub refused: the token lacks a scope, or the hourly limit was reached."),
            _ => L.T("Couldn't reach GitHub."),
        }
        : L.T("Couldn't reach GitHub.");
}

/// <summary>
/// GitHub (1.6): unread notifications, the user's open pull requests with the state of their checks, and the pull
/// requests waiting for their review. With a personal access token kept in Credential Manager.
/// </summary>
public sealed class GitHubWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 0 0 9.2,20.6 C9.6,20.7 9.8,20.4 9.8,20.2 V18.6 C7.3,19.1 6.8,17.4 6.8,17.4 C6.4,16.4 5.8,16.1 5.8,16.1 C5,15.6 5.9,15.6 5.9,15.6 C6.8,15.7 7.3,16.5 7.3,16.5 C8.1,17.9 9.4,17.5 9.9,17.3 C10,16.7 10.2,16.3 10.5,16.1 C8.5,15.9 6.4,15.1 6.4,11.6 C6.4,10.6 6.8,9.8 7.4,9.2 C7.3,9 7,8 7.5,6.8 C7.5,6.8 8.3,6.6 9.9,7.6 A8.6,8.6 0 0 1 14.1,7.6 C15.7,6.6 16.5,6.8 16.5,6.8 C17,8 16.7,9 16.6,9.2 C17.2,9.8 17.6,10.6 17.6,11.6 C17.6,15.1 15.5,15.9 13.5,16.1 C13.8,16.4 14.1,17 14.1,17.8 V20.2 C14.1,20.4 14.3,20.7 14.8,20.6 A9,9 0 0 0 12,3 Z";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly StackPanel _statusLayout;
    private readonly TextBlock _statusValue;
    private readonly TextBlock _statusCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private GitHubSettings _settings = new();
    private List<GitHubNotification> _notifications = new();
    private List<GitHubPull> _pulls = new();
    private List<GitHubPull> _reviews = new();
    private string? _error;
    private bool _loading;

    public GitHubWidget()
    {
        Background = Brushes.Transparent;
        _statusValue = WidgetUi.Text("TitleText", "-", 14);
        _statusCaption = WidgetUi.Text("CaptionText", "GitHub");
        _statusCaption.MaxWidth = 140;
        _statusCaption.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusLayout = new StackPanel { Name = "Layout_status", VerticalAlignment = VerticalAlignment.Center, Children = { _statusValue, _statusCaption } };

        var refresh = WidgetUi.IconButton("\uE72C", L.T("Refresh"), 28, 12);
        refresh.Click += (_, _) => _ = LoadAsync();
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Wide, "GitHub", null, refresh);
        Content = new Grid { Background = Brushes.Transparent, Children = { _statusLayout, _popup } };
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
            var now = DateTime.UtcNow;
            _notifications = new() { new("1", L.T("Add the assistant"), "acme/dock", "PullRequest", "review_requested", now.AddMinutes(-12), "https://github.com") };
            _pulls = new() { new GitHubPull("acme/dock", 42, L.T("Prayer times widget"), "https://github.com", false, now.AddHours(-2)) { Checks = CheckState.Success } };
            Render();
            return;
        }
        _settings = GetSettings<GitHubSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        GitHubClient.TokenChanged += OnTokenChanged;
        _timer.Start();
        PauseWhileAway(_timer, () => _ = LoadAsync());
        _ = LoadAsync();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        GitHubClient.TokenChanged -= OnTokenChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _ = LoadAsync();

    private void OnTokenChanged() => Dispatcher.BeginInvoke(() => _ = LoadAsync());

    private async Task LoadAsync()
    {
        if (_loading || IsPreview) return;
        if (string.IsNullOrEmpty(GitHubClient.Token))
        {
            _error = L.T("Add a GitHub token in the widget settings.");
            _notifications.Clear();
            _pulls.Clear();
            _reviews.Clear();
            Render();
            return;
        }
        _loading = true;
        try
        {
            var notifications = GitHubData.ParseNotifications(await GitHubClient.GetAsync(GitHubData.NotificationsUrl));
            var pulls = GitHubData.ParsePulls(await GitHubClient.GetAsync(GitHubData.MyPullsUrl));
            var reviews = _settings.ShowReviews ? GitHubData.ParsePulls(await GitHubClient.GetAsync(GitHubData.ReviewsUrl)) : new();
            // The checks of the five newest own pull requests: two requests each, every five minutes, well inside the limit.
            var checks = await Task.WhenAll(pulls.Take(5).Select(GitHubClient.ChecksAsync));
            for (int i = 0; i < checks.Length; i++) pulls[i] = pulls[i] with { Checks = checks[i] };
            (_notifications, _pulls, _reviews, _error) = (notifications, pulls, reviews, null);
        }
        catch (Exception ex) when (ex is GitHubClient.Failure or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _error = GitHubClient.Problem(ex);
            Log.Warn($"GitHub failed: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
        Render();
    }

    private void Render()
    {
        int unread = _notifications.Count;
        if (_error is not null && unread == 0 && _pulls.Count == 0)
        {
            _statusValue.Text = "GitHub";
            _statusCaption.Text = _error;
        }
        else
        {
            _statusValue.Text = unread == 0 ? L.T("All caught up") : L.T("{0} unread", unread);
            var parts = new List<string> { L.T("{0} open PRs", _pulls.Count) };
            if (_reviews.Count > 0) parts.Add(L.T("{0} to review", _reviews.Count));
            if (_pulls.Any(p => p.Checks == CheckState.Failure)) parts.Add(L.T("checks failing"));
            _statusCaption.Text = string.Join(" · ", parts);
        }
        ToolTip = _error ?? string.Join("\n", _notifications.Take(5).Select(n => $"{n.Repo}: {n.Title}"));
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private static void Open(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't open {url}: {ex.Message}");
        }
    }

    private static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1) return L.T("just now");
        if (span.TotalHours < 1) return L.T("{0} min ago", (int)span.TotalMinutes);
        if (span.TotalDays < 1) return L.T("{0} h ago", (int)span.TotalHours);
        return utc.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture);
    }

    private TextBlock Header(string text)
    {
        var header = WidgetUi.Text("CaptionText", text);
        header.Margin = new Thickness(4, 12, 0, 4);
        header.FontWeight = FontWeights.SemiBold;
        return header;
    }

    private Button Row(string title, string detail, string url, string? dotBrush = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (dotBrush is not null)
        {
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 5, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            dot.SetResourceReference(Border.BackgroundProperty, dotBrush);
            grid.Children.Add(dot);
        }
        var text = new StackPanel();
        var name = WidgetUi.Text("TitleText", title, 12.5);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(name);
        text.Children.Add(WidgetUi.Text("CaptionText", detail));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button { Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 4, 6, 4), Cursor = System.Windows.Input.Cursors.Hand };
        button.SetResourceReference(StyleProperty, "GhostButton");
        button.Click += (_, _) => Open(url);
        return button;
    }

    private static string CheckBrush(CheckState state) => state switch
    {
        CheckState.Success => "AccentGreenBrush",
        CheckState.Failure => "AccentRedBrush",
        CheckState.Pending => "AccentYellowBrush",
        _ => "TextTertiaryBrush",
    };

    private static string CheckName(CheckState state) => state switch
    {
        CheckState.Success => L.T("checks passed"),
        CheckState.Failure => L.T("checks failing"),
        CheckState.Pending => L.T("checks running"),
        _ => L.T("no checks"),
    };

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (string.IsNullOrEmpty(GitHubClient.Token) && !IsPreview)
        {
            _panel.Children.Add(WidgetUi.EmptyState("\uE8D7", L.T("Add a GitHub token"),
                L.T("A classic personal access token with the notifications and repo scopes. It stays in Credential Manager."),
                L.T("Open widget settings"), OpenSettings));
            return;
        }
        if (_error is not null) _panel.Children.Add(WidgetUi.Note(_error));

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 0) };
        var header = Header(_notifications.Count == 0 ? L.T("No unread notifications") : L.T("{0} unread", _notifications.Count));
        top.Children.Add(header);
        if (_notifications.Count > 0 && !IsPreview)
        {
            var read = new Button { Content = L.T("Mark all read"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            read.Click += async (_, _) =>
            {
                try
                {
                    await GitHubClient.MarkAllReadAsync();
                    _notifications.Clear();
                    Render();
                }
                catch (Exception ex) when (ex is GitHubClient.Failure or HttpRequestException or TaskCanceledException)
                {
                    _error = GitHubClient.Problem(ex);
                    Render();
                }
            };
            DockPanel.SetDock(read, System.Windows.Controls.Dock.Right);
            top.Children.Insert(0, read);
        }
        _panel.Children.Add(top);
        foreach (var n in _notifications.Take(8))
            _panel.Children.Add(Row(n.Title, $"{n.Repo} · {Ago(n.Updated)}", n.Url));

        _panel.Children.Add(Header(L.T("My pull requests")));
        if (_pulls.Count == 0) _panel.Children.Add(WidgetUi.Note(L.T("No open pull requests.")));
        foreach (var p in _pulls.Take(6))
            _panel.Children.Add(Row(p.Title, $"{p.Repo}#{p.Number} · {CheckName(p.Checks)}{(p.Draft ? " · " + L.T("draft") : "")}", p.Url, CheckBrush(p.Checks)));

        if (_settings.ShowReviews && _reviews.Count > 0)
        {
            _panel.Children.Add(Header(L.T("Waiting for your review")));
            foreach (var p in _reviews.Take(6))
                _panel.Children.Add(Row(p.Title, $"{p.Repo}#{p.Number} · {Ago(p.Updated)}", p.Url));
        }
    }

    private void OpenSettings()
    {
        ClosePopup(_popup);
        App.Instance.ShowSettings("items", Item.Id);
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, _pulls.Any(p => p.Checks == CheckState.Failure) ? "AccentRedBrush" : "TextPrimaryBrush");
        tile.Text = _notifications.Count > 0 ? _notifications.Count.ToString(CultureInfo.CurrentCulture) : null;
    }

    public static FrameworkElement SettingsView(GitHubSettings settings)
    {
        var panel = new StackPanel();
        var token = new PasswordBox { Width = 240 };
        bool saved = !string.IsNullOrEmpty(GitHubClient.Token);
        token.ToolTip = saved ? L.T("Saved. Type to replace it, or clear it to remove it.") : null;
        var status = WidgetUi.Text("CaptionText", saved ? L.T("A token is saved.") : "");
        var save = new Button { Content = L.T("Save"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        save.Click += (_, _) =>
        {
            GitHubClient.SetToken(token.Password);
            status.Text = string.IsNullOrWhiteSpace(token.Password) ? L.T("Token removed.") : L.T("A token is saved.");
            token.Password = "";
        };
        var link = new Button { Content = L.T("Create a token"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        link.Click += (_, _) => Open(GitHubData.NewTokenUrl);
        panel.Children.Add(new SettingRow
        {
            Header = L.T("Personal access token"),
            Description = L.T("A classic token with the notifications and repo scopes. Kept in Credential Manager, never in DockHub's settings file."),
            Content = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { token, save, link } }, status } },
        });
        var reviews = new CheckBox();
        reviews.SetResourceReference(StyleProperty, "ToggleSwitch");
        reviews.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(GitHubSettings.ShowReviews)) { Source = settings });
        panel.Children.Add(new SettingRow { Header = L.T("Review requests"), Description = L.T("Also list the pull requests waiting for your review."), Content = reviews });
        return panel;
    }
}
