using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Native;
using CustomDock.Widgets;
using CustomDock.Widgets.Web;
using Microsoft.Web.WebView2.Core;

namespace CustomDock.Plugins;

/// <summary>
/// Runs one plugin's script in a hidden web view (no window, no page to see): DockHub asks it to run a command or an
/// action and draws what it answers in the launcher. Started on first use and stopped after three idle minutes.
/// The script reaches only its own files, the hosts its manifest lists and the window.dockhub API.
/// </summary>
public sealed class PluginHost
{
    private static readonly Dictionary<string, PluginHost> s_hosts = new();
    private static Window? s_parent;
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);
    private const string HostPage = "__dockhub_host.html";

    private readonly PluginManifest _manifest;
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly DispatcherTimer _idle;
    private CoreWebView2Controller? _controller;
    private Task? _starting;
    private TaskCompletionSource<string?>? _ready;
    private int _nextCall;
    private bool _navigated;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private const long MaxRunBytes = 20 * 1024 * 1024;
    private DateTime _lastOpen;

    private PluginHost(PluginManifest manifest)
    {
        _manifest = manifest;
        _idle = new DispatcherTimer(IdleTime, DispatcherPriority.Background, (_, _) => Stop(manifest.Id), Dispatcher.CurrentDispatcher);
    }

    public static PluginHost For(PluginManifest manifest)
    {
        if (s_hosts.TryGetValue(manifest.Id, out var host) && ReferenceEquals(host._manifest, manifest)) return host;
        Stop(manifest.Id);
        return s_hosts[manifest.Id] = new PluginHost(manifest);
    }

    public static void Stop(string id)
    {
        if (!s_hosts.Remove(id, out var host)) return;
        host.Close();
    }

    public static void StopAll()
    {
        foreach (var id in s_hosts.Keys.ToList()) Stop(id);
    }

    /// <summary>Tells a running plugin its settings changed (dockhub.settings.onChange).</summary>
    public static void SettingsChanged(string id)
    {
        if (s_hosts.TryGetValue(id, out var host) && host._controller is not null && PluginCatalog.Find(id) is { } manifest)
            host.Post(new JsonObject { ["event"] = "settings", ["data"] = PluginCatalog.Settings(manifest) });
    }

    /// <summary>Runs a command with what was typed; the answer is a view, nothing (close) or a problem.</summary>
    public Task<PluginView> RunAsync(string command, string query)
        => CallAsync(new JsonObject { ["type"] = "run", ["command"] = command, ["query"] = query });

    /// <summary>Runs one of the plugin's actions (a "run" action of an item, or a form's submit).</summary>
    public Task<PluginView> ActionAsync(string action, JsonNode? value, JsonObject? form)
        => CallAsync(new JsonObject { ["type"] = "action", ["action"] = action, ["value"] = value?.DeepClone(), ["form"] = form });

    private async Task<PluginView> CallAsync(JsonObject message)
    {
        _idle.Stop();
        try
        {
            if (await EnsureStartedAsync() is { } problem)
            {
                // Start over on the next try (a fixed plugin, a WebView2 update, a slow first start).
                Stop(_manifest.Id);
                return PluginView.Problem(problem);
            }
            int id = ++_nextCall;
            var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            message["call"] = id;
            Post(message);
            var done = await Task.WhenAny(answer.Task, Task.Delay(CallTimeout));
            _pending.Remove(id);
            if (done != answer.Task) return PluginView.Problem(L.T("The plugin didn't answer in time."));
            var result = answer.Task.Result;
            if (result["error"]?.GetValue<string>() is { } error) return PluginView.Problem(error);
            return PluginRules.ParseView(result["result"]);
        }
        catch (Exception ex)
        {
            Log.Warn($"Plugin {_manifest.Id} failed: {ex.Message}");
            return PluginView.Problem(ex.Message);
        }
        finally
        {
            if (s_hosts.ContainsKey(_manifest.Id)) _idle.Start();
        }
    }

    /// <summary>Starts the web view once; returns a problem when the plugin can't run.</summary>
    private async Task<string?> EnsureStartedAsync()
    {
        _starting ??= StartAsync();
        try
        {
            await _starting.WaitAsync(StartTimeout);
            if (_ready is null) return L.T("The plugin couldn't start.");
            return await _ready.Task.WaitAsync(StartTimeout);
        }
        catch (TimeoutException)
        {
            Log.Warn($"Plugin {_manifest.Id} didn't start in {StartTimeout.TotalSeconds:0} s (controller: {_controller is not null}, page: {_navigated})");
            return L.T("The plugin didn't start in time.");
        }
    }

    /// <summary>
    /// Where the web view loads the plugin from: a copy of its folder with the page that loads its script, so the page
    /// is a plain file of the plugin's own host.
    /// </summary>
    private string PrepareRunFolder()
    {
        var run = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub", "plugin-run", _manifest.Id);
        if (Directory.Exists(run)) Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(_manifest.Folder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(_manifest.Folder, file);
            // Editor and package folders of a plugin being developed are not needed to run it.
            if (relative.Split('/', '\\').Any(part => part.StartsWith('.') || part == "node_modules")) continue;
            total += new FileInfo(file).Length;
            if (total > MaxRunBytes) throw new InvalidOperationException("The plugin's folder is larger than 20 MB.");
            var target = Path.Combine(run, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        string entry = _manifest.Entry.Replace('\\', '/');
        File.WriteAllText(Path.Combine(run, HostPage),
            "<!doctype html><meta charset=\"utf-8\"><title>DockHub plugin</title>\n<script type=\"module\">\n" +
            "try { await import('/" + entry + "'); window.chrome.webview.postMessage({ event: 'ready' }); }\n" +
            "catch (e) { window.chrome.webview.postMessage({ event: 'failed', message: String((e && e.message) || e) }); }\n" +
            "</script>\n");
        return run;
    }

    private async Task StartAsync()
    {
        try
        {
            Log.Info($"Starting plugin {_manifest.Id} {_manifest.Version}");
            string folder = PrepareRunFolder();
            var environment = await WebWidget.EnvironmentAsync();
            if (s_parent is null)
            {
                // A real, shown window far off the screen: WebView2 doesn't reliably start or run pages in a window that
                // was never shown. It has no taskbar button and never takes the focus.
                s_parent = new Window
                {
                    Width = 1, Height = 1, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false, ShowActivated = false, Focusable = false, Title = "DockHub plugins",
                };
                s_parent.SourceInitialized += (_, _) => WindowEffects.MakeToolWindow(new WindowInteropHelper(s_parent).Handle);
                s_parent.Show();
            }
            var controller = await environment.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(s_parent).Handle);
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1, 1);
            controller.IsVisible = true;
            _controller = controller;
            var core = controller.CoreWebView2;
            var settings = core.Settings;
            settings.AreDevToolsEnabled = AppServices.Config.DebugLogging;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;

            core.SetVirtualHostNameToFolderMapping(_manifest.HostName, folder, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            _ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, e) =>
            {
                _navigated = true;
                if (e.IsSuccess) return;
                Log.Warn($"Plugin {_manifest.Id}: the page didn't load ({e.WebErrorStatus}, HTTP {e.HttpStatusCode})");
                _ready?.TrySetResult(L.T("The plugin's page didn't load: {0}", e.WebErrorStatus.ToString()));
            };
            core.ProcessFailed += (_, e) =>
            {
                Log.Warn($"Plugin {_manifest.Id}: WebView2 process failed ({e.ProcessFailedKind})");
                _ready?.TrySetResult(L.T("The plugin stopped."));
                foreach (var pending in _pending.Values) pending.TrySetResult(new JsonObject { ["error"] = "The plugin stopped." });
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript.Replace("__LANGUAGE__", L.Code));
            core.Navigate($"https://{_manifest.HostName}/{HostPage}");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _ready = null;
            Log.Warn("Plugins need the WebView2 runtime");
        }
        catch (Exception ex)
        {
            _ready = null;
            Log.Error(ex, $"Plugin {_manifest.Id} couldn't start");
        }
    }

    private void Close()
    {
        _idle.Stop();
        foreach (var pending in _pending.Values) pending.TrySetResult(new JsonObject { ["error"] = "The plugin stopped." });
        _pending.Clear();
        try { _controller?.Close(); } catch { /* already gone */ }
        _controller = null;
    }

    private void Post(JsonObject message)
    {
        try { _controller?.CoreWebView2.PostWebMessageAsJson(message.ToJsonString()); }
        catch (Exception ex) { Log.Debug($"Plugin {_manifest.Id}: post failed: {ex.Message}"); }
    }

    /// <summary>The hosts the plugin's page may reach: its own files and the hosts in its manifest.</summary>
    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
        var environment = _controller!.CoreWebView2.Environment;
        if (uri.Scheme is "data" or "blob") return;
        if (uri.Scheme is "https" or "wss" && PluginRules.IsHostAllowed(_manifest, uri.Host)) return;
        e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked by DockHub", "");
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Whatever a script posts must not throw here.
        try { Handle(JsonNode.Parse(e.WebMessageAsJson) as JsonObject); }
        catch (Exception ex) { Log.Debug($"Plugin {_manifest.Id}: bad message: {ex.Message}"); }
    }

    private void Handle(JsonObject? message)
    {
        if (message is null) return;

        switch (message["event"] is JsonValue ev && ev.TryGetValue<string>(out var name) ? name : null)
        {
            case "ready":
                Log.Info($"Plugin {_manifest.Id} is ready");
                _ready?.TrySetResult(null);
                return;
            case "failed":
                var why = message["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : "";
                Log.Warn($"Plugin {_manifest.Id} failed to load: {why}");
                _ready?.TrySetResult(L.T("The plugin's script failed: {0}", why));
                return;
        }

        if (message["call"] is JsonValue callValue && callValue.TryGetValue<int>(out int call))
        {
            if (_pending.Remove(call, out var answer)) answer.TrySetResult(message);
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
            JsonNode? result = method switch
            {
                "settings.get" => PluginCatalog.Settings(_manifest),
                "storage.get" => PluginCatalog.Storage(_manifest.Id)[Text(args, "key")]?.DeepClone(),
                "storage.set" => Do(() => PluginCatalog.SetStorage(_manifest.Id, Text(args, "key"), args?["value"])),
                "http.request" => await SendAsync(args),
                "clipboard.copy" => Do(() =>
                {
                    Need(_manifest.Permissions.Clipboard, "clipboard");
                    Clipboard.SetText(Text(args, "text"));
                }),
                "notify" => Do(() =>
                {
                    Need(_manifest.Permissions.Notifications, "notifications");
                    AppServices.Notifications.Show(Clip(Text(args, "title"), 80), Clip(args?["body"]?.GetValue<string>() ?? "", 200));
                }),
                "openUrl" => Do(() => OpenUrl(Text(args, "url"))),
                "screen.pickColor" => await PickColorAsync(),
                _ => throw new InvalidOperationException($"Unknown method {method}"),
            };
            Post(new JsonObject { ["id"] = id, ["result"] = result });
        }
        catch (Exception ex)
        {
            Post(new JsonObject { ["id"] = id, ["error"] = ex is TaskCanceledException ? "The request timed out." : ex.Message });
        }
    }

    /// <summary>dockhub.http.request: https only, to the hosts in the manifest.</summary>
    private async Task<JsonNode?> SendAsync(JsonObject? args)
    {
        var request = WebWidgetHttp.Parse(args, host => PluginRules.IsHostAllowed(_manifest, host) && !host.Equals(_manifest.HostName, StringComparison.OrdinalIgnoreCase));
        if (request.Url.Scheme != "https") throw new InvalidOperationException("Plugins can request https addresses only.");
        return await WebWidgetHttp.SendAsync(request);
    }

    private async Task<JsonNode?> PickColorAsync()
    {
        Need(_manifest.Permissions.Screen, "screen");
        return await ColorPicker.PickAsync() is { } color ? JsonValue.Create(color) : null;
    }

    private void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Only http and https links can be opened.");
        if (DateTime.Now - _lastOpen < TimeSpan.FromSeconds(2)) throw new InvalidOperationException("Links open at most once every two seconds.");
        _lastOpen = DateTime.Now;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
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

    private static string Text(JsonObject? args, string key)
        => args?[key]?.GetValue<string>() ?? throw new InvalidOperationException($"{key} is required.");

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
