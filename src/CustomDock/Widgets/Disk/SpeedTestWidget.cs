using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

/// <summary>One finished speed test.</summary>
public sealed record SpeedResult(DateTime At, double Download, double Upload, double Ping, double Jitter);

public sealed class SpeedHistory
{
    public List<SpeedResult> Results { get; set; } = new();
}

/// <summary>
/// The internet speed test against speed.cloudflare.com (no key): ping and jitter from small requests, then downloads
/// and uploads that grow until each takes about a second. One test at a time for every widget.
/// </summary>
public static class SpeedTest
{
    public enum Phase { Idle, Ping, Download, Upload }

    private const string Base = "https://speed.cloudflare.com/";
    private const string HistoryFile = "speedtest-history";
    private const int MaxHistory = 20;
    private static readonly TimeSpan DownloadTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan UploadTime = TimeSpan.FromSeconds(6);

    private static readonly HttpClient Http = CreateClient();
    private static SpeedHistory? s_history;
    private static CancellationTokenSource? s_cancel;

    public static Phase Current { get; private set; }
    public static bool Running => Current != Phase.Idle;

    /// <summary>The speed measured so far in the running phase, in Mbps (or the ping in ms).</summary>
    public static double Live { get; private set; }

    public static string? Error { get; private set; }

    public static event Action? Changed;

    private static SpeedHistory Store => s_history ??= JsonStore.LoadData<SpeedHistory>(HistoryFile);

    public static IReadOnlyList<SpeedResult> History => Store.Results;

    public static SpeedResult? Last => History.Count > 0 ? History[^1] : null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DockHub (+https://github.com/sametgurtuna/DockHub)");
        return client;
    }

    private static void Set(Phase phase, double live)
    {
        Current = phase;
        Live = live;
        Changed?.Invoke();
    }

    public static void Cancel() => s_cancel?.Cancel();

