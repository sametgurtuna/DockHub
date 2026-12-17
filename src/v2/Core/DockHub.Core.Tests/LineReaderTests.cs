using System.Text;
using DockHub.Core.Protocol;

namespace DockHub.Core.Tests;

public class LineReaderTests
{
    private static async Task<List<string>> ReadAll(LineReader reader)
    {
        var lines = new List<string>();
        while (await reader.ReadLineAsync() is { } line) lines.Add(line);
        return lines;
    }

    [Fact]
    public async Task Reads_lines_across_buffer_edges_and_without_a_last_newline()
    {
        string a = new('a', 20_000), b = "{\"t\":\"heartbeat\"}", c = "ü€ last";
        var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes($"{a}\n{b}\r\n{c}")));
        Assert.Equal([a, b, c], await ReadAll(reader));
    }

    [Fact]
    public async Task A_line_over_the_limit_is_dropped_whole()
    {
        string big = new('x', 5000);
        var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes($"one\n{big}\ntwo\n{big}")), maxBytes: 1000);
        Assert.Equal(["one", "two"], await ReadAll(reader));
        Assert.Equal(2, reader.Dropped);
    }

    [Fact]
    public async Task A_line_exactly_at_the_limit_is_kept()
    {
        string edge = new('y', 1000);
        var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes($"{edge}\nnext\n")), maxBytes: 1000);
        Assert.Equal([edge, "next"], await ReadAll(reader));
    }
}
