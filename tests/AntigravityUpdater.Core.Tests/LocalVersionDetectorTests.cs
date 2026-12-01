using System.Text;
using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class LocalVersionDetectorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ag-detect-{Guid.NewGuid():N}");

    public LocalVersionDetectorTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task DetectAsync_ReadsIdeProductJsonAndAppAsar()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var detector = new LocalVersionDetector(platform);

        // Arrange IDE
        var ideDir = Path.Combine(_tempRoot, "Antigravity IDE");
        Directory.CreateDirectory(Path.Combine(ideDir, "resources", "app"));
        await File.WriteAllTextAsync(Path.Combine(ideDir, "antigravity-ide"), "bin");
        await File.WriteAllTextAsync(
            Path.Combine(ideDir, "resources", "app", "product.json"),
            """{"ideVersion":"2.9.0","version":"1.107.0","commit":"021820754b"}""");

        // Arrange App (also write Electron version file "44.9.1" to confirm app.asar takes precedence)
        var appDir = Path.Combine(_tempRoot, "Antigravity-x64");
        Directory.CreateDirectory(Path.Combine(appDir, "resources"));
        await File.WriteAllTextAsync(Path.Combine(appDir, "antigravity"), "bin");
        await File.WriteAllTextAsync(Path.Combine(appDir, "version"), "44.9.1");
        var asar = TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
        {
            ["package.json"] = Encoding.UTF8.GetBytes("""{"name":"antigravity","version":"2.37.0"}""")
        });
        await File.WriteAllBytesAsync(Path.Combine(appDir, "resources", "app.asar"), asar);

        // Act
        var ideInfo = await detector.DetectAsync(AntigravityProduct.AntigravityIde, _tempRoot);
        var appInfo = await detector.DetectAsync(AntigravityProduct.AntigravityApp, _tempRoot);

        // Assert
        Assert.True(ideInfo.IsInstalled);
        Assert.Equal("2.9.0", ideInfo.Version);
        Assert.Equal("021820754b", ideInfo.Commit);

        Assert.True(appInfo.IsInstalled);
        Assert.Equal("2.37.0", appInfo.Version);
    }

    [Fact]
    public async Task DetectAsync_MissingFolders_ReturnsNotInstalled()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var detector = new LocalVersionDetector(platform);

        var ideInfo = await detector.DetectAsync(AntigravityProduct.AntigravityIde, _tempRoot);
        var appInfo = await detector.DetectAsync(AntigravityProduct.AntigravityApp, _tempRoot);

        Assert.False(ideInfo.IsInstalled);
        Assert.Null(ideInfo.Version);
        Assert.False(appInfo.IsInstalled);
        Assert.Null(appInfo.Version);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}
