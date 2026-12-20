using System.Text;
using DockHub.Core.Notifications;

namespace DockHub.Core.Tests;

public class NotificationFeedTests
{
    [Fact]
    public void Toasts_give_a_title_and_a_body()
    {
        const string generic = """
            <toast launch="x"><visual><binding template="ToastGeneric">
              <text>Ayşe</text><text>Akşam   yemeğe
              geliyor musun?</text><text placement="attribution">via Mail</text><image src="a.png"/>
            </binding></visual></toast>
            """;
        Assert.Equal(("Ayşe", "Akşam yemeğe geliyor musun?"), NotificationFeed.ParseToast(Encoding.UTF8.GetBytes("\uFEFF" + generic)));
        Assert.Equal(("Only a title", ""), NotificationFeed.ParseToast("<toast><visual><binding template=\"ToastText01\"><text>Only a title</text></binding></visual></toast>"));
        Assert.Null(NotificationFeed.ParseToast("<toast><visual><binding template=\"ToastGeneric\"><image src=\"a\"/></binding></visual></toast>"));
        Assert.Null(NotificationFeed.ParseToast("<tile><visual/></tile>"));
        Assert.Null(NotificationFeed.ParseToast("not xml"));
        Assert.Null(NotificationFeed.ParseToast("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><toast><visual><binding><text>&e;</text></binding></visual></toast>"));
        Assert.Null(NotificationFeed.ParseToast((byte[]?)null));
    }

    [Fact]
    public void App_names_come_from_their_ids()
    {
        Assert.Equal("Windows Store", NotificationFeed.AppName("Microsoft.WindowsStore_8wekyb3d8bbwe!App"));
        Assert.Equal("powershell", NotificationFeed.AppName(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe"));
        Assert.Equal("Chrome", NotificationFeed.AppName("Chrome"));
        Assert.Equal("Windows", NotificationFeed.AppName(""));
    }

    [Fact]
    public void Groups_put_the_newest_first()
    {
        var now = new DateTime(2026, 12, 20, 18, 0, 0);
        var items = new[]
        {
            new NotificationItem("1", "mail", "Mail", "a", "", now.AddMinutes(-30)),
            new NotificationItem("2", "chat", "Chat", "b", "", now.AddMinutes(-5)),
            new NotificationItem("3", "MAIL", "Mail", "c", "", now.AddMinutes(-1)),
        };
        var groups = NotificationFeed.Group(items);
        Assert.Equal(["mail", "chat"], groups.Select(g => g.AppId.ToLowerInvariant()));
        Assert.Equal(["c", "a"], groups[0].Items.Select(i => i.Title));
        Assert.Equal(["3"], NotificationFeed.Arrived(items[..2], items).Select(i => i.Key));
        Assert.Equal("now", NotificationFeed.When(now.AddSeconds(-20), now, false));
        Assert.Equal("5 dk", NotificationFeed.When(now.AddMinutes(-5), now, true));
    }
}
