using System.IO.Compression;
using System.Text;
using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class ArchiveExtractorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ag-extract-{Guid.NewGuid():N}");

    public ArchiveExtractorTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task ExtractAndNormalizePayloadAsync_HoistsNestedSubfolderAndPreservesPermissions()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var extractor = new ArchiveExtractor(platform);

        var tarGzPath = Path.Combine(_tempRoot, "nested-app.tar.gz");
        var asar = TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
        {
            ["package.json"] = Encoding.UTF8.GetBytes("""{"version":"2.37.0"}""")
        });

        var execMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                       UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                       UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        TestArchiveHelper.CreateTarGz(tarGzPath, [
            ("outer-wrapper/nested-release/Antigravity-x64/antigravity", Encoding.UTF8.GetBytes("#!/bin/sh\n"), execMode, null),
            ("outer-wrapper/nested-release/Antigravity-x64/resources/app.asar", asar, UnixFileMode.None, null),
            ("outer-wrapper/nested-release/Antigravity-x64/libtest.so.1", Encoding.UTF8.GetBytes("so"), UnixFileMode.None, null),
            ("outer-wrapper/nested-release/Antigravity-x64/libtest.so", null, UnixFileMode.None, "libtest.so.1")
        ]);

        var staging = Path.Combine(_tempRoot, "staging");
        Directory.CreateDirectory(staging);

        var percentages = new List<double>();
        var progress = new SyncProgress(p =>
        {
            if (p.Percentage is double pct)
                percentages.Add(pct);
        });

        var payloadDir = await extractor.ExtractAndNormalizePayloadAsync(
            tarGzPath,
            PackageFormat.TarGz,
            AntigravityProduct.AntigravityApp,
            staging,
            progress,
            CancellationToken.None);

        // Hoisted payload must have antigravity & resources/app.asar directly at its root
        Assert.True(File.Exists(Path.Combine(payloadDir, "antigravity")));
        Assert.True(File.Exists(Path.Combine(payloadDir, "resources", "app.asar")));
        Assert.NotEmpty(percentages);
        Assert.Equal(100, percentages[^1]);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(Path.Combine(payloadDir, "antigravity"));
            Assert.True((mode & UnixFileMode.UserExecute) != 0);

            var symlink = File.ResolveLinkTarget(Path.Combine(payloadDir, "libtest.so"), returnFinalTarget: false);
            Assert.NotNull(symlink);
            Assert.Equal("libtest.so.1", symlink!.Name);
        }
    }

    [Fact]
    public async Task ExtractAndNormalizePayloadAsync_ZipWithIdeMarkers_HoistsCleanly()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var extractor = new ArchiveExtractor(platform);

        var zipPath = Path.Combine(_tempRoot, "ide.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var exe = zip.CreateEntry("wrapper/Antigravity IDE/antigravity-ide");
            await using (var s = exe.Open())
                await s.WriteAsync(Encoding.UTF8.GetBytes("ide"));

            var prod = zip.CreateEntry("wrapper/Antigravity IDE/resources/app/product.json");
            await using (var s = prod.Open())
                await s.WriteAsync(Encoding.UTF8.GetBytes("""{"ideVersion":"2.9.0"}"""));
        }

        var staging = Path.Combine(_tempRoot, "staging-zip");
        Directory.CreateDirectory(staging);

        var payloadDir = await extractor.ExtractAndNormalizePayloadAsync(
            zipPath,
            PackageFormat.Zip,
            AntigravityProduct.AntigravityIde,
            staging,
            progress: null,
            CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(payloadDir, "antigravity-ide")));
        Assert.True(File.Exists(Path.Combine(payloadDir, "resources", "app", "product.json")));
    }

    [Fact]
    public async Task ExtractAndNormalizePayloadAsync_RejectsPathTraversal()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var extractor = new ArchiveExtractor(platform);

        var tarGzPath = Path.Combine(_tempRoot, "evil.tar.gz");
        TestArchiveHelper.CreateTarGz(tarGzPath, [
            ("../../evil.txt", Encoding.UTF8.GetBytes("bad"), UnixFileMode.None, null)
        ]);

        var staging = Path.Combine(_tempRoot, "staging-evil");
        Directory.CreateDirectory(staging);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            extractor.ExtractAndNormalizePayloadAsync(
                tarGzPath,
                PackageFormat.TarGz,
                AntigravityProduct.AntigravityApp,
                staging,
                progress: null,
                CancellationToken.None));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private sealed class SyncProgress(Action<UpdateProgress> callback) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => callback(value);
    }
}
