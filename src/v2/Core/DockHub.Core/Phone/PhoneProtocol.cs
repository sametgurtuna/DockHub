using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DockHub.Core.Phone;

/// <summary>
/// The phone link's wire format, shared byte for byte with the Android app (android/protocol). Plain TCP on the local
/// network; every frame is a 4-byte big-endian length and its bytes.
/// <para>
/// Handshake (three plain JSON frames): the phone says who it is ("pair" while pairing) and sends a random nonce; the
/// PC answers with its nonce and a proof (an HMAC of both nonces under the shared key); the phone answers with its
/// proof. Neither side sends the key. Pairing uses a key stretched from the one-time code the PC shows (PBKDF2, so a
/// recorded handshake can't be guessed offline); after it, each phone has its own random 32-byte key.
/// </para>
/// <para>
/// Then every frame is AES-256-GCM: a key per direction made from the shared key and both nonces, and a nonce that is
/// a counter (0, 1, 2, ...), never sent: a frame replayed, dropped or reordered fails, and the link closes.
/// </para>
/// </summary>
public static class PhoneProtocol
{
    public const int Version = 1;
    public const int DefaultPort = 47830;
    public const int MaxFrame = 1 << 20;
    public const int KeySize = 32;
    public const int NonceSize = 16;
    public const int PairIterations = 100_000;
    public const string PairHello = "pair";
    private static readonly byte[] PairSalt = "dockhub-pair-v1"u8.ToArray();

    // ---------------------------------------------------------------- Frames

    public static async Task WriteFrameAsync(Stream stream, byte[] payload, CancellationToken cancel = default)
    {
        if (payload.Length > MaxFrame) throw new InvalidDataException("frame too large");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
        await stream.WriteAsync(header, cancel).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>The next frame, or null when the other side closed.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancel = default)
    {
        var header = new byte[4];
        if (!await FillAsync(stream, header, cancel).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length < 0 || length > MaxFrame) throw new InvalidDataException("frame too large");
        var payload = new byte[length];
        if (!await FillAsync(stream, payload, cancel).ConfigureAwait(false)) throw new EndOfStreamException();
        return payload;
    }

    private static async Task<bool> FillAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), cancel).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException();
            }
            read += n;
        }
        return true;
    }

    public static byte[] Json(JsonObject o) => Encoding.UTF8.GetBytes(o.ToJsonString());

    public static JsonObject ParseJson(byte[] bytes) => JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("not a JSON object");

    // ---------------------------------------------------------------- Keys

    /// <summary>The key a pairing code stands for: PBKDF2-SHA256, 100,000 rounds, over the code without dashes, upper case.</summary>
    public static byte[] PairKey(string code)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(PairingCode.Normalize(code)), PairSalt, PairIterations, HashAlgorithmName.SHA256, KeySize);

    public static byte[] Proof(byte[] key, string who, byte[] phoneNonce, byte[] pcNonce) => Mac(key, "dockhub-" + who, phoneNonce, pcNonce);

    /// <summary>The two session keys: PC to phone, and phone to PC.</summary>
    public static (byte[] PcToPhone, byte[] PhoneToPc) SessionKeys(byte[] key, byte[] phoneNonce, byte[] pcNonce)
        => (Mac(key, "dockhub-s2c", phoneNonce, pcNonce), Mac(key, "dockhub-c2s", phoneNonce, pcNonce));

    private static byte[] Mac(byte[] key, string label, byte[] a, byte[] b)
    {
        byte[] data = [.. Encoding.ASCII.GetBytes(label), .. a, .. b];
        return HMACSHA256.HashData(key, data);
    }

    public static byte[] Random(int size) => RandomNumberGenerator.GetBytes(size);
}

/// <summary>The one-time code the PC shows while pairing: 12 letters and digits (about 60 bits), in groups of four.</summary>
public static class PairingCode
{
    // No 0/O, 1/I/L: read off a screen and typed on a phone.
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string New()
    {
        Span<char> chars = stackalloc char[12];
        for (int i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        string s = new(chars);
        return $"{s[..4]}-{s[4..8]}-{s[8..]}";
    }

    public static string Normalize(string code)
        => new([.. code.ToUpperInvariant().Where(c => c is not ('-' or ' '))]);
}

/// <summary>
/// AES-256-GCM in one direction, its nonce a counter both sides keep: 4 zero bytes, then the counter in 8 big-endian
/// bytes. A frame is the ciphertext and its 16-byte tag.
/// </summary>
public sealed class FrameCipher(byte[] key) : IDisposable
{
    private readonly AesGcm _aes = new(key, 16);
    private ulong _counter;

    public byte[] Seal(byte[] plain)
    {
        var output = new byte[plain.Length + 16];
        _aes.Encrypt(Nonce(), plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length));
        return output;
    }

    /// <summary>The plain bytes; throws when the frame isn't the next one, or was changed.</summary>
    public byte[] Open(byte[] frame)
    {
        if (frame.Length < 16) throw new CryptographicException("frame too short");
        var plain = new byte[frame.Length - 16];
        _aes.Decrypt(Nonce(), frame.AsSpan(0, plain.Length), frame.AsSpan(plain.Length), plain);
        return plain;
    }

