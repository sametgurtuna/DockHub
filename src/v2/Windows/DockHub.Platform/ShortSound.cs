using System.Runtime.InteropServices;

namespace DockHub.Platform;

/// <summary>Plays a short WAV kept in memory, at once and without waiting; a new one replaces the one playing.</summary>
public static class ShortSound
{
    private const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_MEMORY = 0x4;

    private static readonly Dictionary<string, nint> Kept = [];

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(nint sound, nint module, uint flags);

    /// <param name="name">The sound's name: its bytes are asked for once, and stay in place while Windows may read them.</param>
    public static bool Play(string name, Func<byte[]> wav)
    {
        nint memory;
        lock (Kept)
            if (!Kept.TryGetValue(name, out memory))
            {
                byte[] bytes = wav();
                memory = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, memory, bytes.Length);
                Kept[name] = memory;
            }
        return PlaySound(memory, 0, SND_ASYNC | SND_NODEFAULT | SND_MEMORY);
    }
}
