using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Plugins;
using DockHub.Core.WebWidgets;
using DockHub.Platform;
using DockHub.Web;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;

namespace DockHub.Plugins;

/// <summary>
/// 1.x's launcher plugins: the catalog, and one hidden web view per plugin in use. DockHub asks a plugin to run a
/// command or an action and draws what it answers in the Start menu. Each starts on first use and stops after three idle
/// minutes; nothing of this is made until a plugin is run.
/// </summary>
internal sealed class PluginService
{
    private readonly AppHost _host;
    private readonly Dictionary<string, PluginHost> _hosts = [];

    public PluginService(AppHost host)
    {
        _host = host;
        Catalog = new PluginCatalog(host.Store.Paths.Root, Path.Combine(AppContext.BaseDirectory, "Plugins"), new Secrets());
        Catalog.Stopped += Stop;
        Catalog.SettingsChanged += id =>
        {
            if (_hosts.TryGetValue(id, out var running)) running.PostSettings();
        };
    }

    public PluginCatalog Catalog { get; }

    /// <summary>How many plugins have a web view now (measurement).</summary>
    public int Running => _hosts.Count;

    public Task<PluginView> RunAsync(PluginManifest plugin, string command, string query) =>
        For(plugin).CallAsync(new JsonObject { ["type"] = "run", ["command"] = command, ["query"] = query });

    /// <summary>A "run" action of an item, or a form's submit.</summary>
    public Task<PluginView> ActionAsync(PluginManifest plugin, string action, JsonNode? value, JsonObject? form) =>
        For(plugin).CallAsync(new JsonObject { ["type"] = "action", ["action"] = action, ["value"] = value?.DeepClone(), ["form"] = form });

    /// <summary>A command without a view: runs, and says so only when it fails.</summary>
    public async Task RunQuietlyAsync(PluginManifest plugin, PluginCommand command)
    {
        var view = await RunAsync(plugin, command.Id, "");
        if (view.Kind == PluginViewKind.Problem) Notifier.Show(_host, plugin.Name, view.Error ?? Strings.L("The plugin failed."));
    }

    private PluginHost For(PluginManifest plugin)
    {
        if (_hosts.TryGetValue(plugin.Id, out var running) && ReferenceEquals(running.Manifest, plugin)) return running;
        Stop(plugin.Id);
        return _hosts[plugin.Id] = new PluginHost(_host, this, plugin);
    }

    public void Stop(string id)
    {
        if (_hosts.Remove(id, out var running)) running.Close();
        if (_hosts.Count == 0) ScriptWindow.Close();
    }

    public void StopAll()
    {
        foreach (string id in _hosts.Keys.ToArray()) Stop(id);
    }

    public bool IsRunning(PluginHost host) => _hosts.TryGetValue(host.Manifest.Id, out var running) && ReferenceEquals(running, host);

    /// <summary>Plugins' secret settings: in Windows' Credential Manager (1.x kept them encrypted in a file; read once, then moved).</summary>
    private sealed class Secrets : PluginCatalog.ISecrets
    {
        public string? Get(string name) => SecretStore.Get(name);

        public bool Set(string name, string? value)
        {
            SecretStore.Set(name, value);
            return SecretStore.Has(name) == !string.IsNullOrWhiteSpace(value);
        }

        public string? Unseal(string value) => SecretStore.Unseal(value);
    }
}

