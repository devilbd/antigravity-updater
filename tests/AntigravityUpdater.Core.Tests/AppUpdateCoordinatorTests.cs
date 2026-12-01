using System.Security.Cryptography;
using System.Text;
using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class AppUpdateCoordinatorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ag-coord-{Guid.NewGuid():N}");
    private readonly string _installRoot;
    private readonly string _archivePath;

    public AppUpdateCoordinatorTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _installRoot = Path.Combine(_tempRoot, "Antigravity Environment");
        Directory.CreateDirectory(_installRoot);
        _archivePath = Path.Combine(_tempRoot, "new-app.tar.gz");
    }

    [Fact]
    public async Task UpdateOrReinstallAsync_WipesOnlyChosenApp_PreservesSibling_AndDeletesDownloadedArchive()
    {
        // Arrange existing App (2.37.0 with stale file) and IDE (2.9.0 with sentinel file)
        var oldAppDir = Path.Combine(_installRoot, "Antigravity-x64");
        Directory.CreateDirectory(Path.Combine(oldAppDir, "resources"));
        await File.WriteAllTextAsync(Path.Combine(oldAppDir, "stale-old-file.txt"), "should-be-wiped");
        await File.WriteAllTextAsync(Path.Combine(oldAppDir, "antigravity"), "old");
        await File.WriteAllBytesAsync(
            Path.Combine(oldAppDir, "resources", "app.asar"),
            TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
            {
                ["package.json"] = Encoding.UTF8.GetBytes("""{"version":"2.37.0"}""")
            }));

        var ideDir = Path.Combine(_installRoot, "Antigravity IDE");
        Directory.CreateDirectory(Path.Combine(ideDir, "resources", "app"));
        await File.WriteAllTextAsync(Path.Combine(ideDir, "keep-ide-file.txt"), "must-survive");
        await File.WriteAllTextAsync(Path.Combine(ideDir, "antigravity-ide"), "ide");
        await File.WriteAllTextAsync(
            Path.Combine(ideDir, "resources", "app", "product.json"),
            """{"ideVersion":"2.9.0"}""");

        // Build new 2.38.0 tar.gz with nested wrapper folder to verify hoisting too
        TestArchiveHelper.CreateTarGz(_archivePath, [
            ("release-wrap/Antigravity-x64/antigravity", Encoding.UTF8.GetBytes("new-bin"), UnixFileMode.None, null),
            ("release-wrap/Antigravity-x64/resources/app.asar",
                TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
                {
                    ["package.json"] = Encoding.UTF8.GetBytes("""{"version":"2.38.0"}""")
                }),
                UnixFileMode.None,
                null)
        ]);

        var sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(_archivePath)));
        var release = new ReleaseInfo(
            AntigravityProduct.AntigravityApp,
            "2.38.0",
            "999",
            null,
            "https://example.invalid/Antigravity.tar.gz",
            sha256,
            null,
            new FileInfo(_archivePath).Length,
            PackageFormat.TarGz,
            "Mock");

        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var coordinator = CreateCoordinator(platform, release, _archivePath, runningProcesses: []);

        // Act: Update ONLY AntigravityApp
        var updated = await coordinator.UpdateOrReinstallAsync(
            AntigravityProduct.AntigravityApp,
            _installRoot,
            forceReinstall: false,
            cachedRelease: release,
            confirmRunningProcesses: (_, _) => Task.FromResult(new RunningProcessDecision(RunningProcessChoice.Cancel, [])),
            progress: null);

        // Assert: App updated cleanly, stale file wiped, sibling IDE untouched, staging/archive removed
        Assert.True(updated.IsInstalled);
        Assert.Equal("2.38.0", updated.Version);
        Assert.False(File.Exists(Path.Combine(oldAppDir, "stale-old-file.txt")));
        Assert.True(File.Exists(Path.Combine(ideDir, "keep-ide-file.txt")));
        Assert.False(Directory.Exists(Path.Combine(_installRoot, ".updater-staging")));
        Assert.Equal(new[] { "Antigravity IDE", "Antigravity-x64" },
            Directory.GetDirectories(_installRoot).Select(Path.GetFileName).OfType<string>().OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task UpdateOrReinstallAsync_ChecksumMismatch_PreservesExistingFolderAndCleansStaging()
    {
        var appDir = Path.Combine(_installRoot, "Antigravity-x64");
        Directory.CreateDirectory(Path.Combine(appDir, "resources"));
        await File.WriteAllTextAsync(Path.Combine(appDir, "existing.txt"), "keep-me");

        await File.WriteAllTextAsync(_archivePath, "not-a-valid-tar-payload");
        var release = new ReleaseInfo(
            AntigravityProduct.AntigravityApp,
            "2.38.0",
            null,
            null,
            "https://example.invalid/Antigravity.tar.gz",
            "0000000000000000000000000000000000000000000000000000000000000000",
            null,
            null,
            PackageFormat.TarGz,
            "Mock");

        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var coordinator = CreateCoordinator(platform, release, _archivePath, runningProcesses: []);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            coordinator.UpdateOrReinstallAsync(
                AntigravityProduct.AntigravityApp,
                _installRoot,
                forceReinstall: false,
                cachedRelease: release,
                confirmRunningProcesses: (_, _) => Task.FromResult(new RunningProcessDecision(RunningProcessChoice.Cancel, [])),
                progress: null));

        Assert.True(File.Exists(Path.Combine(appDir, "existing.txt")));
        Assert.False(Directory.Exists(Path.Combine(_installRoot, ".updater-staging")));
    }

    [Fact]
    public async Task UpdateOrReinstallAsync_RunningProcessWarning_CanCancelOrTerminate()
    {
        var platform = new RuntimePlatformInfo(TargetOs.Linux, TargetArch.X64);
        var running = new List<RunningProcessInfo>
        {
            new(12345, "antigravity", "/opt/antigravity", AntigravityProduct.AntigravityApp)
        };

        var fakeProcDetector = new FakeProcessDetector(running);
        TestArchiveHelper.CreateTarGz(_archivePath, [
            ("Antigravity-x64/antigravity", Encoding.UTF8.GetBytes("bin"), UnixFileMode.None, null),
            ("Antigravity-x64/resources/app.asar",
                TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
                {
                    ["package.json"] = Encoding.UTF8.GetBytes("""{"version":"2.38.0"}""")
                }),
                UnixFileMode.None,
                null)
        ]);

        var release = new ReleaseInfo(
            AntigravityProduct.AntigravityApp,
            "2.38.0",
            null,
            null,
            "https://example.invalid/Antigravity.tar.gz",
            null,
            null,
            null,
            PackageFormat.TarGz,
            "Mock");

        var coordinator = new AppUpdateCoordinator(
            platform,
            new LocalVersionDetector(platform),
            new FakeReleaseSource(release),
            new FakeLocalFileDownloader(_archivePath),
            new ArchiveExtractor(platform),
            new WindowsInstallerRunner(),
            fakeProcDetector);

        // User chooses Cancel
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            coordinator.UpdateOrReinstallAsync(
                AntigravityProduct.AntigravityApp,
                _installRoot,
                forceReinstall: false,
                cachedRelease: release,
                confirmRunningProcesses: (_, _) => Task.FromResult(new RunningProcessDecision(RunningProcessChoice.Cancel, [])),
                progress: null));

        Assert.False(fakeProcDetector.TerminatedCalled);

        // User chooses CloseAndContinue
        var result = await coordinator.UpdateOrReinstallAsync(
            AntigravityProduct.AntigravityApp,
            _installRoot,
            forceReinstall: true,
            cachedRelease: release,
            confirmRunningProcesses: (list, _) => Task.FromResult(new RunningProcessDecision(RunningProcessChoice.CloseAndContinue, list)),
            progress: null);

        Assert.True(fakeProcDetector.TerminatedCalled);
        Assert.Equal("2.38.0", result.Version);
    }

    private static AppUpdateCoordinator CreateCoordinator(
        IRuntimePlatformInfo platform,
        ReleaseInfo release,
        string localSourceArchive,
        IReadOnlyList<RunningProcessInfo> runningProcesses) =>
        new(
            platform,
            new LocalVersionDetector(platform),
            new FakeReleaseSource(release),
            new FakeLocalFileDownloader(localSourceArchive),
            new ArchiveExtractor(platform),
            new WindowsInstallerRunner(),
            new FakeProcessDetector(runningProcesses));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private sealed class FakeReleaseSource(ReleaseInfo release) : IOfficialReleaseSourceService
    {
        public Task<ReleaseInfo> GetLatestReleaseAsync(AntigravityProduct product, CancellationToken cancellationToken = default) =>
            Task.FromResult(release);
    }

    private sealed class FakeLocalFileDownloader(string sourceArchive) : IFileDownloader
    {
        public async Task<string> DownloadAndVerifyAsync(
            ReleaseInfo release,
            string destinationFilePath,
            IProgress<UpdateProgress>? progress,
            CancellationToken cancellationToken)
        {
            File.Copy(sourceArchive, destinationFilePath, overwrite: true);
            await HttpFileDownloader.VerifyDownloadedFileAsync(release, destinationFilePath, cancellationToken);
            return destinationFilePath;
        }
    }

    private sealed class FakeProcessDetector(IReadOnlyList<RunningProcessInfo> running) : IProcessDetectionService
    {
        public bool TerminatedCalled { get; private set; }

        public Task<IReadOnlyList<RunningProcessInfo>> FindRunningAntigravityProcessesAsync(
            string installRoot,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(running);

        public Task TerminateProcessesAsync(
            IReadOnlyList<RunningProcessInfo> processes,
            CancellationToken cancellationToken = default)
        {
            TerminatedCalled = true;
            return Task.CompletedTask;
        }
    }
}
