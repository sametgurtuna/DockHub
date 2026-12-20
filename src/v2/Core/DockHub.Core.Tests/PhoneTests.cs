using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DockHub.Core.Phone;

namespace DockHub.Core.Tests;

public class PhoneTests
{
    private sealed class Keys : IPhoneKeys
    {
        public readonly Dictionary<string, byte[]> All = [];
        public byte[]? Get(string id) => All.GetValueOrDefault(id);
        public void Set(string id, byte[]? key)
        {
            if (key is null) All.Remove(id);
            else All[id] = key;
        }
    }

    /// <summary>The same numbers the Android app's tests check (android/protocol), so both ends agree byte for byte.</summary>
    [Fact]
    public void Keys_and_frames_match_the_android_vectors()
    {
        byte[] phoneNonce = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];
        byte[] pcNonce = [.. Enumerable.Range(16, 16).Select(i => (byte)i)];
        byte[] key = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];
        Assert.Equal("ABCD2345EFGH", PairingCode.Normalize("abcd-2345 efgh"));
        string pair = Convert.ToHexString(PhoneProtocol.PairKey("ABCD-2345-EFGH")).ToLowerInvariant();
        string proof = Convert.ToHexString(PhoneProtocol.Proof(key, "pc", phoneNonce, pcNonce)).ToLowerInvariant();
        var (toPhone, toPc) = PhoneProtocol.SessionKeys(key, phoneNonce, pcNonce);
        using var cipher = new FrameCipher(toPhone);
        cipher.Seal("x"u8.ToArray());
        string second = Convert.ToHexString(cipher.Seal(Encoding.UTF8.GetBytes("""{"t":"pong"}"""))).ToLowerInvariant();
        Assert.Equal(Vectors.Pair, pair);
        Assert.Equal(Vectors.Proof, proof);
        Assert.Equal(Vectors.ToPhone, Convert.ToHexString(toPhone).ToLowerInvariant());
        Assert.Equal(Vectors.ToPc, Convert.ToHexString(toPc).ToLowerInvariant());
        Assert.Equal(Vectors.SecondFrame, second);
    }

    [Fact]
    public void Frames_out_of_order_or_changed_fail()
    {
        byte[] key = PhoneProtocol.Random(32);
        using var send = new FrameCipher(key);
        using var receive = new FrameCipher(key);
        var a = send.Seal("one"u8.ToArray());
        var b = send.Seal("two"u8.ToArray());
        Assert.Throws<System.Security.Cryptography.AuthenticationTagMismatchException>(() => receive.Open(b));
        using var fresh = new FrameCipher(key);
        Assert.Equal("one"u8.ToArray(), fresh.Open(a));
        b[0] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => fresh.Open(b));
    }

    [Fact]
    public void Only_the_local_network_may_connect()
    {
        foreach (string ok in new[] { "127.0.0.1", "10.1.2.3", "172.20.0.5", "192.168.1.40", "169.254.3.3", "::1", "fe80::1", "fd00::5", "::ffff:192.168.0.2" })
            Assert.True(PhoneHub.LocalNetwork(IPAddress.Parse(ok)), ok);
        foreach (string bad in new[] { "8.8.8.8", "172.32.0.1", "100.64.0.1", "2001:db8::1", "::ffff:8.8.8.8" })
            Assert.False(PhoneHub.LocalNetwork(IPAddress.Parse(bad)), bad);
    }

    private static async Task<(PhoneHub Hub, Keys Keys, TcpListener Listener)> Serve()
    {
        var keys = new Keys();
        var hub = new PhoneHub(keys, "Test PC");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (Exception) { return; }
                _ = hub.ServeAsync(client.GetStream(), ((IPEndPoint)client.Client.RemoteEndPoint!).Address);
            }
        });
        await Task.Yield();
        return (hub, keys, listener);
    }

    private static async Task<NetworkStream> Dial(TcpListener listener)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        return client.GetStream();
    }

    [Fact]
    public async Task A_phone_pairs_then_talks_and_a_wrong_code_gets_nothing()
    {
        var (hub, keys, listener) = await Serve();
        try
        {
            string code = hub.StartPairing();
            PairedPhone? paired = null;
            hub.Paired += p => paired = p;

            // A wrong code: the handshake fails, nothing is given.
            using (var wrong = await PhoneHandshake.ConnectAsync(await Dial(listener), PhoneProtocol.PairHello, PhoneProtocol.PairKey("AAAA-BBBB-CCCC")))
                Assert.Null(wrong);

            using (var link = await PhoneHandshake.ConnectAsync(await Dial(listener), PhoneProtocol.PairHello, PhoneProtocol.PairKey(code.ToLowerInvariant())))
            {
                Assert.NotNull(link);
                await link!.SendAsync(new JsonObject { ["t"] = "pair", ["name"] = "Pixel" });
                var reply = await link.ReceiveAsync();
                Assert.Equal("paired", reply!["t"]!.GetValue<string>());
                string id = reply["id"]!.GetValue<string>();
                byte[] key = Convert.FromBase64String(reply["key"]!.GetValue<string>());
                Assert.Equal(key, keys.Get(id));
                Assert.Null(hub.Code);

                var got = new TaskCompletionSource<JsonObject>();
                hub.Message += (from, m) => { if (from == id) got.TrySetResult(m); };
                using var talk = await PhoneHandshake.ConnectAsync(await Dial(listener), id, key);
                Assert.NotNull(talk);
                Assert.Equal("hello", (await talk!.ReceiveAsync())!["t"]!.GetValue<string>());
                await talk.SendAsync(new JsonObject { ["t"] = "notification", ["title"] = "Ayşe", ["text"] = "Selam" });
                Assert.Equal("Selam", (await got.Task.WaitAsync(TimeSpan.FromSeconds(5)))["text"]!.GetValue<string>());
                for (int i = 0; i < 50 && hub.Connected.Count == 0; i++) await Task.Delay(20);
                Assert.True(await hub.SendAsync(id, new JsonObject { ["t"] = "clipboard", ["text"] = "hi" }));
                Assert.Equal("hi", (await talk.ReceiveAsync())!["text"]!.GetValue<string>());
                Assert.Equal("Pixel", paired!.Name);

                // Forgotten: the key is gone and a new handshake is refused.
                hub.Forget(id);
                using var again = await PhoneHandshake.ConnectAsync(await Dial(listener), id, key);
                Assert.Null(again);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Pairing_closes_after_three_tries()
    {
        var (hub, _, listener) = await Serve();
        try
        {
            string code = hub.StartPairing();
            for (int i = 0; i < PhoneHub.PairingTries; i++)
                using (var wrong = await PhoneHandshake.ConnectAsync(await Dial(listener), PhoneProtocol.PairHello, PhoneProtocol.PairKey("AAAA-BBBB-CCCC")))
                    Assert.Null(wrong);
            using var right = await PhoneHandshake.ConnectAsync(await Dial(listener), PhoneProtocol.PairHello, PhoneProtocol.PairKey(code));
            Assert.Null(right);
            Assert.Null(hub.Code);
        }
        finally
        {
            listener.Stop();
        }
    }
}

internal static class Vectors
{
    public const string Pair = "8390226fdcf3c453a8b888797b432681e5c745eff25470146543b3ed5ef8cf78";
    public const string Proof = "d075e0c5ab33c49404b0509da9f2731fce6092e905563339316ccf49aa7b7174";
    public const string ToPhone = "e4216593e1dc2cc9c75442f4bb95008b8af0df2b3ee30d42673ef091976f0f98";
    public const string ToPc = "cb518f2c600b242b1c418ada6b39dfa7cd9a0fabc03a04fce2253340c4209d2d";
    public const string SecondFrame = "d834f00406392751bb181ce662b53c2b88abe0866b010551e6bcba7d";
}
