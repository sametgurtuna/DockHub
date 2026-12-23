using DockHub.Core.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace DockHub.Web;

/// <summary>
/// What launcher plugins and HTML widgets share: one WebView2 browser process for all of them, started with the first
/// one used, and the same limits on every page.
/// </summary>
internal static class WebViews
{
    private static Task<CoreWebView2Environment>? s_environment;

    /// <summary>1.x's folder for files of this PC only.</summary>
    public static string LocalFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHub");

    /// <summary>True once a page was asked for in this run (measurement: nothing starts by itself).</summary>
    public static bool Used => s_environment is not null;

    public static async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        // A failed start (no runtime yet) is tried again the next time.
        if (s_environment is null or { IsFaulted: true } or { IsCanceled: true }) s_environment = CreateAsync();
        return await s_environment;
    }

    /// <summary>The browser process died: the next page starts a new one.</summary>
    public static void Forget() => s_environment = null;

    private static async Task<CoreWebView2Environment> CreateAsync() =>
        await CoreWebView2Environment.CreateWithOptionsAsync("", Path.Combine(LocalFolder, "WebView2"), new CoreWebView2EnvironmentOptions());

    /// <summary>The error means the WebView2 runtime isn't installed (Windows 11 has it, but it can be removed).</summary>
    public static bool IsMissing(Exception e) => e is FileNotFoundException || e.HResult == unchecked((int)0x80070002);

    /// <summary>
    /// The page is served from <paramref name="folder"/> under a private host name, reaches only the hosts allowed, stays
    /// on its own pages, and opens no windows, downloads or permission prompts.
    /// </summary>
    public static void LockDown(CoreWebView2 core, string hostName, string folder, Func<string, bool> allowed, bool dev = false)
    {
        var settings = core.Settings;
        settings.AreDevToolsEnabled = dev;
        settings.AreDefaultContextMenusEnabled = dev;
        settings.AreBrowserAcceleratorKeysEnabled = dev;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;

        core.SetVirtualHostNameToFolderMapping(hostName, folder, CoreWebView2HostResourceAccessKind.Deny);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (sender, e) =>
        {
            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                && (uri.Scheme is "data" or "blob" || (uri.Scheme is "https" or "wss" && allowed(uri.Host)))) return;
            e.Response = sender.Environment.CreateWebResourceResponse(null, 403, "Blocked by DockHub", "");
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.Equals(hostName, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
    }

    public static void Copy(string text)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            // Kept after DockHub closes.
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        }
        catch (Exception e)
        {
            Log.Warn("copy: " + e.Message);
        }
    }
}
