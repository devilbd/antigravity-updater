using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class OfficialReleaseSourceParserTests
{
    [Fact]
    public void ParseIdeAutoUpdaterJson_EncodesSpacesAndExtractsTrueIdeSemVer()
    {
        const string json = """
            {"timestamp":1795576612,"supportsFastUpdate":true,"version":"021820754b38bd33967f549fa46e3962c493e320","ideVersion":"Antigravity IDE","productVersion":"1.107.0","name":"1.107.0","hash":"95ec0365bb1ce6170d2bcce4404fdac2e1631013","sha256hash":"f0193df2558e35ff98fafe829a5c318a1ae0957942343597eb9f97098e276b23","url":"https://edgedl.me.gvt1.com/edgedl/release2/j0qc3/antigravity/stable/2.9.0-4671306730438656/linux-x64/Antigravity IDE.tar.gz","displayName":"Linux x64 (.tar.gz)"}
            """;

        var release = OfficialReleaseSourceService.ParseIdeAutoUpdaterJson(json);

        Assert.NotNull(release);
        Assert.Equal("2.9.0", release!.Version);
        Assert.Equal("4671306730438656", release.BuildId);
        Assert.Equal("021820754b38bd33967f549fa46e3962c493e320", release.Commit);
        Assert.Equal("f0193df2558e35ff98fafe829a5c318a1ae0957942343597eb9f97098e276b23", release.Sha256);
        Assert.Equal(PackageFormat.TarGz, release.PackageFormat);
        Assert.EndsWith("Antigravity%20IDE.tar.gz", release.DownloadUrl);
    }

    [Fact]
    public void ParseHubYamlManifest_ParsesLinuxAndWindowsManifests()
    {
        const string linuxYaml = """
            version: 2.36.0
            files:
              - url: https://storage.googleapis.com/antigravity-public/antigravity-hub/2.36.0-5596661662220288/linux-x64/Antigravity.AppImage
                sha512: FJbbT1gPVMOgy7gu4uIXNHB5A3v8/K4qToOy5EJaE14eOR1NgD8UqcbjyfDOm0vWGalxSEQnFzM5FKYkj7S3eA==
                size: 223003987
            """;

        const string winYaml = "version: 2.36.0\r\nfiles:\r\n  - url: https://storage.googleapis.com/antigravity-public/antigravity-hub/2.36.0-5596661662220288/windows-x64/Antigravity-x64.exe\r\n    sha512: M1xu2L0j==\r\n    size: 171538032\r\n";

        var linux = OfficialReleaseSourceService.ParseHubYamlManifest(linuxYaml, TargetOs.Linux);
        var win = OfficialReleaseSourceService.ParseHubYamlManifest(winYaml, TargetOs.Windows);

        Assert.NotNull(linux);
        Assert.Equal("2.36.0", linux!.Version);
        Assert.Equal(223003987, linux.ExpectedSizeBytes);
        Assert.Equal("FJbbT1gPVMOgy7gu4uIXNHB5A3v8/K4qToOy5EJaE14eOR1NgD8UqcbjyfDOm0vWGalxSEQnFzM5FKYkj7S3eA==", linux.Sha512);

        Assert.NotNull(win);
        Assert.Equal(PackageFormat.WindowsExe, win!.PackageFormat);
        Assert.Equal(171538032, win.ExpectedSizeBytes);
    }

    [Fact]
    public void ParseDownloadPageLink_And_SelectPreferredRelease_PicksHighestSemVer()
    {
        const string html = """
            <a href="https://storage.googleapis.com/antigravity-public/antigravity-hub/2.37.0-6712985268387840/linux-x64/Antigravity.tar.gz" data-hub-platform="linux-x64">Download</a>
            <a href="https://edgedl.me.gvt1.com/edgedl/release2/j0qc3/antigravity/stable/2.8.0-6733682917113856/linux-x64/Antigravity%20IDE.tar.gz" data-ide-platform="linux-x64">Download</a>
            """;

        var htmlApp = OfficialReleaseSourceService.ParseDownloadPageLink(
            html, AntigravityProduct.AntigravityApp, "data-hub-platform", "linux-x64");
        var htmlIde = OfficialReleaseSourceService.ParseDownloadPageLink(
            html, AntigravityProduct.AntigravityIde, "data-ide-platform", "linux-x64");

        Assert.NotNull(htmlApp);
        Assert.Equal("2.37.0", htmlApp!.Version);
        Assert.Equal(PackageFormat.TarGz, htmlApp.PackageFormat);

        Assert.NotNull(htmlIde);
        Assert.Equal("2.8.0", htmlIde!.Version);

        var olderApiApp = htmlApp with { Version = "2.36.0", Sha512 = "abc" };
        var newerApiIde = htmlIde with { Version = "2.9.0", Sha256 = "def" };

        var chosenApp = OfficialReleaseSourceService.SelectPreferredRelease(olderApiApp, htmlApp, AntigravityProduct.AntigravityApp);
        var chosenIde = OfficialReleaseSourceService.SelectPreferredRelease(newerApiIde, htmlIde, AntigravityProduct.AntigravityIde);

        Assert.Equal("2.37.0", chosenApp.Version);
        Assert.Equal("2.9.0", chosenIde.Version);
        Assert.Equal("def", chosenIde.Sha256);
    }
}
