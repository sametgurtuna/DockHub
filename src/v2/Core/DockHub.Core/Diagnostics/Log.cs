using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DockHub.Core.Diagnostics;

/// <summary>
/// DockHub's log: lines with the time since start, kept in memory (for the report the user copies) and written to
/// logs\dockhub.log, which is rolled over at 1 MB (one old file kept). Never throws.
/// </summary>
public static class Log
{
    private const int MemoryLines = 300;
    private const long MaxFileBytes = 1024 * 1024;

    private static readonly Lock Gate = new();
    private static readonly Queue<string> Recent = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static string? _file;

    /// <summary>Starts writing to a file in the folder as well (until then lines stay in memory only).</summary>
    public static void WriteTo(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            lock (Gate)
            {
                _file = Path.Combine(folder, "dockhub.log");
                File.AppendAllText(_file, $"{Environment.NewLine}--- {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} DockHub {typeof(Log).Assembly.GetName().Version}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _file = null;
        }
    }

    public static void Info(string message) => Write("info", message);

    public static void Warn(string message) => Write("warn", message);

    public static void Error(string message, Exception? exception = null) => Write("error", exception is null ? message : $"{message}: {exception}");

    public static IReadOnlyList<string> Snapshot()
    {
        lock (Gate) return [.. Recent];
    }

    private static void Write(string level, string message)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"{Clock.Elapsed.TotalSeconds,8:0.000}s {level,-5} {message}");
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (Recent.Count > MemoryLines) Recent.Dequeue();
            if (_file is null) return;
            try
            {
                if (File.Exists(_file) && new FileInfo(_file).Length > MaxFileBytes) File.Move(_file, _file + ".old", overwrite: true);
                File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The memory copy is still there.
            }
        }
    }
}
