using System.Buffers.Binary;
using System.Text;

namespace DockHub.Core.Tray;

public enum TrayAction { Add = 0, Modify = 1, Delete = 2, SetFocus = 3, SetVersion = 4 }

/// <summary>
/// What an app's Shell_NotifyIcon call says, as Windows sends it to the window of class "Shell_TrayWnd" (WM_COPYDATA
/// with dwData 1): 8 bytes of header, then NOTIFYICONDATAW with 32-bit handles whatever the app's own size is.
/// </summary>
public sealed record TrayMessage(TrayAction Action, uint Window, uint Id, uint Flags, uint Callback, uint Icon, string Tip, uint State, uint StateMask, uint Version, Guid Guid)
{
    public const uint HasCallback = 1, HasIcon = 2, HasTip = 4, HasState = 8, HasGuid = 0x20;

    private const int Header = 8, TipAt = 24, StateAt = 280, VersionAt = 800, GuidAt = 936, OldSize = 88;

    public static TrayMessage? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < Header + OldSize) return null;
        uint action = U32(data, 4);
        if (action > 4) return null;
        var nid = data[Header..];
        // The structure grew over the years; what an old one lacks is empty.
        int size = (int)Math.Min(U32(nid, 0), (uint)nid.Length);
        if (size < OldSize) return null;
        nid = nid[..size];
        uint flags = U32(nid, 12);
        int tipBytes = size >= StateAt ? StateAt - TipAt : OldSize - TipAt;
        return new TrayMessage((TrayAction)action, U32(nid, 4), U32(nid, 8), flags, U32(nid, 16), U32(nid, 20),
            Text(nid.Slice(TipAt, tipBytes)), U32(nid, StateAt), U32(nid, StateAt + 4), U32(nid, VersionAt),
            (flags & HasGuid) != 0 && size >= GuidAt + 16 ? new Guid(nid.Slice(GuidAt, 16)) : Guid.Empty);
    }

    public bool Has(uint flag) => (Flags & flag) != 0;

    private static uint U32(ReadOnlySpan<byte> data, int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : 0;

    private static string Text(ReadOnlySpan<byte> utf16)
    {
        string text = Encoding.Unicode.GetString(utf16);
        int end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }
}

/// <summary>One app's icon in the notification area.</summary>
public sealed class TrayIcon(uint window, uint id, Guid guid, string path)
{
    public uint Window { get; internal set; } = window;
    public uint Id { get; internal set; } = id;
    public Guid Guid { get; } = guid;

    /// <summary>The program that owns it.</summary>
    public string Path { get; } = path;

    public uint Callback { get; internal set; }
    public string Tip { get; internal set; } = "";
    public uint Version { get; internal set; }
    public bool Hidden { get; internal set; }

    /// <summary>1.x's key ("pinnedTrayIcons"): the GUID, or the program and the icon's number.</summary>
    public string Key => Guid != Guid.Empty ? Guid.ToString() : $"{Path}:{Id}";
}

/// <summary>The icons apps have now, in the order they came.</summary>
public sealed class TrayList
{
    // Windows' own volume, network and battery icons, which the control center and the widgets stand in for.
    private static readonly Guid[] OwnIcons =
    [
        new("7820ae73-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae74-23e3-4229-82c1-e41cb67d5b9c"), new("7820ae75-23e3-4229-82c1-e41cb67d5b9c"),
    ];

    private readonly List<TrayIcon> _icons = [];

    public IReadOnlyList<TrayIcon> All => _icons;

    public IReadOnlyList<TrayIcon> Visible => [.. _icons.Where(i => !i.Hidden && !OwnIcons.Contains(i.Guid))];

    public TrayIcon? Find(uint window, uint id, Guid guid) =>
        guid != Guid.Empty ? _icons.Find(i => i.Guid == guid) : _icons.Find(i => i.Guid == Guid.Empty && i.Window == window && i.Id == id);

    /// <summary>Applies a message; the icon it was about, or null when it changed nothing.</summary>
    public TrayIcon? Apply(TrayMessage m, Func<uint, string> pathOf)
    {
        var icon = Find(m.Window, m.Id, m.Guid);
        switch (m.Action)
        {
            case TrayAction.Add or TrayAction.Modify:
                if (icon is null)
                {
                    // An app that only modifies was there before DockHub: its icon is taken in when it says how to reach it.
                    if (m.Action == TrayAction.Modify && !m.Has(TrayMessage.HasCallback)) return null;
                    icon = new TrayIcon(m.Window, m.Id, m.Guid, pathOf(m.Window));
                    _icons.Add(icon);
                }
                icon.Window = m.Window;
                icon.Id = m.Id;
                if (m.Has(TrayMessage.HasCallback)) icon.Callback = m.Callback;
                if (m.Has(TrayMessage.HasTip)) icon.Tip = m.Tip;
                if (m.Has(TrayMessage.HasState) && (m.StateMask & 1) != 0) icon.Hidden = (m.State & 1) != 0;
                return icon;
            case TrayAction.Delete when icon is not null:
                _icons.Remove(icon);
                return icon;
            case TrayAction.SetVersion when icon is not null:
                if (m.Version > 4) return null;
                icon.Version = m.Version;
                return icon;
            default:
                return null;
        }
    }

    /// <summary>Takes away icons whose window is gone (an app that crashed doesn't say goodbye).</summary>
    public IReadOnlyList<TrayIcon> RemoveDead(Func<uint, bool> alive)
    {
        var dead = _icons.Where(i => !alive(i.Window)).ToArray();
        foreach (var icon in dead) _icons.Remove(icon);
        return dead;
    }
}

public enum TrayButton { Left, Right, Middle }

/// <summary>The messages an icon's owner expects for the mouse, as Explorer sends them.</summary>
public static class TrayClicks
{
    public const uint Move = 0x200, ContextMenu = 0x7B, Select = 0x400;

    public static IReadOnlyList<uint> Click(TrayButton button, uint version, bool second)
    {
        uint down = button switch { TrayButton.Right => 0x204u, TrayButton.Middle => 0x207u, _ => 0x201u };
        var list = new List<uint> { second ? down + 2 : down, down + 1 };
        if (version >= 4 && button == TrayButton.Left && !second) list.Add(Select);
        if (version >= 4 && button == TrayButton.Right) list.Add(ContextMenu);
        return list;
    }

    /// <summary>From version 4 on the place goes with the message; before it, the icon's number.</summary>
    public static (nint W, nint L) Args(TrayIcon icon, uint message, int x, int y) => icon.Version >= 4
        ? ((nint)(uint)((ushort)x | (ushort)y << 16), (nint)(uint)((ushort)message | (ushort)icon.Id << 16))
        : ((nint)icon.Id, (nint)message);
}
