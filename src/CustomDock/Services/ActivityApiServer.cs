using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CustomDock.Core;

namespace CustomDock.Services;

/// <summary>
/// The local notch API: a small HTTP server on 127.0.0.1 only (never the network) that apps and scripts use to show live
/// activities. Off by default. Every request needs the token from Settings (Authorization: Bearer …, or X-DockHub-Token),
/// so a web page in a browser, which can't know it, can't use it.
/// <code>
/// POST   /v1/activities        {"id":"build","title":"Build","progress":40}   start, or update if it exists
/// PATCH  /v1/activities/build  {"progress":80}                                update
/// DELETE /v1/activities/build                                                 end
/// POST   /v1/alerts            {"title":"Done","detail":"…","seconds":8}      a moment's alert
/// GET    /v1/activities                                                       the activities apps show now
/// </code>
/// </summary>
public sealed class ActivityApiServer : IDisposable
{
    public const int DefaultPort = 47821;
    private const int MaxBody = 16 * 1024;
    private const string TokenFile = "notch-api-token.txt";

    private TcpListener? _listener;
    private CancellationTokenSource? _stop;

    public int Port { get; private set; }
    public bool Running => _listener is not null;
    public string? Error { get; private set; }

    public static string TokenPath => Path.Combine(AppPaths.Root, TokenFile);

    /// <summary>The token apps send; made on first use and kept in DockHub's folder.</summary>
    public static string Token()
    {
        try
        {
            if (File.Exists(TokenPath) && File.ReadAllText(TokenPath).Trim() is { Length: >= 32 } saved) return saved;
        }
        catch (IOException)
        {
            // Made again below.
        }
        return NewToken();
    }

    public static string NewToken()
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllText(TokenPath, token);
        return token;
    }

    public void Start(int port)
    {
        Stop();
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = port;
            Error = null;
            _stop = new CancellationTokenSource();
            _ = AcceptLoop(_listener, _stop.Token);
            Log.Info($"Notch API listening on 127.0.0.1:{port}");
        }
        catch (SocketException ex)
        {
            Error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? $"Port {port} is in use by another app." : ex.Message;
            Log.Error(ex, "Notch API couldn't start");
            _listener = null;
        }
    }

    public void Stop()
    {
        _stop?.Cancel();
        _stop = null;
        try { _listener?.Stop(); } catch (SocketException) { /* already stopped */ }
        _listener = null;
    }

    public void Dispose() => Stop();

    private static async Task AcceptLoop(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop); }
            catch (Exception) { return; }
            _ = Serve(client, stop);
        }
    }

    private static async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = client.GetStream();
                var raw = await ReadRequest(stream, timeout.Token);
                var (status, body) = raw is null ? (400, Fail("Bad request.")) : Handle(HttpRequestText.Parse(raw), Token());
                await Respond(stream, status, body, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // The client went away or was too slow.
            }
        }
    }

    /// <summary>The request's bytes up to the end of its body (Content-Length), or null when it is too big or broken.</summary>
    private static async Task<byte[]?> ReadRequest(NetworkStream stream, CancellationToken token)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int headerEnd = -1, length = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk, token);
            if (read == 0) return headerEnd < 0 ? null : buffer.ToArray();
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBody + 8192) return null;
            var data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            if (headerEnd < 0)
            {
                headerEnd = data.IndexOf("\r\n\r\n"u8);
                if (headerEnd < 0) continue;
                length = HttpRequestText.ContentLength(Encoding.ASCII.GetString(data[..headerEnd]));
                if (length < 0 || length > MaxBody) return null;
            }
            if (buffer.Length >= headerEnd + 4 + length) return buffer.ToArray();
        }
    }

    /// <summary>Answers one request. Pure apart from what ActivityHub does, so it can be tested.</summary>
    internal static (int Status, JsonObject Body) Handle(HttpRequestText? request, string token, Func<ActivityRequest, string?>? apply = null)
    {
        apply ??= ActivityHub.Apply;
        if (request is null) return (400, Fail("Bad request."));
        if (!request.HostIsLocal) return (403, Fail("Only localhost."));
        if (!request.HasToken(token)) return (401, Fail("Missing or wrong token. Copy it from DockHub's Settings › Appearance › Media notch."));

        var path = request.Path.TrimEnd('/');
        string? id = path.StartsWith("/v1/activities/", StringComparison.Ordinal) ? Uri.UnescapeDataString(path["/v1/activities/".Length..]) : null;
        try
        {
            switch (request.Method, path, id)
            {
                case ("GET", "/v1/activities", _):
                    return (200, new JsonObject { ["activities"] = new JsonArray(ActivityHub.Active.Select(a => (JsonNode)a.ToJson()).ToArray()) });
                case ("POST", "/v1/activities", _):
                    return Result(apply(ActivityRequest.FromJson(request.Json(), ActivityRequest.Kind.Start, Source(request))));
                case ("PATCH", _, { } updateId):
                    var update = request.Json();
                    update["id"] = updateId;
                    return Result(apply(ActivityRequest.FromJson(update, ActivityRequest.Kind.Update, Source(request))));
                case ("DELETE", _, { } endId):
                    return Result(apply(new ActivityRequest { Action = ActivityRequest.Kind.End, Id = endId }));
                case ("POST", "/v1/alerts", _):
                    return Result(apply(ActivityRequest.FromJson(request.Json(), ActivityRequest.Kind.Alert, Source(request))));
                default:
                    return (404, Fail("Unknown path. See docs/notch-api.md."));
            }
        }
        catch (FormatException ex)
        {
            return (400, Fail(ex.Message));
        }
    }

    private static string Source(HttpRequestText request) => request.Header("x-dockhub-source") is { Length: > 0 and <= 40 } name ? name : "Local API";

    private static (int, JsonObject) Result(string? problem)
        => problem is null ? (200, new JsonObject { ["ok"] = true })
            : (problem.StartsWith("No activity", StringComparison.Ordinal) ? 404
                : problem.Contains("turned off", StringComparison.Ordinal) ? 403 : 400, Fail(problem));

    private static JsonObject Fail(string message) => new() { ["ok"] = false, ["error"] = message };

    private static async Task Respond(NetworkStream stream, int status, JsonObject body, CancellationToken token)
    {
        byte[] content = Encoding.UTF8.GetBytes(body.ToJsonString());
        string reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
        await stream.WriteAsync(content, token);
    }
}

