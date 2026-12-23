using System.Runtime.InteropServices;
using DockHub.Core.Updates;

namespace DockHub.Core.Tests;

public class UpdateReleaseTests
{
    private static readonly string Sha = new('a', 64);

    private static string Release(string tag = "v2.1.0", string extra = "", string? url = null, string? digest = null) => $$"""
        {"tag_name":"{{tag}}","html_url":"https://github.com/x","draft":false,"prerelease":false{{extra}},"assets":[
          {"name":"DockHub-Setup-2.1.0-x64.exe","size":5,"digest":"{{digest ?? "sha256:" + Sha}}","browser_download_url":"{{url ?? "https://github.com/sametgurtuna/DockHub/releases/download/v2.1.0/DockHub-Setup-2.1.0-x64.exe"}}"},
          {"name":"DockHub-android.apk","size":5}]}
        """;

    [Fact]
    public void Newer_release_with_this_PCs_installer()
    {
        var release = UpdateRelease.Parse(Release(), Architecture.X64);
        Assert.NotNull(release);
        Assert.Equal(new Version(2, 1, 0), release.Version);
        Assert.Equal(Sha, release.Sha256);
        Assert.True(release.NewerThan(new Version(2, 0, 9, 0)));
        Assert.False(release.NewerThan(new Version(2, 1, 0, 0)));
        Assert.False(release.NewerThan(new Version(3, 0)));
        Assert.Null(UpdateRelease.Parse(Release(), Architecture.Arm64));
    }

    [Fact]
    public void Nothing_that_cant_be_checked()
    {
        Assert.Null(UpdateRelease.Parse(Release(digest: ""), Architecture.X64));
        Assert.Null(UpdateRelease.Parse(Release(digest: "sha256:12"), Architecture.X64));
        Assert.Null(UpdateRelease.Parse(Release(url: "https://example.com/DockHub-Setup-2.1.0-x64.exe"), Architecture.X64));
        Assert.Null(UpdateRelease.Parse(Release("v2.1.0-beta.1"), Architecture.X64));
        Assert.Null(UpdateRelease.Parse("not json", Architecture.X64));
        Assert.Null(UpdateRelease.Parse("[]", Architecture.X64));
        Assert.Null(UpdateRelease.ParseVersion("v2.1"));
    }
}
