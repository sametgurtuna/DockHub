using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.Json.Nodes;
using DockHub.Core.Diagnostics;
using DockHub.Core.Drawing;
using DockHub.Core.Protocol;
using Microsoft.UI.Dispatching;
using Windows.UI.Input.Inking;

namespace DockHub.Widgets;

/// <summary>
/// 1.x's "drawing": a small board to sketch on, with the drawing's picture on the dock. The drawing is kept in 1.x's file
/// (data\drawing-id.json) under a name of its own; one made in 1.x is read from its ink the first time.
/// </summary>
internal sealed class DrawingWidget : DockWidget
{
    private readonly Sketch _sketch = new();
    private DispatcherQueueTimer? _save;
    private bool _loading;

    private string FilePath => Path.Combine(Host.Store.Paths.Data, $"drawing-{Id}.json");

    public override void Start()
    {
        _save = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _save.Interval = TimeSpan.FromSeconds(1.5);
        _save.IsRepeating = false;
        _save.Tick += (_, _) => Write();
        _sketch.Changed += () =>
        {
            if (!_loading) _save.Start();
            Redraw();
        };
        _ = LoadAsync();
    }

    public override void Stop()
    {
        if (DockHub.Drawing.DrawingWindow.Current is { } open && open.Sketch == _sketch) open.Close();
        if (_save is { IsRunning: true })
        {
            _save.Stop();
            Write();
        }
        base.Stop();
    }

    public override void Press(string action, string? text)
    {
        if (action == "open") DockHub.Drawing.DrawingWindow.Toggle(Host, _sketch);
    }

    public override (JsonObject Root, double Width, JsonObject? Panel) Draw()
    {
        if (_sketch.Strokes.Count == 0) return (View.Button("open", View.Glyph(0xE70F, 18)), 44, null);
        var (rows, palette) = _sketch.Thumbnail(DockHub.Drawing.DrawingWindow.BoardWidth, DockHub.Drawing.DrawingWindow.BoardHeight, 24, 15);
        return (View.Button("open", View.Pixels(rows, palette, Compact ? 1.4 : 1.8)), Compact ? 44 : 54, null);
    }

    private async Task LoadAsync()
    {
        string file = FilePath;
        try
        {
            if (!File.Exists(file)) return;
            var saved = JsonNode.Parse(await File.ReadAllTextAsync(file)) as JsonObject;
            var strokes = saved?["strokes"] is JsonArray own ? Sketch.FromJson(own)
                : saved?["ink"] is JsonValue ink && ink.TryGetValue(out string? data) ? await FromInkAsync(data) : [];
            // Drawn on already while the file was read: that stays.
            if (_sketch.Strokes.Count > 0 || strokes.Count == 0) return;
            _loading = true;
            _sketch.Load(strokes);
        }
        catch (Exception e)
        {
            Log.Warn("drawing: " + e.Message.Split('\n')[0].Trim());
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>1.x's drawing: Windows' ink format in base64.</summary>
    private static async Task<IReadOnlyList<SketchStroke>> FromInkAsync(string data)
    {
        if (data.Length == 0) return [];
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(Convert.FromBase64String(data).AsBuffer());
        stream.Seek(0);
        var container = new InkStrokeContainer();
        await container.LoadAsync(stream);
        var strokes = new List<SketchStroke>();
        foreach (var stroke in container.GetStrokes())
        {
            var look = stroke.DrawingAttributes;
            var points = new List<double>();
            foreach (var p in stroke.GetInkPoints())
            {
                var at = System.Numerics.Vector2.Transform(new((float)p.Position.X, (float)p.Position.Y), stroke.PointTransform);
                points.Add(at.X);
                points.Add(at.Y);
            }
            strokes.Add(new SketchStroke($"#{look.Color.R:X2}{look.Color.G:X2}{look.Color.B:X2}", look.Size.Width, look.DrawAsHighlighter, points));
        }
        return strokes;
    }

    private void Write()
    {
        string file = FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // 1.x's own field stays: going back to 1.7 shows the drawing as it was there.
            JsonObject saved = [];
            try { if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject had) saved = had; }
            catch (JsonException) { }
            saved["strokes"] = _sketch.ToJson();
            File.WriteAllText(file + ".tmp", saved.ToJsonString());
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("drawing: " + e.Message);
        }
    }
}
