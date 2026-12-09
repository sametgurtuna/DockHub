using System.Windows.Threading;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// Tells the user once about new features that are off by default, after an update brings them: a notification with a
/// button that turns them on. Kept per PC in data\whats-new.json (not in config.json, which can sync between PCs).
/// </summary>
public static class WhatsNew
{
    /// <summary>The release that introduced the media notch and the volume and brightness indicator.</summary>
    public static readonly ReleaseVersion NotchRelease = new(new Version(1, 1, 0), "beta.7");

    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Whether the notch notice is due: the user came from a version before it (not a fresh install, where the welcome
    /// screen is shown instead), has not seen it yet, and has neither feature on.
    /// </summary>
    public static bool NotchNoticeDue(ReleaseVersion? lastSeen, ReleaseVersion current, bool seen, bool notchOn, bool indicatorOn)
        => !seen && lastSeen is not null && lastSeen < NotchRelease && !(current < NotchRelease) && !notchOn && !indicatorOn;

    public static void AfterStartup(Dispatcher dispatcher, bool firstRun)
    {
        var state = JsonStore.LoadData<State>("whats-new");
        var current = UpdateService.CurrentRelease;
        // Installs from before this file existed have no last version: their config is not new, so they count as 1.0.
        var lastSeen = ReleaseVersion.TryParse(state.LastVersion) ?? (firstRun ? null : new ReleaseVersion(new Version(1, 0, 0), ""));
        var config = AppServices.Config;
        bool notice = NotchNoticeDue(lastSeen, current, state.NotchShown, config.MediaNotch, config.VolumeIndicator);

        state.LastVersion = current.ToString();
        if (notice || firstRun) state.NotchShown = true;
        JsonStore.SaveData("whats-new", state);
        if (!notice) return;

        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = Delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            AppServices.Notifications.Show(
                L.T("New: media notch and volume indicator"),
                L.T("The song that plays shows at the top of your screen, and volume, brightness and a mixer for every app slide out of the right edge."),
                "whats-new",
                new ToastAction(L.T("Turn on"), NotificationService.ActionEnableNewFeatures),
                new ToastAction(L.T("Settings"), NotificationService.ActionOpenAppearance));
        };
        timer.Start();
    }

    /// <summary>The notice's Turn on button.</summary>
    public static void EnableNotchFeatures()
    {
        AppServices.Config.MediaNotch = true;
        AppServices.Config.VolumeIndicator = true;
    }

    private sealed class State
    {
        public string? LastVersion { get; set; }
        public bool NotchShown { get; set; }
    }
}