    public static async Task RunAsync()
    {
        if (Running) return;
        s_cancel = new CancellationTokenSource();
        var token = s_cancel.Token;
        Error = null;
        try
        {
            Set(Phase.Ping, 0);
            var pings = new List<double>();
            for (int i = 0; i < 11; i++)
            {
                var watch = Stopwatch.StartNew();
                using (var response = await Http.GetAsync(Base + "__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, token))
                    response.EnsureSuccessStatusCode();
                // The first request also opens the connection.
                if (i > 0) pings.Add(watch.Elapsed.TotalMilliseconds);
                if (pings.Count > 0) Set(Phase.Ping, SpeedTestMath.Median(pings));
            }
            double ping = SpeedTestMath.Median(pings);
            double jitter = SpeedTestMath.Jitter(pings);
            double overhead = ping / 1000;

            Set(Phase.Download, 0);
            double download = await MeasureAsync(DownloadTime, 100_000, 100_000_000, overhead, async (size, t) =>
            {
                using var response = await Http.GetAsync(Base + "__down?bytes=" + size.ToString(CultureInfo.InvariantCulture), HttpCompletionOption.ResponseHeadersRead, t);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(t);
                await stream.CopyToAsync(Stream.Null, t);
            }, Phase.Download, token);

            Set(Phase.Upload, 0);
            double upload = await MeasureAsync(UploadTime, 100_000, 50_000_000, overhead, async (size, t) =>
            {
                using var content = new ByteArrayContent(new byte[size]);
                using var response = await Http.PostAsync(Base + "__up", content, t);
                response.EnsureSuccessStatusCode();
            }, Phase.Upload, token);

            var result = new SpeedResult(DateTime.Now, download, upload, ping, jitter);
            var history = Store;
            history.Results.Add(result);
            if (history.Results.Count > MaxHistory) history.Results.RemoveRange(0, history.Results.Count - MaxHistory);
            JsonStore.SaveData(HistoryFile, history);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopped by the user.
        }
        catch (Exception ex)
        {
            Error = L.T("The test couldn't reach speed.cloudflare.com.");
            Log.Debug($"Speed test failed: {ex.Message}");
        }
        finally
        {
            s_cancel?.Dispose();
            s_cancel = null;
            Set(Phase.Idle, 0);
        }
    }

    private static async Task<double> MeasureAsync(TimeSpan budget, long first, long max, double overhead,
        Func<int, CancellationToken, Task> transfer, Phase phase, CancellationToken token)
    {
        var transfers = new List<(long Bytes, double Seconds)>();
        var total = Stopwatch.StartNew();
        long size = first;
        while (total.Elapsed < budget)
        {
            var watch = Stopwatch.StartNew();
            await transfer((int)size, token);
            double seconds = Math.Max(0.001, watch.Elapsed.TotalSeconds - overhead);
            transfers.Add((size, seconds));
            Set(phase, SpeedTestMath.Speed(transfers));
            size = SpeedTestMath.NextSize(size, seconds, max);
        }
        return SpeedTestMath.Speed(transfers);
    }

    /// <summary>"245" or "8.4" (one decimal below 10).</summary>
    public static string Format(double mbps) =>
        mbps < 10 ? mbps.ToString("0.0", CultureInfo.CurrentCulture) : Math.Round(mbps).ToString(CultureInfo.CurrentCulture);
}

/// <summary>Internet speed: the last result on the dock; the panel starts a test and keeps the last ones.</summary>
public sealed class SpeedTestWidget : WidgetBase
{
    public const string Icon = "M12,14 L16,9 M3.5,17 A9,9 0 1 1 20.5,17 M12,14 m-1.2,0 a1.2,1.2 0 1 0 2.4,0 a1.2,1.2 0 1 0 -2.4,0";

    private readonly StackPanel _numberLayout;
    private readonly TextBlock _numberValue;
    private readonly TextBlock _numberCaption;
    private readonly StackPanel _detailsLayout;
    private readonly TextBlock _detailsDown;
    private readonly TextBlock _detailsUp;
    private readonly TextBlock _detailsPing;
    private readonly Popup _popup;
    private readonly StackPanel _panel;

    public SpeedTestWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        _numberCaption = WidgetUi.Text("CaptionText", "Mbps");
        _numberValue = WidgetUi.Text("TitleText", "-", 15);
        _numberLayout = new StackPanel { Name = "Layout_number", VerticalAlignment = VerticalAlignment.Center, Children = { _numberCaption, _numberValue } };

        StackPanel Column(string caption, out TextBlock value)
        {
            value = WidgetUi.Text("TitleText", "-", 14);
            return new StackPanel { Margin = new Thickness(0, 0, 12, 0), Children = { WidgetUi.Text("CaptionText", caption), value } };
        }
        _detailsLayout = new StackPanel
        {
            Name = "Layout_details",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Column("↓ Mbps", out _detailsDown), Column("↑ Mbps", out _detailsUp), Column("Ping", out _detailsPing) },
        };
        ((FrameworkElement)_detailsLayout.Children[2]).Margin = new Thickness(0);

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Internet speed"), null);
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { _numberLayout, _detailsLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
    }

    protected override void OnAttached()
    {
        if (!IsPreview) SpeedTest.Changed += OnChanged;
        Render();
    }

    protected override void OnDetached() => SpeedTest.Changed -= OnChanged;

    private void OnChanged() => Dispatcher.BeginInvoke(() =>
    {
        Render();
        if (_popup.IsOpen) BuildPanel();
    });

    protected override void OnVariantChanged()
    {
        ShowLayout(_numberLayout, _detailsLayout);
        Render();
    }

    private SpeedResult? Shown => IsPreview ? new SpeedResult(DateTime.Now, 245, 38, 12, 2) : SpeedTest.Last;

    private void Render()
    {
        var last = Shown;
        if (SpeedTest.Running && !IsPreview)
        {
            string live = SpeedTest.Current == SpeedTest.Phase.Ping ? "…" : SpeedTest.Format(SpeedTest.Live);
            _numberCaption.Text = SpeedTest.Current switch
            {
                SpeedTest.Phase.Download => "↓ Mbps",
                SpeedTest.Phase.Upload => "↑ Mbps",
                _ => "Ping",
            };
            _numberValue.Text = live;
            if (SpeedTest.Current == SpeedTest.Phase.Download) _detailsDown.Text = live;
            if (SpeedTest.Current == SpeedTest.Phase.Upload) _detailsUp.Text = live;
            if (SpeedTest.Current == SpeedTest.Phase.Ping) _detailsPing.Text = SpeedTest.Live > 0 ? Math.Round(SpeedTest.Live).ToString(CultureInfo.CurrentCulture) : "…";
        }
        else
        {
            _numberCaption.Text = "↓ Mbps";
            _numberValue.Text = last is null ? "-" : SpeedTest.Format(last.Download);
            _detailsDown.Text = last is null ? "-" : SpeedTest.Format(last.Download);
            _detailsUp.Text = last is null ? "-" : SpeedTest.Format(last.Upload);
            _detailsPing.Text = last is null ? "-" : Math.Round(last.Ping).ToString(CultureInfo.CurrentCulture);
        }
        ToolTip = last is null
            ? L.T("Click to test your internet speed.")
            : L.T("Download {0} Mbps, upload {1} Mbps, ping {2} ms ({3})", SpeedTest.Format(last.Download), SpeedTest.Format(last.Upload),
                Math.Round(last.Ping), last.At.ToString("g", CultureInfo.CurrentCulture));
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var last = Shown;
        if (SpeedTest.Running)
        {
            string phase = SpeedTest.Current switch
            {
                SpeedTest.Phase.Ping => L.T("Measuring ping…"),
                SpeedTest.Phase.Download => L.T("Measuring download…"),
                _ => L.T("Measuring upload…"),
            };
            _panel.Children.Add(WidgetUi.Text("CaptionText", phase));
            string value = SpeedTest.Current == SpeedTest.Phase.Ping
                ? (SpeedTest.Live > 0 ? $"{Math.Round(SpeedTest.Live)} ms" : "…")
                : $"{SpeedTest.Format(SpeedTest.Live)} Mbps";
            var big = WidgetUi.Text("TitleText", value, 28);
            big.Margin = new Thickness(0, 2, 0, 8);
            _panel.Children.Add(big);
            _panel.Children.Add(WidgetUi.Buttons((L.T("Stop"), SpeedTest.Cancel)));
            return;
        }
        if (last is not null)
        {
            _panel.Children.Add(WidgetUi.InfoRow(L.T("Download"), $"{SpeedTest.Format(last.Download)} Mbps", "AccentGreenBrush"));
            _panel.Children.Add(WidgetUi.InfoRow(L.T("Upload"), $"{SpeedTest.Format(last.Upload)} Mbps", "AccentBlueBrush"));
            _panel.Children.Add(WidgetUi.InfoRow("Ping", $"{Math.Round(last.Ping)} ms"));
            _panel.Children.Add(WidgetUi.InfoRow("Jitter", $"{Math.Round(last.Jitter, 1).ToString(CultureInfo.CurrentCulture)} ms"));
            _panel.Children.Add(WidgetUi.InfoRow(L.T("Tested"), last.At.ToString("g", CultureInfo.CurrentCulture), "TextSecondaryBrush"));
        }
        else
        {
            _panel.Children.Add(WidgetUi.EmptyState("", L.T("No test yet"), L.T("A test moves about 100 MB or less and takes around 15 seconds.")));
        }
        if (SpeedTest.Error is { } error) _panel.Children.Add(WidgetUi.Note(error));

        var older = IsPreview ? Array.Empty<SpeedResult>() : SpeedTest.History.Reverse().Skip(1).Take(5).ToArray();
        if (older.Length > 0)
        {
            var header = WidgetUi.Text("CaptionText", L.T("Earlier tests"));
            header.Margin = new Thickness(0, 10, 0, 2);
            _panel.Children.Add(header);
            foreach (var result in older)
                _panel.Children.Add(WidgetUi.InfoRow(result.At.ToString("g", CultureInfo.CurrentCulture),
                    $"↓ {SpeedTest.Format(result.Download)}  ↑ {SpeedTest.Format(result.Upload)}  {Math.Round(result.Ping)} ms", "TextSecondaryBrush"));
        }
        _panel.Children.Add(WidgetUi.Note(L.T("Measured with speed.cloudflare.com.")));
        _panel.Children.Add(WidgetUi.Buttons((last is null ? L.T("Start test") : L.T("Test again"), () =>
        {
            if (IsPreview) return;
            _ = SpeedTest.RunAsync();
            BuildPanel();
        })));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, SpeedTest.Running ? "AccentBlueBrush" : "TextPrimaryBrush");
        var last = Shown;
        tile.Text = SpeedTest.Running && SpeedTest.Current != SpeedTest.Phase.Ping ? SpeedTest.Format(SpeedTest.Live)
            : last is null ? null : SpeedTest.Format(last.Download);
    }
}
