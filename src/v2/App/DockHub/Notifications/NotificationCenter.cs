using DockHub.Core.Diagnostics;
using DockHub.Core.Notifications;
using DockHub.Platform;

namespace DockHub.Notifications;

/// <summary>
/// What the notification center shows: Windows' notifications (read-only, from its own list), the ones DockHub showed
/// itself, and whether Do Not Disturb is on. Started by the first one who needs it (the panel, the notch's live line, the
/// Do Not Disturb widget); a new Windows notification shows in the notch for a moment unless Do Not Disturb is on.
/// </summary>
internal sealed class NotificationCenter(AppHost host) : IDisposable
{
    private const int KeepOwn = 50;
    private readonly WindowsNotifications _windows = new();
    private readonly List<NotificationItem> _own = [];
    private List<NotificationItem> _items = [];
    private bool _started, _reading;

    public IReadOnlyList<NotificationItem> Windows => _items;

    public IReadOnlyList<NotificationItem> Own => _own;

    public bool DoNotDisturb { get; private set; }

    /// <summary>Whether Windows' list could be read the last time (false: no notifications shown from it).</summary>
    public bool Readable { get; private set; } = true;

    public int Count => _items.Count + _own.Count + Phone.Count;

    /// <summary>Paired phones' notifications (only when the phone link was started).</summary>
    private IReadOnlyList<NotificationItem> Phone => host.PhoneIfStarted?.Notifications ?? Array.Empty<NotificationItem>();

    /// <summary>The phone link's list changed.</summary>
    public void PhoneChanged() => Changed?.Invoke();

    /// <summary>Raised on the UI thread when the list or Do Not Disturb changed.</summary>
    public event Action? Changed;

    public void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        _windows.Changed += Refresh;
        _windows.Start();
        Refresh(initial: true);
    }

    /// <summary>One DockHub showed (an alarm, a reminder, a low battery).</summary>
    public void AddOwn(string title, string body)
    {
        _own.Insert(0, new NotificationItem("d" + Guid.NewGuid().ToString("N")[..8], NotificationFeed.DockHubId, "DockHub", title, body, DateTime.Now, FromDockHub: true));
        if (_own.Count > KeepOwn) _own.RemoveRange(KeepOwn, _own.Count - KeepOwn);
        Changed?.Invoke();
    }

    public void ClearOwn()
    {
        _own.Clear();
        Changed?.Invoke();
    }

    public List<NotificationGroup> Groups() => NotificationFeed.Group(_own.Concat(Phone).Concat(_items));

    private void Refresh() => Refresh(initial: false);

    private void Refresh(bool initial)
    {
        if (_reading) return;
        _reading = true;
        _ = Task.Run(() =>
        {
            var list = WindowsNotifications.Read();
            bool dnd = WindowsNotifications.DoNotDisturb();
            host.Ui.TryEnqueue(() =>
            {
                _reading = false;
                bool changed = dnd != DoNotDisturb;
                DoNotDisturb = dnd;
                if (list is not null)
                {
                    var names = host.AppNames();
                    list = [.. list.Select(i => names.TryGetValue(i.AppId, out string? name) ? i with { App = name } : i)];
                    var arrived = initial ? [] : NotificationFeed.Arrived(_items, list);
                    changed |= list.Count != _items.Count || arrived.Count > 0 || list.Select(i => i.Key).Except(_items.Select(i => i.Key)).Any()
                        || _items.Select(i => i.Key).Except(list.Select(i => i.Key)).Any();
                    _items = list;
                    Readable = true;
                    // Live in the notch: the newest that came, for a moment. Do Not Disturb keeps it quiet.
                    if (arrived.Count > 0 && host.FocusIfStarted is { HoldsNotifications: true } focus)
                    {
                        foreach (var item in arrived) focus.Hold(item.App + ": " + item.Title);
                    }
                    else if (arrived.Count > 0 && !dnd && host.Notch is { } notch)
                    {
                        var last = arrived[^1];
                        notch.ShowMessage("\uE7E7", last.App + ": " + last.Title, last.Body);
                    }
                }
                else if (_items.Count == 0) Readable = false;
                if (changed) Changed?.Invoke();
            });
        });
    }

    public void Dispose() => _windows.Dispose();

    /// <summary>The measurement's line.</summary>
    public string Summary => $"windows {(Readable ? _items.Count.ToString() : "unreadable")}, dockhub {_own.Count}, phone {Phone.Count}, do not disturb {DoNotDisturb}, groups {Groups().Count}";

    public static void Log(string message) => Core.Diagnostics.Log.Info("notification center: " + message);
}
