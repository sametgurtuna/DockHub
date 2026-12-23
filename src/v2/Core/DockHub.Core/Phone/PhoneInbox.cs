using System.Text.Json.Nodes;
using DockHub.Core.Notifications;

namespace DockHub.Core.Phone;

/// <summary>A file that came from a phone, saved.</summary>
public sealed record ReceivedFile(string PhoneId, string Path, long Size);

/// <summary>
/// Files a phone sends, in pieces: {"t":"file","id","name","size"}, then {"t":"chunk","id","data"} (base64, at most
/// <see cref="MaxChunk"/> bytes each), then {"t":"file-end","id"}. Written to a ".part" file in the folder and renamed
/// when complete under a cleaned, unused name. A file over <see cref="MaxSize"/>, a piece too many, or a phone that
/// leaves halfway drops the part.
/// </summary>
public sealed class PhoneInbox(string folder)
{
    public const long MaxSize = 200L << 20;
    public const int MaxChunk = 512 * 1024;
    public const int MaxOpen = 4;

    private sealed class Transfer(string phone, string name, long size, string part, FileStream stream)
    {
        public string Phone { get; } = phone;
        public string Name { get; } = name;
        public long Size { get; } = size;
        public string Part { get; } = part;
        public FileStream Stream { get; } = stream;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<(string, string), Transfer> _open = [];

    public string Folder => folder;

    /// <summary>Handles one of the three file messages. Returns the saved file when this one finished it.</summary>
    public ReceivedFile? Handle(string phone, JsonObject message)
    {
        string? t = Text(message, "t");
        string? id = Text(message, "id");
        if (id is null || id.Length > 40) return null;
        lock (_gate)
        {
            switch (t)
            {
                case "file":
                    {
                        Drop(phone, id);
                        long size = message["size"] is JsonValue v && v.TryGetValue(out long s) ? s : -1;
                        if (size < 0 || size > MaxSize || _open.Keys.Count(k => k.Item1 == phone) >= MaxOpen) return null;
                        Directory.CreateDirectory(folder);
                        string name = SafeName(Text(message, "name"));
                        string part = Path.Combine(folder, "." + Guid.NewGuid().ToString("N")[..12] + ".part");
                        _open[(phone, id)] = new Transfer(phone, name, size, part, new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None));
                        return null;
                    }
                case "chunk":
                    {
                        if (!_open.TryGetValue((phone, id), out var transfer)) return null;
                        byte[] data;
                        try
                        {
                            data = Convert.FromBase64String(Text(message, "data") ?? "");
                        }
                        catch (FormatException)
                        {
                            Drop(phone, id);
                            return null;
                        }
                        if (data.Length > MaxChunk || transfer.Stream.Length + data.Length > transfer.Size)
                        {
                            Drop(phone, id);
                            return null;
                        }
                        transfer.Stream.Write(data);
                        return null;
                    }
                case "file-end":
                    {
                        if (!_open.Remove((phone, id), out var transfer)) return null;
                        long length = transfer.Stream.Length;
                        transfer.Stream.Dispose();
                        if (length != transfer.Size)
                        {
                            TryDelete(transfer.Part);
                            return null;
                        }
                        string path = Unused(Path.Combine(folder, transfer.Name));
                        File.Move(transfer.Part, path);
                        return new ReceivedFile(phone, path, length);
                    }
                default:
                    return null;
            }
        }
    }

    /// <summary>A phone left: what it was sending is dropped.</summary>
    public void Abort(string phone)
    {
        lock (_gate)
            foreach (var key in _open.Keys.Where(k => k.Item1 == phone).ToArray())
                Drop(key.Item1, key.Item2);
    }

    /// <summary>Everything coming is dropped (the link stopped).</summary>
    public void AbortAll()
    {
        lock (_gate)
            foreach (var key in _open.Keys.ToArray())
                Drop(key.Item1, key.Item2);
    }

    public int Open
    {
        get
        {
            lock (_gate) return _open.Count;
        }
    }

