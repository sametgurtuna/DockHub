using DockHub.Core.Diagnostics;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace DockHub;

/// <summary>
/// Windows notifications for what widgets ask (an alarm, a reminder). DockHub isn't packaged: it registers itself
/// with its name and icon the first time. When Windows won't show one, the notch shows it for a moment instead.
/// </summary>
internal static class Notifier
{
    private static bool? _registered;

    /// <summary>The last notification, for the measurement.</summary>
    public static string? Last { get; private set; }

    public static void Show(AppHost host, string title, string body)
    {
        Last = body.Length > 0 ? $"{title}: {body}" : title;
        Log.Info("notification: " + Last);
        host.Notifications.AddOwn(title, body);
        // Do Not Disturb: kept in the center, not shown (Windows holds its own toast the same way).
        bool quiet = host.Notifications.DoNotDisturb;
        if (Register())
        {
            try
            {
                var builder = new AppNotificationBuilder().AddText(title);
                if (body.Length > 0) builder.AddText(body);
                AppNotificationManager.Default.Show(builder.BuildNotification());
                return;
            }
            catch (Exception e)
            {
                Log.Error("notification", e);
            }
        }
        if (!quiet) host.Notch?.ShowMessage("\uE7E7", title, body);
    }

    private static bool Register()
    {
        if (_registered is { } done) return done;
        try
        {
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "DockHub.ico");
            AppNotificationManager.Default.Register("DockHub", new Uri(icon));
            _registered = true;
        }
        catch (Exception e)
        {
            Log.Error("notifications register", e);
            _registered = false;
        }
        return _registered.Value;
    }

    public static void Unregister()
    {
        if (_registered != true) return;
        try { AppNotificationManager.Default.Unregister(); }
        catch (Exception e) { Log.Error("notifications unregister", e); }
    }
}
