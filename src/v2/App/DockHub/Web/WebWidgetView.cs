using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Design;
using DockHub.Core.Diagnostics;
using DockHub.Core.Media;
using DockHub.Core.Settings;
using DockHub.Core.WebWidgets;
using DockHub.Platform;
using DockHub.UI.Design;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace DockHub.Web;

/// <summary>
/// One of 1.x's HTML widgets on the dock, the top bar or the desktop: its page in a transparent WebView2, served from its
/// folder in %AppData%\DockHub\widgets, reaching only the hosts it declared and the window.dockhub API. The settings are
/// the item's in config.json and the storage its file in the data folder, both as 1.x keeps them.
/// </summary>
internal sealed class WebWidgetView
{
    public const double PageHeight = 44;
    private const int MaxStorageBytes = 256 * 1024;

    private readonly AppHost _host;
    private readonly string _id, _type;
    private readonly HashSet<string> _activities = [];
    private WebWidgetManifest _manifest;
    private WebView2? _web;
    private JsonObject _values = [];
    private string? _size;
    private bool _closed, _loaded;
    private DateTime _lastOpen;

    public WebWidgetView(AppHost host, string id, WebWidgetManifest manifest)
    {
        _host = host;
        _id = id;
        _type = manifest.WidgetId;
        _manifest = manifest;
        Element.Height = PageHeight;
        ReadItem();
        // The web view needs its window: it starts once the element is in one.
        Element.Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            _ = StartAsync();
        };
    }

    /// <summary>The page, as large as the look the user chose.</summary>
    public Grid Element { get; } = new() { Background = new SolidColorBrush(Colors.Transparent) };

    public double Width { get; private set; }

    public bool IsCompact => _size == "compact";

    /// <summary>The page loaded, or why it didn't (measurement).</summary>
    public string State { get; private set; } = "starting";

    /// <summary>The widget's own menu entries (dockhub.contextMenu.set).</summary>
    public IReadOnlyList<(string Id, string Label)> Menu { get; private set; } = [];

    /// <summary>A right-click in the page, at a point of <see cref="Element"/>.</summary>
    public event Action<Point>? MenuRequested;

    public void PressMenu(string id) => Post(new JsonObject { ["event"] = "menu", ["data"] = id });

    public void Reload() => _web?.CoreWebView2?.Reload();

    /// <summary>The item or the installed widget changed; true when it takes another width.</summary>
    public bool Update()
    {
        if (_closed) return false;
        double width = Width;
        string? size = _size;
        string settings = _values.ToJsonString();
        var now = _host.WebWidgets.Catalog.ForWidgetId(_type);
        bool other = now is not null && !ReferenceEquals(now, _manifest);
        if (other) _manifest = now!;
        ReadItem();
        if (other)
        {
            Stop();
            if (_loaded) _ = StartAsync();
        }
        else
        {
            if (size != _size) PostSize();
            if (settings != _values.ToJsonString()) Post(new JsonObject { ["event"] = "settings", ["data"] = MergedSettings() });
        }
        return width != Width;
    }

    private void ReadItem()
    {
        var node = _host.Shared.Items.FirstOrDefault(i => i.Id == _id);
        var variant = _manifest.Variants.FirstOrDefault(v => v.Id == node?.Variant) ?? _manifest.Variants.FirstOrDefault();
        _size = variant?.Size is "compact" or "wide" ? variant.Size : "standard";
        Width = _size switch { "compact" => 44, "wide" => 260, _ => 170 };
        Element.Width = Width;
        _values = ValuesOf(node);
    }

    /// <summary>The values set for an item, as 1.x stores them: "settings": { "values": { … } }.</summary>
    public static JsonObject ValuesOf(DockItemNode? node)
    {
        var values = node?.Settings?.FirstOrDefault(p => p.Key.Equals("values", StringComparison.OrdinalIgnoreCase)).Value as JsonObject;
        return values?.DeepClone() as JsonObject ?? new JsonObject();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Stop();
    }

    private void Stop()
    {
        foreach (string id in _activities) _host.WebWidgets.EndActivity(id);
        _activities.Clear();
        Menu = [];
        Element.Children.Clear();
        var web = _web;
        _web = null;
        try { web?.Close(); }
        catch (Exception e) { Log.Warn($"web widget {_manifest.Id} close: {e.Message}"); }
    }

    private async Task StartAsync()
    {
        // Another start (a new version) can replace the web view while this one waits: it then gives up on its own.
        WebView2? web = null;
        try
        {
            State = "starting";
            var environment = await WebViews.EnvironmentAsync();
            if (_closed || _web is not null) return;
            _web = web = new WebView2 { DefaultBackgroundColor = Colors.Transparent };
            Element.Children.Clear();
            Element.Children.Add(web);
            await web.EnsureCoreWebView2Async(environment);
            if (!ReferenceEquals(_web, web) || web.CoreWebView2 is not { } core) return;
            // Once more: a color set before the browser exists isn't taken over, and the page stood on a gray box.
            web.DefaultBackgroundColor = Colors.White;
            web.DefaultBackgroundColor = Colors.Transparent;
            bool dev = _host.Shared.DebugLogging;
            WebViews.LockDown(core, _manifest.HostName, _manifest.Folder, IsHostAllowed, dev);
            core.WebMessageReceived += OnMessage;
            // The dock's own menu for the widget; in developer mode Shift keeps the browser's.
            core.ContextMenuRequested += (_, e) =>
            {
                if (dev && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                e.Handled = true;
                var at = e.Location;
                _host.Ui.TryEnqueue(() =>
                {
                    if (!_closed) MenuRequested?.Invoke(at);
                });
            };
            core.NavigationCompleted += (_, e) =>
            {
                State = e.IsSuccess ? "loaded" : $"not loaded: {e.WebErrorStatus}";
                Restyle();
                PostSize();
            };
            core.ProcessFailed += (sender, e) =>
            {
                Log.Warn($"web widget {_manifest.Id}: its web process failed ({e.ProcessFailedKind})");
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
                else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    _host.Ui.TryEnqueue(() =>
                    {
                        if (_closed || !ReferenceEquals(_web, web)) return;
                        WebViews.Forget();
                        Stop();
                        _ = StartAsync();
                    });
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript);
            if (!ReferenceEquals(_web, web)) return;
            core.Navigate($"https://{_manifest.HostName}/{_manifest.Entry.Replace('\\', '/')}");
        }
        catch (Exception e)
        {
            if (_closed || (web is not null && !ReferenceEquals(_web, web))) return;
            Log.Error($"web widget {_manifest.Id} couldn't start", e);
            State = "failed: " + e.Message;
            string message = WebViews.IsMissing(e) ? Strings.L("Web widgets need the Microsoft Edge WebView2 Runtime.") : Strings.L("This widget couldn't start.");
            Element.Children.Clear();
            Element.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
                Foreground = Brushes.Of(_host.Dock.Palette.TextDim),
            });
            ToolTipService.SetToolTip(Element, message);
        }
    }

    // Only what the user saved counts for a server setting (the manifest can't supply the address itself).
    private bool IsHostAllowed(string host) =>
        WebWidgetCatalog.IsHostAllowed(_manifest, host, WebWidgetCatalog.SettingsHosts(_manifest, _values));

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Whatever a page posts must not throw here.
        try
        {
            if (JsonNode.Parse(e.WebMessageAsJson) is not JsonObject message || message["id"] is not JsonValue id
                || message["method"] is not JsonValue m || !m.TryGetValue<string>(out var method)) return;
            _ = AnswerAsync(id.DeepClone(), method, message["args"] as JsonObject);
        }
        catch (Exception x)
        {
            Log.Warn($"web widget {_manifest.Id}: bad message: {x.Message}");
        }
    }

    /// <summary>A window.dockhub call from the page.</summary>
    private async Task AnswerAsync(JsonNode id, string method, JsonObject? args)
    {
        try
        {
            JsonNode? result = method switch
            {
                "settings.get" => MergedSettings(),
                "storage.get" => Storage().GetValueOrDefault(args?["key"]?.GetValue<string>() ?? "")?.DeepClone(),
                "storage.set" => SetStorage(args?["key"]?.GetValue<string>() ?? "", args?["value"]?.DeepClone()),
                "http.request" => await WebRequests.SendAsync(WebRequests.Parse(args, IsHostAllowed)),
                "notify" => Notify(args),
                "openUrl" => OpenUrl(args?["url"]?.GetValue<string>()),
                "contextMenu.set" => SetMenu(args?["items"] as JsonArray),
                "activity.start" => Activity(args, ActivityRequest.Kind.Start),
                "activity.update" => Activity(args, ActivityRequest.Kind.Update),
                "activity.end" => Activity(args, ActivityRequest.Kind.End),
                "notch.alert" => Activity(args, ActivityRequest.Kind.Alert),
                _ => throw new InvalidOperationException($"Unknown method {method}"),
            };
            Post(new JsonObject { ["id"] = id, ["result"] = result });
        }
        catch (Exception e)
        {
            Post(new JsonObject { ["id"] = id, ["error"] = e is TaskCanceledException ? "The request timed out." : e.Message });
        }
    }

    /// <summary>The manifest's defaults under the values the user set.</summary>
    private JsonObject MergedSettings()
    {
        var merged = new JsonObject();
        foreach (var field in _manifest.Settings)
            if (field.Default is { } value) merged[field.Key] = JsonNode.Parse(value.GetRawText());
        foreach (var (key, value) in _values) merged[key] = value?.DeepClone();
        return merged;
    }

    private string StateKey => $"{_type}-{_id}";

    private Dictionary<string, JsonNode?> Storage() => WebWidgetState.Load<Dictionary<string, JsonNode?>>(_host.Store.Paths.Data, StateKey);

    private JsonNode? SetStorage(string key, JsonNode? value)
    {
        if (key.Length == 0) return null;
        var storage = Storage();
        storage[key] = value;
        if (System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(storage)) > MaxStorageBytes) throw new InvalidOperationException("Storage is full (256 KB).");
        WebWidgetState.Save(_host.Store.Paths.Data, StateKey, storage);
        return null;
    }

    private JsonNode? Notify(JsonObject? args)
    {
        if (!_manifest.Permissions.Notifications) throw new InvalidOperationException("The manifest doesn't allow notifications.");
        string title = args?["title"]?.GetValue<string>() ?? _manifest.Name, body = args?["body"]?.GetValue<string>() ?? "";
        Notifier.Show(_host, title.Length > 80 ? title[..80] : title, body.Length > 200 ? body[..200] : body);
        return null;
    }

    private JsonNode? OpenUrl(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new InvalidOperationException("Only web links can be opened.");
        // A page can't open a stream of browser tabs.
        if (DateTime.UtcNow - _lastOpen < TimeSpan.FromSeconds(2)) return null;
        _lastOpen = DateTime.UtcNow;
        ShellLaunch.Start(uri.AbsoluteUri);
        return null;
    }

    /// <summary>
    /// A live activity or an alert in the notch. Its id is this widget's own (it can't touch another's), and it ends when
    /// the widget goes or starts over.
    /// </summary>
    private JsonNode? Activity(JsonObject? args, ActivityRequest.Kind kind)
    {
        if (!_manifest.Permissions.Activities) throw new InvalidOperationException("The manifest doesn't allow notch activities (permissions.activities).");
        var json = args?.DeepClone() as JsonObject ?? new JsonObject();
        string id = json["id"]?.GetValue<string>() ?? "main";
        if (id.Length > 32) throw new InvalidOperationException("id is longer than 32 characters.");
        uint hash = 2166136261;
        foreach (char c in StateKey) hash = (hash ^ c) * 16777619;
        json["id"] = $"w{hash:x8}-{id}";
        var request = ActivityRequest.FromJson(json, kind, _manifest.Name);
        if (_host.WebWidgets.Apply(request) is { } problem) throw new InvalidOperationException(problem);
        if (kind is ActivityRequest.Kind.Start or ActivityRequest.Kind.Update) _activities.Add(request.Id);
        else if (kind == ActivityRequest.Kind.End) _activities.Remove(request.Id);
        return null;
    }

    private JsonNode? SetMenu(JsonArray? items)
    {
        Menu = (items ?? new JsonArray()).OfType<JsonObject>()
            .Select(i => (Id: i["id"]?.GetValue<string>() ?? "", Label: i["label"]?.GetValue<string>() ?? ""))
            .Where(i => i.Id.Length > 0 && i.Label.Length > 0)
            .Take(8)
            .ToArray();
        return null;
    }

    private void PostSize() => Post(new JsonObject { ["event"] = "size", ["data"] = _size });

    /// <summary>The dock's colors and font, as CSS variables.</summary>
    public void Restyle()
    {
        var p = _host.Dock.Palette;
        static string Css(uint c) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"rgba({(c >> 16) & 0xFF},{(c >> 8) & 0xFF},{c & 0xFF},{(c >> 24) / 255.0:0.###})");
        Post(new JsonObject
        {
            ["event"] = "theme",
            ["data"] = new JsonObject
            {
                ["mode"] = _host.Dock.IsDark ? "dark" : "light",
                ["vars"] = new JsonObject
                {
                    ["--dh-text"] = Css(p.Text),
                    ["--dh-text-secondary"] = Css(p.TextDim),
                    ["--dh-accent"] = Css(p.Accent),
                    ["--dh-card"] = Css(p.Highlight),
                    ["--dh-font"] = "\"Segoe UI Variable Text\", \"Segoe UI\", sans-serif",
                },
            },
        });
    }

    private void Post(JsonObject message)
    {
        try { _web?.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString()); }
        catch (Exception e) { Log.Warn($"web widget {_manifest.Id}: post failed: {e.Message}"); }
    }

    private const string BridgeScript = """
        (() => {
          const pending = new Map(); let nextId = 1; const listeners = {};
          const call = (method, args) => new Promise((resolve, reject) => {
            const id = nextId++; pending.set(id, { resolve, reject });
            window.chrome.webview.postMessage({ id, method, args });
          });
          const on = (event, handler) => { (listeners[event] = listeners[event] || []).push(handler); };
          window.chrome.webview.addEventListener('message', e => {
            const m = e.data;
            if (m && m.id !== undefined && pending.has(m.id)) {
              const p = pending.get(m.id); pending.delete(m.id);
              m.error ? p.reject(new Error(m.error)) : p.resolve(m.result);
            } else if (m && m.event) {
              if (m.event === 'theme') {
                const root = document.documentElement;
                for (const [k, v] of Object.entries(m.data.vars)) root.style.setProperty(k, v);
                root.dataset.theme = m.data.mode;
              }
              if (m.event === 'size') window.dockhub.size = m.data;
              (listeners[m.event] || []).forEach(f => { try { f(m.data); } catch (err) { console.error(err); } });
            }
          });
          // The page, not DockHub, sees the pointer while it is over the widget: report it for the card's hover border.
          let hovered = false;
          const hover = value => { if (hovered !== value) { hovered = value; window.chrome.webview.postMessage({ event: 'hover', value }); } };
          window.addEventListener('mouseover', () => hover(true), { passive: true });
          window.addEventListener('mouseout', e => { if (!e.relatedTarget) hover(false); }, { passive: true });
          window.dockhub = {
            apiVersion: 3,
            size: 'standard',
            settings: { get: () => call('settings.get'), onChange: f => on('settings', f) },
            storage: { get: key => call('storage.get', { key }), set: (key, value) => call('storage.set', { key, value }) },
            notify: options => call('notify', options),
            openUrl: url => call('openUrl', { url }),
            http: { request: options => call('http.request', options) },
            contextMenu: { set: items => call('contextMenu.set', { items }), onSelect: f => on('menu', f) },
            activity: {
              start: options => call('activity.start', options),
              update: options => call('activity.update', options),
              end: id => call('activity.end', { id: id || 'main' }),
            },
            notch: { alert: options => call('notch.alert', options) },
            onTheme: f => on('theme', f),
            onSize: f => on('size', f),
          };
        })();
        """;
}
