using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockHub.Core.Settings;

/// <summary>Reading settings files leniently and writing them so that a crash mid-write never leaves half a file.</summary>
public static class JsonFiles
{
    /// <summary>As 1.x reads: comments and trailing commas are allowed (people edit these files by hand).</summary>
    public static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The file's top-level object; null when it holds something else. Throws on broken JSON.</summary>
    public static JsonObject? ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path), documentOptions: Lenient) as JsonObject;

    /// <summary>Writes to a temporary file, flushes it to the disk, then puts it in place in one step.</summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public static void WriteAtomic(string path, JsonNode node) => WriteAtomic(path, node.ToJsonString(Indented));
}
