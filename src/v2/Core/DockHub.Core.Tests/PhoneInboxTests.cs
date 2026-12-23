using System.Text.Json.Nodes;
using DockHub.Core.Phone;

namespace DockHub.Core.Tests;

public class PhoneInboxTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dockhub-inbox-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static JsonObject Start(string id, string name, long size) => new() { ["t"] = "file", ["id"] = id, ["name"] = name, ["size"] = size };

    private static JsonObject Chunk(string id, byte[] data) => new() { ["t"] = "chunk", ["id"] = id, ["data"] = Convert.ToBase64String(data) };

    private static JsonObject End(string id) => new() { ["t"] = "file-end", ["id"] = id };

    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData("../../evil.exe", "evil.exe")]
    [InlineData("C:\\Windows\\win.ini", "win.ini")]
    [InlineData(".hidden", "hidden")]
    [InlineData("a<b>c?.txt", "a_b_c_.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("", "file")]
    [InlineData("..", "file")]
    [InlineData("name. ", "name")]
    public void SafeNames(string given, string expected) => Assert.Equal(expected, PhoneInbox.SafeName(given));

    [Fact]
    public void LongNamesKeepTheirExtension()
    {
        string name = PhoneInbox.SafeName(new string('a', 300) + ".pdf");
        Assert.Equal(120, name.Length);
        Assert.EndsWith(".pdf", name);
    }

    [Fact]
    public void FileArrivesInPiecesUnderAnUnusedName()
    {
        var inbox = new PhoneInbox(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "note.txt"), "old");
        byte[] a = "hello "u8.ToArray(), b = "phone"u8.ToArray();
        Assert.Null(inbox.Handle("phone-1", Start("f1", "note.txt", a.Length + b.Length)));
        Assert.Null(inbox.Handle("phone-1", Chunk("f1", a)));
        Assert.Null(inbox.Handle("phone-1", Chunk("f1", b)));
        var saved = inbox.Handle("phone-1", End("f1"));
        Assert.NotNull(saved);
        Assert.Equal(Path.Combine(_dir, "note (2).txt"), saved.Path);
        Assert.Equal("hello phone", File.ReadAllText(saved.Path));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_dir, "note.txt")));
        Assert.Equal(0, inbox.Open);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public void TooMuchOrTooLittleIsDropped()
    {
        var inbox = new PhoneInbox(_dir);
        Assert.Null(inbox.Handle("p", Start("big", "x.bin", PhoneInbox.MaxSize + 1)));
        Assert.Equal(0, inbox.Open);

        inbox.Handle("p", Start("f", "x.bin", 3));
        inbox.Handle("p", Chunk("f", [1, 2, 3, 4]));
        Assert.Equal(0, inbox.Open);
        Assert.Null(inbox.Handle("p", End("f")));

        inbox.Handle("p", Start("g", "y.bin", 10));
        inbox.Handle("p", Chunk("g", [1]));
        Assert.Null(inbox.Handle("p", End("g")));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void LeavingDropsWhatWasComing()
    {
        var inbox = new PhoneInbox(_dir);
        inbox.Handle("p", Start("f", "x.bin", 10));
        inbox.Handle("q", Start("f", "x.bin", 10));
        inbox.Abort("p");
        Assert.Equal(1, inbox.Open);
        Assert.Null(inbox.Handle("p", End("f")));
        inbox.Abort("q");
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void NotificationsMediaBatteryAndClipboard()
    {
        var n = PhoneMessages.Notification("phone-1", "Pixel", new JsonObject
        {
            ["t"] = "notif", ["key"] = "k1", ["app"] = "WhatsApp", ["package"] = "com.whatsapp", ["title"] = "Ayşe", ["body"] = "Geliyorum\nbirazdan", ["at"] = 1766246400000,
        });
        Assert.NotNull(n);
        Assert.Equal("WhatsApp · Pixel", n.App);
        Assert.Equal("phone:phone-1:com.whatsapp", n.AppId);
        Assert.Equal("Geliyorum birazdan", n.Body);
        Assert.Equal(PhoneMessages.Key("phone-1", "k1"), n.Key);
        Assert.Null(PhoneMessages.Notification("p", "P", new JsonObject { ["key"] = "k" }));
        var bodyOnly = PhoneMessages.Notification("p", "P", new JsonObject { ["key"] = "k", ["body"] = "only" })!;
        Assert.Equal(("only", ""), (bodyOnly.Title, bodyOnly.Body));

        var media = PhoneMessages.Media(new JsonObject { ["title"] = "Song", ["artist"] = "Band", ["app"] = "Spotify", ["playing"] = true });
        Assert.Equal(new PhoneMedia("Song", "Band", "Spotify", true), media);
        Assert.Null(PhoneMessages.Media(new JsonObject { ["title"] = "" }));

        Assert.Equal(new PhoneBattery(57, true), PhoneMessages.Battery(new JsonObject { ["level"] = 57, ["charging"] = true }));
        Assert.Null(PhoneMessages.Battery(new JsonObject { ["level"] = 150 }));

        Assert.Equal("copied", PhoneMessages.Clipboard(new JsonObject { ["text"] = "copied" }));
        Assert.Null(PhoneMessages.Clipboard(new JsonObject { ["text"] = "" }));
        Assert.Equal("next", PhoneMessages.MediaCommand("next")["cmd"]!.GetValue<string>());
    }
}