/// <summary>
/// Runs one plugin's script. It reaches only its own files, the hosts its manifest lists and the window.dockhub API.
/// Everything here is on the UI thread.
/// </summary>
internal sealed class PluginHost
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(3), CallTimeout = TimeSpan.FromSeconds(20), StartTimeout = TimeSpan.FromSeconds(20);
    private const string HostPage = "__dockhub_host.html";
    private const long MaxRunBytes = 20 * 1024 * 1024;

    private readonly AppHost _host;
    private readonly PluginService _service;
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> _pending = [];
    private readonly DispatcherQueueTimer _idle;
    private readonly TaskCompletionSource<string?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CoreWebView2Controller? _controller;
    private Task? _starting;
    private int _nextCall, _running;
    private bool _closed;
    private DateTime _lastOpen;

    public PluginHost(AppHost host, PluginService service, PluginManifest manifest)
    {
        _host = host;
        _service = service;
        Manifest = manifest;
        _idle = host.Ui.CreateTimer();
        _idle.Interval = IdleTime;
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => service.Stop(manifest.Id);
    }

    public PluginManifest Manifest { get; }

    /// <summary>Asks the plugin; the answer is a view, nothing (close) or a problem.</summary>
    public async Task<PluginView> CallAsync(JsonObject message)
    {
        _idle.Stop();
        _running++;
        try
        {
            if (await StartedAsync() is { } problem)
            {
                // Started over on the next try (a fixed plugin, a WebView2 update, a slow first start).
                if (_service.IsRunning(this)) _service.Stop(Manifest.Id);
                return PluginView.Problem(problem);
            }
            int id = ++_nextCall;
            var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            message["call"] = id;
            Post(message);
            JsonObject result;
            try { result = await answer.Task.WaitAsync(CallTimeout); }
            catch (TimeoutException) { return PluginView.Problem(Strings.L("The plugin didn't answer in time.")); }
            finally { _pending.Remove(id); }
            return result["error"] is JsonValue e && e.TryGetValue<string>(out var error) ? PluginView.Problem(error) : PluginRules.ParseView(result["result"]);
        }
        catch (Exception e)
        {
            Log.Warn($"plugin {Manifest.Id}: {e.Message}");
            return PluginView.Problem(e.Message);
        }
        finally
        {
            if (--_running == 0 && !_closed) _idle.Start();
        }
    }

    /// <summary>dockhub.settings.onChange.</summary>
    public void PostSettings()
    {
        if (_service.Catalog.Find(Manifest.Id) is { } now) Post(new JsonObject { ["event"] = "settings", ["data"] = _service.Catalog.Settings(now) });
    }

    /// <summary>Starts the web view once; a problem when the plugin can't run.</summary>
    private async Task<string?> StartedAsync()
    {
        _starting ??= StartAsync();
        try
        {
            await _starting.WaitAsync(StartTimeout);
            return await _ready.Task.WaitAsync(StartTimeout);
        }
        catch (TimeoutException)
        {
            Log.Warn($"plugin {Manifest.Id} didn't start in time (web view: {_controller is not null})");
            return Strings.L("The plugin didn't start in time.");
        }
    }

    /// <summary>A copy of the plugin's folder with the page that loads its script, so the page is a plain file of its own host.</summary>
    private string PrepareRunFolder()
    {
        string run = Path.Combine(WebViews.LocalFolder, "plugin-run", Manifest.Id);
        if (Directory.Exists(run)) Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        long total = 0;
        foreach (string file in Directory.EnumerateFiles(Manifest.Folder, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Manifest.Folder, file);
            // Editor and package folders of a plugin being developed are not needed to run it.
            if (relative.Split('/', '\\').Any(part => part.StartsWith('.') || part == "node_modules")) continue;
            total += new FileInfo(file).Length;
            if (total > MaxRunBytes) throw new InvalidOperationException("The plugin's folder is larger than 20 MB.");
            string target = Path.Combine(run, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        string entry = System.Text.Json.JsonSerializer.Serialize("/" + Manifest.Entry.Replace('\\', '/'));
        File.WriteAllText(Path.Combine(run, HostPage),
            "<!doctype html><meta charset=\"utf-8\"><title>DockHub plugin</title>\n<script type=\"module\">\n" +
            "try { await import(" + entry + "); window.chrome.webview.postMessage({ event: 'ready' }); }\n" +
            "catch (e) { window.chrome.webview.postMessage({ event: 'failed', message: String((e && e.message) || e) }); }\n" +
            "</script>\n");
        return run;
    }

    private async Task StartAsync()
    {
        try
        {
            Log.Info($"starting plugin {Manifest.Id} {Manifest.Version}");
            string folder = await Task.Run(PrepareRunFolder);
            var environment = await WebViews.EnvironmentAsync();
            if (_closed) return;
            var parent = CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)ScriptWindow.Handle);
            var controller = await environment.CreateCoreWebView2ControllerAsync(parent);
            if (_closed)
            {
                controller.Close();
                return;
            }
            controller.Bounds = new Windows.Foundation.Rect(0, 0, 1, 1);
            controller.IsVisible = true;
            _controller = controller;
            var core = controller.CoreWebView2;
            WebViews.LockDown(core, Manifest.HostName, folder, host => PluginRules.IsHostAllowed(Manifest, host));
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) return;
                Log.Warn($"plugin {Manifest.Id}: the page didn't load ({e.WebErrorStatus}, HTTP {e.HttpStatusCode})");
                _ready.TrySetResult(Strings.L("The plugin's page didn't load: {0}", e.WebErrorStatus.ToString()));
            };
            core.ProcessFailed += (_, e) =>
            {
                Log.Warn($"plugin {Manifest.Id}: its web process failed ({e.ProcessFailedKind})");
                _ready.TrySetResult(Strings.L("The plugin stopped."));
                // A dead page can't answer again: the next use starts a new one.
                if (_service.IsRunning(this)) _service.Stop(Manifest.Id);
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript.Replace("__LANGUAGE__", Strings.Code));
            core.Navigate($"https://{Manifest.HostName}/{HostPage}");
        }
        catch (Exception e)
        {
            Log.Error($"plugin {Manifest.Id} couldn't start", e);
            _ready.TrySetResult(WebViews.IsMissing(e) ? Strings.L("Plugins need the Microsoft Edge WebView2 Runtime.") : Strings.L("The plugin couldn't start."));
        }
    }

    public void Close()
    {
        _closed = true;
        _idle.Stop();
        _ready.TrySetResult(Strings.L("The plugin stopped."));
        foreach (var pending in _pending.Values) pending.TrySetResult(new JsonObject { ["error"] = Strings.L("The plugin stopped.") });
        _pending.Clear();
        try { _controller?.Close(); }
        catch (Exception e) { Log.Warn($"plugin {Manifest.Id} close: {e.Message}"); }
        _controller = null;
    }

    private void Post(JsonObject message)
    {
        try { _controller?.CoreWebView2.PostWebMessageAsJson(message.ToJsonString()); }
        catch (Exception e) { Log.Warn($"plugin {Manifest.Id}: post failed: {e.Message}"); }
    }

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Whatever a script posts must not throw here.
        try { Handle(JsonNode.Parse(e.WebMessageAsJson) as JsonObject); }
        catch (Exception x) { Log.Warn($"plugin {Manifest.Id}: bad message: {x.Message}"); }
    }

    private void Handle(JsonObject? message)
    {
        if (message is null) return;
        switch (message["event"] is JsonValue ev && ev.TryGetValue<string>(out var name) ? name : null)
        {
            case "ready":
                _ready.TrySetResult(null);
                return;
            case "failed":
                string why = message["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : "";
                Log.Warn($"plugin {Manifest.Id} failed to load: {why}");
                _ready.TrySetResult(Strings.L("The plugin's script failed: {0}", why));
                return;
        }
        if (message["call"] is JsonValue callValue && callValue.TryGetValue<int>(out int call))
        {
            if (_pending.TryGetValue(call, out var answer)) answer.TrySetResult(message);
            return;
        }
        if (message["id"] is not JsonValue id || message["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method)) return;
        _ = AnswerAsync(id.DeepClone(), method, message["args"] as JsonObject);
    }

    /// <summary>A window.dockhub call from the script.</summary>
    private async Task AnswerAsync(JsonNode id, string method, JsonObject? args)
    {
        try
        {
            var catalog = _service.Catalog;
            JsonNode? result = method switch
            {
                "settings.get" => catalog.Settings(Manifest),
                "storage.get" => catalog.Storage(Manifest.Id)[Text(args, "key")]?.DeepClone(),
                "storage.set" => Do(() => catalog.SetStorage(Manifest.Id, Text(args, "key"), args?["value"]?.DeepClone())),
                "http.request" => await SendAsync(args),
                "clipboard.copy" => Do(() =>
                {
                    Need(Manifest.Permissions.Clipboard, "clipboard");
                    WebViews.Copy(Text(args, "text"));
                }),
                "notify" => Do(() =>
                {
                    Need(Manifest.Permissions.Notifications, "notifications");
                    Notifier.Show(_host, Clip(Text(args, "title"), 80), Clip(args?["body"]?.GetValue<string>() ?? "", 200));
                }),
                "openUrl" => Do(() => OpenUrl(Text(args, "url"))),
                "screen.pickColor" => await PickColorAsync(),
                _ => throw new InvalidOperationException($"Unknown method {method}"),
            };
            Post(new JsonObject { ["id"] = id, ["result"] = result });
        }
        catch (Exception e)
        {
            Post(new JsonObject { ["id"] = id, ["error"] = e is TaskCanceledException ? "The request timed out." : e.Message });
        }
    }

    /// <summary>dockhub.http.request: https only, to the hosts in the manifest.</summary>
    private async Task<JsonNode?> SendAsync(JsonObject? args)
    {
        var request = WebRequests.Parse(args, host => PluginRules.IsHostAllowed(Manifest, host) && !host.Equals(Manifest.HostName, StringComparison.OrdinalIgnoreCase));
        if (request.Url.Scheme != "https") throw new InvalidOperationException("Plugins can request https addresses only.");
        return await WebRequests.SendAsync(request);
    }

    private async Task<JsonNode?> PickColorAsync()
    {
        Need(Manifest.Permissions.Screen, "screen");
        // The menu steps aside, so any pixel of the screen can be picked, and comes back with the answer.
        var menu = Start.StartMenuWindow.Current;
        menu?.StepAside(true);
        try { return await ColorPick.PickAsync() is { } color ? JsonValue.Create(color) : null; }
        finally { menu?.StepAside(false); }
    }

    private void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Only http and https links can be opened.");
        if (DateTime.UtcNow - _lastOpen < TimeSpan.FromSeconds(2)) throw new InvalidOperationException("Links open at most once every two seconds.");
        _lastOpen = DateTime.UtcNow;
        ShellLaunch.Start(uri.AbsoluteUri);
    }

    private static void Need(bool allowed, string permission)
    {
        if (!allowed) throw new InvalidOperationException($"The manifest doesn't allow this (permissions.{permission}).");
    }

    private static JsonNode? Do(Action action)
    {
        action();
        return null;
    }

    private static string Text(JsonObject? args, string key) =>
        args?[key]?.GetValue<string>() ?? throw new InvalidOperationException($"{key} is required.");

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private const string BridgeScript = """
        (() => {
          const pending = new Map();
          const commands = new Map();
          const actions = new Map();
          const settingsHandlers = [];
          let next = 0;
          const call = (method, args) => new Promise((resolve, reject) => {
            const id = ++next;
            pending.set(id, { resolve, reject });
            window.chrome.webview.postMessage({ id, method, args });
          });
          const answer = (callId, work) => Promise.resolve().then(work).then(
            result => window.chrome.webview.postMessage({ call: callId, result: result ?? null }),
            error => window.chrome.webview.postMessage({ call: callId, error: String((error && error.message) || error) }));
          window.chrome.webview.addEventListener('message', e => {
            const m = e.data;
            if (m.id !== undefined && pending.has(m.id)) {
              const p = pending.get(m.id);
              pending.delete(m.id);
              if (m.error !== undefined) p.reject(new Error(m.error)); else p.resolve(m.result);
              return;
            }
            if (m.event === 'settings') { settingsHandlers.forEach(f => f(m.data)); return; }
            if (m.type === 'run') {
              answer(m.call, () => {
                const handler = commands.get(m.command);
                if (!handler) throw new Error('No handler for the command ' + m.command + ' (dockhub.command).');
                return handler({ query: m.query || '' });
              });
            } else if (m.type === 'action') {
              answer(m.call, () => {
                const handler = actions.get(m.action);
                if (!handler) throw new Error('No handler for the action ' + m.action + ' (dockhub.action).');
                return handler(m.value, m.form || {});
              });
            }
          });
          window.dockhub = Object.freeze({
            apiVersion: 1,
            language: '__LANGUAGE__',
            command: (id, handler) => { commands.set(id, handler); },
            action: (id, handler) => { actions.set(id, handler); },
            settings: { get: () => call('settings.get'), onChange: f => { settingsHandlers.push(f); } },
            storage: { get: key => call('storage.get', { key }), set: (key, value) => call('storage.set', { key, value }) },
            http: { request: options => call('http.request', options) },
            clipboard: { copy: text => call('clipboard.copy', { text }) },
            notify: options => call('notify', options),
            openUrl: url => call('openUrl', { url }),
            screen: { pickColor: () => call('screen.pickColor') },
          });
        })();
        """;
}
