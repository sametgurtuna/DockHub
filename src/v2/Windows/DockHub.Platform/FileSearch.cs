using System.Data.OleDb;
using DockHub.Core.Diagnostics;
using DockHub.Core.Start;

namespace DockHub.Platform;

/// <summary>A file or folder the index found.</summary>
public sealed record FileHit(string Path, string Name, DateTime? Modified, bool IsFolder);

/// <summary>
/// The Start menu's file search, 1.x's launcher's: asks the Windows Search index (the one File Explorer uses) for files
/// and folders in the user's folder, AppData left out (see <see cref="WindowsSearchQuery"/>). Runs off the UI thread and
/// stops when cancelled. When Windows Search is off or missing it quietly finds nothing and tries again ten minutes later.
/// </summary>
public static class FileSearch
{
    private const string ConnectionString = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';";
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private static DateTime s_unavailableUntil;

    public static Task<IReadOnlyList<FileHit>> SearchAsync(string text, CancellationToken token)
    {
        if (DateTime.UtcNow < s_unavailableUntil) return Task.FromResult<IReadOnlyList<FileHit>>([]);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(profile)) return Task.FromResult<IReadOnlyList<FileHit>>([]);
        string? sql = WindowsSearchQuery.Build(text, profile, new[] { System.IO.Path.Combine(profile, "AppData") });
        if (sql is null) return Task.FromResult<IReadOnlyList<FileHit>>([]);
        return Task.Run(() => Run(sql, token), token);
    }

    private static IReadOnlyList<FileHit> Run(string sql, CancellationToken token)
    {
        var hits = new List<FileHit>();
        try
        {
            using var connection = new OleDbConnection(ConnectionString);
            connection.Open();
            using var command = new OleDbCommand(sql, connection) { CommandTimeout = 5 };
            using var registration = token.Register(() =>
            {
                try
                {
                    command.Cancel();
                }
                catch (Exception)
                {
                    // The query may just have finished.
                }
            });
            using var reader = command.ExecuteReader();
            while (!token.IsCancellationRequested && reader.Read())
            {
                if (reader.GetValue(0) is not string path || string.IsNullOrEmpty(path)) continue;
                string name = reader.GetValue(1) as string ?? System.IO.Path.GetFileName(path);
                DateTime? modified = reader.GetValue(2) is DateTime date ? date.ToLocalTime() : null;
                bool folder = string.Equals(reader.GetValue(3) as string, "Directory", StringComparison.OrdinalIgnoreCase);
                hits.Add(new FileHit(path, name, modified, folder));
            }
        }
        catch (Exception e) when (token.IsCancellationRequested)
        {
            Log.Info("file search cancelled: " + e.Message);
        }
        catch (Exception e)
        {
            // Windows Search is off (the WSearch service is disabled) or not installed.
            s_unavailableUntil = DateTime.UtcNow + RetryAfter;
            Log.Warn("file search unavailable: " + e.Message);
        }
        token.ThrowIfCancellationRequested();
        return hits;
    }
}
