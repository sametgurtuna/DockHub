using DockHub.Core.Start;

namespace DockHub.Core.Tests;

public class StartFoldersTests
{
    [Fact]
    public void A_folder_takes_the_apps_place_and_goes_when_empty()
    {
        var pinned = new List<string> { "a", "b", "c" };
        var folders = new List<StartFolder>();
        var work = StartFolders.Create(pinned, folders, "b", "Folder");
        Assert.Equal(["a", "folder:1", "c"], pinned);
        Assert.Equal(["b"], work.Apps);
        StartFolders.MoveTo(pinned, folders, "c", work);
        Assert.Equal(["a", "folder:1"], pinned);
        Assert.Equal(["b", "c"], work.Apps);
        Assert.True(StartFolders.IsPinned(pinned, folders, "c"));
        StartFolders.TakeOut(pinned, folders, "b");
        Assert.Equal(["a", "folder:1", "b"], pinned);
        StartFolders.Unpin(pinned, folders, "c");
        Assert.Empty(folders);
        Assert.Equal(["a", "b"], pinned);
    }

    [Fact]
    public void Names_and_ids_do_not_repeat()
    {
        var pinned = new List<string> { "a", "b" };
        var folders = new List<StartFolder>();
        var one = StartFolders.Create(pinned, folders, "a", "Folder");
        var two = StartFolders.Create(pinned, folders, "b", "Folder");
        Assert.Equal("Folder 2", two.Name);
        Assert.NotEqual(one.Id, two.Id);
        Assert.Same(two, StartFolders.Find(folders, "folder:" + two.Id));
        Assert.Null(StartFolders.Find(folders, "a"));
    }

    [Fact]
    public void An_app_from_search_makes_a_folder_at_the_end()
    {
        var pinned = new List<string> { "a" };
        var folders = new List<StartFolder>();
        StartFolders.Create(pinned, folders, "x", "Games");
        Assert.Equal(["a", "folder:1"], pinned);
    }
}