    private byte[] Nonce()
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), _counter++);
        return nonce;
    }

    public void Dispose() => _aes.Dispose();
}

/// <summary>An open, checked link: JSON messages each way, sealed with <see cref="FrameCipher"/>.</summary>
public sealed class SecureLink(Stream stream, byte[] sendKey, byte[] receiveKey) : IDisposable
{
    private readonly FrameCipher _send = new(sendKey), _receive = new(receiveKey);
    private readonly SemaphoreSlim _writing = new(1, 1);

    public Stream Stream => stream;

    public async Task SendAsync(JsonObject message, CancellationToken cancel = default)
    {
        await _writing.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await PhoneProtocol.WriteFrameAsync(stream, _send.Seal(PhoneProtocol.Json(message)), cancel).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>The next message, or null when the link closed.</summary>
    public async Task<JsonObject?> ReceiveAsync(CancellationToken cancel = default)
    {
        var frame = await PhoneProtocol.ReadFrameAsync(stream, cancel).ConfigureAwait(false);
        return frame is null ? null : PhoneProtocol.ParseJson(_receive.Open(frame));
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
        _writing.Dispose();
        stream.Dispose();
    }
}

/// <summary>The two ends of the handshake. The PC's side looks the key up from who the phone says it is.</summary>
public static class PhoneHandshake
{
    /// <summary>
    /// The PC's side. <paramref name="keyFor"/> gives the key for a phone id ("pair" while pairing is open), or null to
    /// refuse. Returns the link and who it is, or null when the phone couldn't prove it holds the key.
    /// </summary>
    public static async Task<(SecureLink Link, string Who)?> AcceptAsync(Stream stream, Func<string, byte[]?> keyFor, CancellationToken cancel = default)
    {
        var hello = PhoneProtocol.ParseJson(await PhoneProtocol.ReadFrameAsync(stream, cancel).ConfigureAwait(false) ?? throw new EndOfStreamException());
        if (hello["v"]?.GetValue<int>() != PhoneProtocol.Version) return null;
        string who = hello["hello"]?.GetValue<string>() ?? "";
        byte[] phoneNonce = Bytes(hello["nonce"]);
        if (phoneNonce.Length != PhoneProtocol.NonceSize || who.Length is 0 or > 64 || keyFor(who) is not { Length: PhoneProtocol.KeySize } key) return null;
        byte[] pcNonce = PhoneProtocol.Random(PhoneProtocol.NonceSize);
        await PhoneProtocol.WriteFrameAsync(stream, PhoneProtocol.Json(new JsonObject
        {
            ["v"] = PhoneProtocol.Version,
            ["nonce"] = Convert.ToBase64String(pcNonce),
            ["proof"] = Convert.ToBase64String(PhoneProtocol.Proof(key, "pc", phoneNonce, pcNonce)),
        }), cancel).ConfigureAwait(false);
        var answer = PhoneProtocol.ParseJson(await PhoneProtocol.ReadFrameAsync(stream, cancel).ConfigureAwait(false) ?? throw new EndOfStreamException());
        if (!CryptographicOperations.FixedTimeEquals(Bytes(answer["proof"]), PhoneProtocol.Proof(key, "phone", phoneNonce, pcNonce))) return null;
        var (toPhone, toPc) = PhoneProtocol.SessionKeys(key, phoneNonce, pcNonce);
        return (new SecureLink(stream, toPhone, toPc), who);
    }

    /// <summary>The phone's side (the app has the same in Kotlin; here for tests and the measurement). Null when the PC's proof is wrong.</summary>
    public static async Task<SecureLink?> ConnectAsync(Stream stream, string who, byte[] key, CancellationToken cancel = default)
    {
        byte[] phoneNonce = PhoneProtocol.Random(PhoneProtocol.NonceSize);
        await PhoneProtocol.WriteFrameAsync(stream, PhoneProtocol.Json(new JsonObject
        {
            ["v"] = PhoneProtocol.Version,
            ["hello"] = who,
            ["nonce"] = Convert.ToBase64String(phoneNonce),
        }), cancel).ConfigureAwait(false);
        var reply = await PhoneProtocol.ReadFrameAsync(stream, cancel).ConfigureAwait(false);
        if (reply is null) return null;
        var o = PhoneProtocol.ParseJson(reply);
        byte[] pcNonce = Bytes(o["nonce"]);
        if (pcNonce.Length != PhoneProtocol.NonceSize || !CryptographicOperations.FixedTimeEquals(Bytes(o["proof"]), PhoneProtocol.Proof(key, "pc", phoneNonce, pcNonce))) return null;
        await PhoneProtocol.WriteFrameAsync(stream, PhoneProtocol.Json(new JsonObject { ["proof"] = Convert.ToBase64String(PhoneProtocol.Proof(key, "phone", phoneNonce, pcNonce)) }), cancel).ConfigureAwait(false);
        var (toPhone, toPc) = PhoneProtocol.SessionKeys(key, phoneNonce, pcNonce);
        return new SecureLink(stream, toPc, toPhone);
    }

    private static byte[] Bytes(JsonNode? node)
    {
        try
        {
            return node is JsonValue v && v.TryGetValue(out string? s) ? Convert.FromBase64String(s) : [];
        }
        catch (FormatException)
        {
            return [];
        }
    }
}
