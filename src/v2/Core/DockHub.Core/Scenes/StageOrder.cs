namespace DockHub.Core.Scenes;

/// <summary>
/// The order of the stage manager's side strip: the app sent away last comes first, an app that comes back on stage
/// leaves the strip, and apps that closed drop out. Kept apart from the windows so it can be tested.
/// </summary>
public static class StageOrder
{
    /// <summary>Puts <paramref name="key"/> at the top of the strip (once).</summary>
    public static void Park(List<string> strip, string key)
    {
        strip.Remove(key);
        strip.Insert(0, key);
    }

    /// <summary>Takes <paramref name="key"/> off the strip; true when it was on it.</summary>
    public static bool Take(List<string> strip, string key) => strip.Remove(key);

    /// <summary>Drops the apps that are no longer running.</summary>
    public static void Prune(List<string> strip, Func<string, bool> stillThere) => strip.RemoveAll(key => !stillThere(key));

    /// <summary>The apps the strip has room for, top first.</summary>
    public static IReadOnlyList<string> Shown(IReadOnlyList<string> strip, int room) => strip.Take(Math.Max(0, room)).ToList();
}