    private void Drop(string phone, string id)
    {
        if (!_open.Remove((phone, id), out var transfer)) return;
        transfer.Stream.Dispose();
        TryDelete(transfer.Part);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A file name safe to save: no folders, no characters Windows refuses, no reserved device names, no leading dots
    /// (so nothing hides or reaches out of the folder), at most 120 characters with its extension kept.
    /// </summary>
    public static string SafeName(string? name)
    {
        name ??= "";
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0) name = name[(slash + 1)..];
        var bad = new HashSet<char>("<>:\"/\\|?*");
        var chars = name.Select(c => c < 32 || bad.Contains(c) ? '_' : c).ToArray();
        name = new string(chars).Trim().TrimStart('.').TrimEnd('.', ' ');
        if (name.Length == 0) name = "file";
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        if (ext.Length > 16) (stem, ext) = (name, "");
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        if (reserved.Contains(stem.ToUpperInvariant())) stem = "_" + stem;
        if (stem.Length + ext.Length > 120) stem = stem[..(120 - ext.Length)];
        return stem + ext;
    }

    /// <summary>The path, or "name (2).ext" and so on when it is taken.</summary>
    public static string Unused(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string next = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(next) && !Directory.Exists(next)) return next;
        }
    }

    internal static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}

/// <summary>What phones say besides files: their notifications, what they play, their battery.</summary>
public static class PhoneMessages
{
    public const string AppIdPrefix = "phone:";

    /// <summary>A phone notification ({"t":"notif","key","app","package","title","body","at"}) as a line in the center.</summary>
    public static NotificationItem? Notification(string phoneId, string phoneName, JsonObject m)
    {
        string? key = PhoneInbox.Text(m, "key");
        string title = Clip(PhoneInbox.Text(m, "title"), 120), body = Clip(PhoneInbox.Text(m, "body"), 400);
        if (key is null || key.Length > 200 || (title.Length == 0 && body.Length == 0)) return null;
        string app = Clip(PhoneInbox.Text(m, "app"), 40);
        string package = Clip(PhoneInbox.Text(m, "package"), 120);
        DateTime at = m["at"] is JsonValue v && v.TryGetValue(out long ms) && ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(ms, 253402300799000)).LocalDateTime
            : DateTime.Now;
        if (title.Length == 0) (title, body) = (body, "");
        return new NotificationItem(Key(phoneId, key), AppIdPrefix + phoneId + ":" + (package.Length > 0 ? package : app),
            (app.Length > 0 ? app : "Phone") + " · " + phoneName, title, body, at);
    }

    public static string Key(string phoneId, string key) => "p" + phoneId + "/" + key;

    /// <summary>What the phone plays ({"t":"media","title","artist","app","playing"}); null when nothing.</summary>
    public static PhoneMedia? Media(JsonObject m)
    {
        string title = Clip(PhoneInbox.Text(m, "title"), 120);
        if (title.Length == 0) return null;
        return new PhoneMedia(title, Clip(PhoneInbox.Text(m, "artist"), 120), Clip(PhoneInbox.Text(m, "app"), 40),
            m["playing"] is JsonValue v && v.TryGetValue(out bool p) && p);
    }

    /// <summary>The phone's battery ({"t":"battery","level","charging"}); null when the level is missing or wrong.</summary>
    public static PhoneBattery? Battery(JsonObject m) =>
        m["level"] is JsonValue v && v.TryGetValue(out int level) && level is >= 0 and <= 100
            ? new PhoneBattery(level, m["charging"] is JsonValue c && c.TryGetValue(out bool ch) && ch)
            : null;

    /// <summary>Text the phone copied ({"t":"clip","text"}), at most 100 000 characters.</summary>
    public static string? Clipboard(JsonObject m) => PhoneInbox.Text(m, "text") is { Length: > 0 and <= 100_000 } text ? text : null;

    /// <summary>The commands the PC sends to a phone's player.</summary>
    public static readonly string[] MediaCommands = ["play-pause", "next", "previous"];

    public static JsonObject MediaCommand(string command) => new() { ["t"] = "media-cmd", ["cmd"] = command };

    public static JsonObject ClipboardMessage(string text) => new() { ["t"] = "clip", ["text"] = text.Length > 100_000 ? text[..100_000] : text };

    public static JsonObject Ring() => new() { ["t"] = "ring" };

    private static string Clip(string? text, int max)
    {
        text = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length > max ? text[..(max - 1)] + "…" : text;
    }
}

public sealed record PhoneMedia(string Title, string Artist, string App, bool Playing);

public sealed record PhoneBattery(int Level, bool Charging);