/// <summary>An HTTP request as read from the socket: method, path, headers and body text.</summary>
public sealed class HttpRequestText
{
    public string Method { get; private init; } = "";
    public string Path { get; private init; } = "";
    public string Body { get; private init; } = "";
    private Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    public static HttpRequestText? Parse(byte[] raw)
    {
        string text = Encoding.UTF8.GetString(raw);
        int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0) return null;
        var lines = text[..end].Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        string path = first[1];
        int query = path.IndexOf('?');
        return new HttpRequestText
        {
            Method = first[0].ToUpperInvariant(),
            Path = query >= 0 ? path[..query] : path,
            Body = text[(end + 4)..],
            Headers = headers,
        };
    }

    public static int ContentLength(string head)
    {
        foreach (var line in head.Split("\r\n"))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                return int.TryParse(line[(colon + 1)..].Trim(), out int length) ? length : -1;
        }
        return 0;
    }

    /// <summary>Host is localhost or 127.0.0.1 (a page that renamed itself to point at this PC is refused).</summary>
    public bool HostIsLocal
    {
        get
        {
            string host = Header("Host") ?? "";
            int colon = host.LastIndexOf(':');
            if (colon > 0 && !host.EndsWith(']')) host = host[..colon];
            return host is "localhost" or "127.0.0.1" or "[::1]";
        }
    }

    public bool HasToken(string token)
    {
        string? given = Header("X-DockHub-Token");
        if (given is null && Header("Authorization") is { } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            given = auth[7..].Trim();
        return given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token));
    }

    public JsonObject Json()
    {
        if (string.IsNullOrWhiteSpace(Body)) return new JsonObject();
        try
        {
            return JsonNode.Parse(Body) as JsonObject ?? throw new FormatException("The body must be a JSON object.");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new FormatException("The body isn't valid JSON: " + ex.Message);
        }
    }
}
