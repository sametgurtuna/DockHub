using System.Text;

namespace DockHub.Core.Protocol;

/// <summary>
/// Reads newline-separated UTF-8 lines from a stream with a length limit: a line longer than the limit is skipped
/// whole (and counted), so a widget can't make the dock hold an endless line in memory.
/// </summary>
public sealed class LineReader(Stream stream, int maxBytes = WidgetProtocol.MaxLineBytes)
{
    private readonly byte[] _buffer = new byte[16 * 1024];
    private readonly MemoryStream _line = new();
    private int _start;
    private int _end;
    private bool _skipping;

    /// <summary>Lines dropped for being too long.</summary>
    public int Dropped { get; private set; }

    /// <summary>The next line without its newline, or null at the end of the stream.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken cancel = default)
    {
        while (true)
        {
            for (int i = _start; i < _end; i++)
            {
                if (_buffer[i] != (byte)'\n') continue;
                Append(i);
                _start = i + 1;
                if (_skipping)
                {
                    _skipping = false;
                    continue;
                }
                string line = Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length).TrimEnd('\r');
                _line.SetLength(0);
                return line;
            }
            Append(_end);
            _start = _end = 0;
            int read = await stream.ReadAsync(_buffer, cancel).ConfigureAwait(false);
            if (read == 0)
            {
                if (_line.Length == 0 || _skipping) return null;
                string last = Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length);
                _line.SetLength(0);
                return last;
            }
            _end = read;
        }
    }

    /// <summary>Adds buffer[_start..end) to the current line, or drops the line once it is over the limit.</summary>
    private void Append(int end)
    {
        if (_skipping) return;
        int count = end - _start;
        if (_line.Length + count > maxBytes)
        {
            _line.SetLength(0);
            _skipping = true;
            Dropped++;
            return;
        }
        _line.Write(_buffer, _start, count);
    }
}
