using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>
/// session.json, what must survive a crash, shared with DockHub 1.x (same names, camelCase). Whichever version runs
/// next puts the taskbar back if the last one died while it was hidden. Kept as a tree: fields only 1.x knows (its
/// crash loop guard) are written back untouched. Never throws: a broken file reads as empty.
/// </summary>
public sealed class SessionFile(string path)
{
    private static readonly Lock Gate = new();

    public string FilePath { get; } = path;

    public JsonObject Read()
    {
        lock (Gate) return ReadUnlocked();
    }

    /// <summary>Reads, changes and writes in one step, so fields written meanwhile are kept.</summary>
    public void Update(Action<JsonObject> change)
    {
        lock (Gate)
        {
            var root = ReadUnlocked();
            change(root);
            try { JsonFiles.WriteAtomic(FilePath, root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Log.Warn("session.json not written: " + e.Message);
            }
        }
    }

    /// <summary>The taskbar's state before DockHub hid it, when the last session left it hidden.</summary>
    public int? HiddenTaskbarState
    {
        get
        {
            var root = Read();
            return root.GetBool("taskbarHidden", false) ? root.GetInt("originalTaskbarState", 0) : null;
        }
    }

    public void TaskbarHidden(int originalState) => Update(s =>
    {
        s["taskbarHidden"] = true;
        s["originalTaskbarState"] = originalState;
    });

    public void TaskbarRestored() => Update(s =>
    {
        s["taskbarHidden"] = false;
        s["originalTaskbarState"] = 0;
    });

    /// <summary>The session that started then and never reached <see cref="Ended"/> ended unexpectedly.</summary>
    public void Started(DateTimeOffset now) => Update(s =>
    {
        s["runningSince"] = now.LocalDateTime.ToString("o");
        s["cleanExit"] = false;
    });

    public void Ended() => Update(s =>
    {
        s["runningSince"] = null;
        s["cleanExit"] = true;
    });

    /// <summary>The last session started and never ended cleanly (it crashed, or Windows was switched off under it).</summary>
    public bool LastEndedUnexpectedly
    {
        get
        {
            var root = Read();
            return !root.GetBool("cleanExit", true) && root["runningSince"] is JsonValue;
        }
    }

    private JsonObject ReadUnlocked()
    {
        try
        {
            if (File.Exists(FilePath) && JsonFiles.ReadObject(FilePath) is { } root) return root;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Log.Warn("session.json unreadable: " + e.Message);
        }
        return [];
    }
}
