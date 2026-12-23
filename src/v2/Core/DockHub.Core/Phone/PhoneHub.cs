using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace DockHub.Core.Phone;

/// <summary>Where paired phones' keys live (Windows' Credential Manager in the dock; memory in tests).</summary>
public interface IPhoneKeys
{
    byte[]? Get(string id);

    void Set(string id, byte[]? key);
}

/// <summary>A paired phone as the settings list it (its key is never here).</summary>
public sealed record PairedPhone(string Id, string Name, DateTimeOffset PairedAt);

/// <summary>
/// The PC's end of the phone link, without sockets: pairing (a one-time code for two minutes, three tries), the
/// handshake, and the messages of each connected phone. Only one link per phone: a new one replaces the old.
/// </summary>
public sealed class PhoneHub(IPhoneKeys keys, string pcName)
{
    public static readonly TimeSpan PairingOpen = TimeSpan.FromMinutes(2);
    public const int PairingTries = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SecureLink> _links = [];
    private string? _code;
    private byte[]? _pairKey;
    private DateTime _pairUntil;
    private int _tries;

    /// <summary>A phone paired: its id and the name it gave. Store it with the settings.</summary>
    public event Action<PairedPhone>? Paired;

    /// <summary>A message from a phone (its id, the message).</summary>
    public event Action<string, JsonObject>? Message;

    /// <summary>A phone connected (true) or left (false).</summary>
    public event Action<string, bool>? Connection;

    /// <summary>The code being shown while pairing is open, else null.</summary>
    public string? Code
    {
        get
        {
            lock (_gate) return _code is not null && DateTime.UtcNow < _pairUntil ? _code : null;
        }
    }

    public IReadOnlyCollection<string> Connected
    {
        get
        {
            lock (_gate) return [.. _links.Keys];
        }
    }

    /// <summary>Opens pairing for two minutes with a new code (the key is stretched now, off the caller's thread if it cares).</summary>
    public string StartPairing()
    {
        string code = PairingCode.New();
        var key = PhoneProtocol.PairKey(code);
        lock (_gate)
        {
            _code = code;
            _pairKey = key;
            _pairUntil = DateTime.UtcNow + PairingOpen;
            _tries = 0;
        }
        return code;
    }

    public void StopPairing()
    {
        lock (_gate)
        {
            _code = null;
            _pairKey = null;
        }
    }

    /// <summary>Only this computer and the local network: loopback, private (10/8, 172.16/12, 192.168/16), link-local, and IPv6 unique-local.</summary>
    public static bool LocalNetwork(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>Serves one connection until it closes. Returns at once (closing it) for an address outside the local network.</summary>
    public async Task ServeAsync(Stream stream, IPAddress remote, CancellationToken cancel = default)
    {
        if (!LocalNetwork(remote))
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return;
        }
        string? id = null;
        SecureLink? link = null;
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            var accepted = await PhoneHandshake.AcceptAsync(stream, KeyFor, handshake.Token).ConfigureAwait(false);
            if (accepted is not { } a)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                return;
            }
            link = a.Link;
            if (a.Who == PhoneProtocol.PairHello)
            {
                await PairAsync(link, handshake.Token).ConfigureAwait(false);
                return;
            }
            id = a.Who;
            SecureLink? old;
            lock (_gate)
            {
                _links.TryGetValue(id, out old);
                _links[id] = link;
            }
            old?.Dispose();
            Connection?.Invoke(id, true);
            await link.SendAsync(new JsonObject { ["t"] = "hello", ["pc"] = pcName }, cancel).ConfigureAwait(false);
            while (await link.ReceiveAsync(cancel).ConfigureAwait(false) is { } message)
            {
                if (message["t"]?.GetValue<string>() == "ping") await link.SendAsync(new JsonObject { ["t"] = "pong" }, cancel).ConfigureAwait(false);
                else Message?.Invoke(id, message);
            }
        }
        catch (Exception e) when (e is IOException or System.Security.Cryptography.CryptographicException or InvalidDataException
            or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException or ObjectDisposedException or FormatException)
        {
        }
        finally
        {
            bool mine = false;
            if (id is not null)
                lock (_gate)
                    if (_links.TryGetValue(id, out var current) && ReferenceEquals(current, link))
                    {
                        _links.Remove(id);
                        mine = true;
                    }
            link?.Dispose();
            if (mine) Connection?.Invoke(id!, false);
        }
    }

    /// <summary>Sends to a connected phone; false when it isn't connected.</summary>
    public async Task<bool> SendAsync(string id, JsonObject message)
    {
        SecureLink? link;
        lock (_gate) _links.TryGetValue(id, out link);
        if (link is null) return false;
        try
        {
            await link.SendAsync(message).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Forgets a phone: its key goes, and its link closes.</summary>
    public void Forget(string id)
    {
        keys.Set(id, null);
        Disconnect(id);
    }

    /// <summary>Closes a phone's link (it may connect again).</summary>
    public void Disconnect(string id)
    {
        SecureLink? link;
        lock (_gate)
        {
            _links.Remove(id, out link);
        }
        link?.Dispose();
    }

    private byte[]? KeyFor(string who)
    {
        if (who != PhoneProtocol.PairHello) return who.StartsWith("phone-", StringComparison.Ordinal) ? keys.Get(who) : null;
        lock (_gate)
        {
            if (_pairKey is null || DateTime.UtcNow >= _pairUntil) return null;
            // Every try counts, right or wrong: a fourth try finds pairing closed.
            if (++_tries > PairingTries)
            {
                _code = null;
                _pairKey = null;
                return null;
            }
            return _pairKey;
        }
    }

    private async Task PairAsync(SecureLink link, CancellationToken cancel)
    {
        var ask = await link.ReceiveAsync(cancel).ConfigureAwait(false);
        if (ask?["t"]?.GetValue<string>() != "pair") return;
        string name = ask["name"]?.GetValue<string>()?.Trim() is { Length: > 0 } n ? (n.Length > 40 ? n[..40] : n) : "Phone";
        string id = "phone-" + Convert.ToHexString(PhoneProtocol.Random(6)).ToLowerInvariant();
        byte[] key = PhoneProtocol.Random(PhoneProtocol.KeySize);
        keys.Set(id, key);
        // The code is used up: a second phone needs a new one.
        StopPairing();
        await link.SendAsync(new JsonObject { ["t"] = "paired", ["id"] = id, ["key"] = Convert.ToBase64String(key), ["pc"] = pcName }, cancel).ConfigureAwait(false);
        Paired?.Invoke(new PairedPhone(id, name, DateTimeOffset.Now));
    }
}
