using System.Diagnostics;

namespace DockHub.Spike;

/// <summary>What happened, in memory: shown in the copied report and written into the measurement.</summary>
internal static class Log
{
    private static readonly List<string> Lines = [];
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Write(string text)
    {
        string line = $"{Clock.Elapsed.TotalSeconds,7:0.000}s {text}";
        lock (Lines)
        {
            Lines.Add(line);
            if (Lines.Count > 300) Lines.RemoveAt(0);
        }
        Debug.WriteLine(line);
    }

    public static string[] Snapshot()
    {
        lock (Lines) return [.. Lines];
    }
}
