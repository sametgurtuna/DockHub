using System.Buffers.Binary;
using System.Text;
using DockHub.Core.Tray;

namespace DockHub.Core.Tests;

public class TrayTests
{
    private static byte[] Wire(uint action, uint window, uint id, uint flags, string tip = "", uint state = 0, uint mask = 0, uint version = 0, Guid guid = default, uint size = 956)
    {
        var d = new byte[8 + 956];
        void U(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(at), v);
        U(0, 0x34753423); U(4, action);
        U(8, size); U(12, window); U(16, id); U(20, flags); U(24, 0x8001); U(28, 77);
        Encoding.Unicode.GetBytes(tip).CopyTo(d, 32);
        U(288, state); U(292, mask); U(808, version);
        guid.ToByteArray().CopyTo(d, 944);
        return d;
    }

    private static TrayMessage M(uint action, uint flags = 7, uint window = 5, string tip = "", uint state = 0, uint mask = 0, uint version = 0, Guid guid = default) =>
        TrayMessage.Parse(Wire(action, window, 9, flags, tip, state, mask, version, guid))!;

    [Fact]
    public void Reads_what_windows_sends()
    {
        var guid = Guid.NewGuid();
        var m = M(0, 7 | TrayMessage.HasGuid, tip: "Müzik çalar", guid: guid);
        Assert.Equal((TrayAction.Add, 5u, 9u, 0x8001u, 77u, "Müzik çalar", guid), (m.Action, m.Window, m.Id, m.Callback, m.Icon, m.Tip, m.Guid));
        Assert.Null(TrayMessage.Parse(new byte[20]));
        Assert.Null(TrayMessage.Parse(Wire(9, 1, 1, 0)));
        // The oldest structure: a short tip and nothing after it.
        Assert.Equal("eski", TrayMessage.Parse(Wire(0, 5, 9, 7, "eski", size: 88))!.Tip);
    }

    [Fact]
    public void Icons_come_change_hide_and_go()
    {
        var list = new TrayList();
        Assert.Null(list.Apply(M(1, TrayMessage.HasTip), _ => "a.exe"));
        list.Apply(M(0, tip: "one"), _ => @"C:\a.exe");
        list.Apply(M(1, TrayMessage.HasTip, tip: "two"), _ => "other");
        list.Apply(M(4, version: 4), _ => "");
        var icon = Assert.Single(list.Visible);
        Assert.Equal(("two", 4u, @"C:\a.exe:9"), (icon.Tip, icon.Version, icon.Key));
        list.Apply(M(1, TrayMessage.HasState, state: 1, mask: 1), _ => "");
        Assert.Empty(list.Visible);
        list.Apply(M(1, TrayMessage.HasState, state: 0, mask: 1), _ => "");
        Assert.Single(list.Visible);
        list.Apply(M(2), _ => "");
        Assert.Empty(list.All);
    }

    [Fact]
    public void A_guid_names_the_icon_even_from_a_new_window()
    {
        var guid = Guid.NewGuid();
        var list = new TrayList();
        list.Apply(M(0, 7 | TrayMessage.HasGuid, guid: guid), _ => "a");
        list.Apply(M(0, 7 | TrayMessage.HasGuid, window: 6, guid: guid), _ => "a");
        Assert.Equal(6u, Assert.Single(list.All).Window);
        Assert.Single(list.RemoveDead(w => w != 6));
        Assert.Empty(list.All);
    }

    [Fact]
    public void Clicks_are_told_as_explorer_tells_them()
    {
        Assert.Equal([0x201u, 0x202u], TrayClicks.Click(TrayButton.Left, 0, false));
        Assert.Equal([0x203u, 0x202u], TrayClicks.Click(TrayButton.Left, 4, true));
        Assert.Equal([0x204u, 0x205u, 0x7Bu], TrayClicks.Click(TrayButton.Right, 4, false));
        var icon = new TrayIcon(1, 9, Guid.Empty, "a");
        Assert.Equal(((nint)9, (nint)0x205), TrayClicks.Args(icon, 0x205, 100, 200));
        var list = new TrayList();
        list.Apply(M(0), _ => "a");
        list.Apply(M(4, version: 4), _ => "");
        Assert.Equal(((nint)(100 | 200 << 16), (nint)(0x205 | 9 << 16)), TrayClicks.Args(list.All[0], 0x205, 100, 200));
    }
}
