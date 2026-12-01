using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class UpdaterSettingsTests
{
    [Fact]
    public void GetDefaultInstallRoot_Windows_UsesProgramFilesAndEnvironmentFolder()
    {
        var path = UpdaterSettings.GetDefaultInstallRoot(isWindows: true);

        Assert.EndsWith("Antigravity Environment", path);
        Assert.Contains("Program Files", path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefaultInstallRoot_NonWindows_UsesDesktopAndEnvironmentFolder()
    {
        var path = UpdaterSettings.GetDefaultInstallRoot(isWindows: false);

        Assert.EndsWith("Antigravity Environment", path);
    }

    [Fact]
    public async Task JsonSettingsService_SaveAndLoad_PersistsAndUpdatesInstallRootPath()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ag-settings-test-{Guid.NewGuid():N}");
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            var service = new JsonSettingsService(settingsFile);

            var initial = await service.LoadAsync();
            Assert.False(string.IsNullOrWhiteSpace(initial.InstallRootPath));

            var firstCustomPath = Path.Combine(tempDir, "FirstPath");
            await service.SaveAsync(new UpdaterSettings { InstallRootPath = firstCustomPath });
            Assert.True(File.Exists(settingsFile));

            // Simulate next application launch with a fresh service instance.
            var relaunchService = new JsonSettingsService(settingsFile);
            var loadedFirst = await relaunchService.LoadAsync();
            Assert.Equal(firstCustomPath, loadedFirst.InstallRootPath);

            // Simulate user changing the path again.
            var updatedPath = Path.Combine(tempDir, "UpdatedPath");
            await relaunchService.SaveAsync(new UpdaterSettings { InstallRootPath = updatedPath });

            var thirdLaunchService = new JsonSettingsService(settingsFile);
            var loadedUpdated = await thirdLaunchService.LoadAsync();
            Assert.Equal(updatedPath, loadedUpdated.InstallRootPath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task JsonSettingsService_Load_HandlesCaseInsensitiveJsonAndCorruptFallback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ag-settings-case-{Guid.NewGuid():N}");
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            await File.WriteAllTextAsync(settingsFile, """{"installRootPath": "  /tmp/custom-ag  "}""");

            var service = new JsonSettingsService(settingsFile);
            var loaded = await service.LoadAsync();
            Assert.Equal("/tmp/custom-ag", loaded.InstallRootPath);

            await File.WriteAllTextAsync(settingsFile, "{ not valid json");
            var fallback = await service.LoadAsync();
            Assert.Equal(UpdaterSettings.GetDefaultInstallRoot(), fallback.InstallRootPath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task JsonSettingsService_ConcurrentSaves_DoNotCollideOrCorrupt()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ag-settings-conc-{Guid.NewGuid():N}");
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            var service = new JsonSettingsService(settingsFile);
            var tasks = Enumerable.Range(1, 20)
                .Select(i => service.SaveAsync(new UpdaterSettings { InstallRootPath = $"/tmp/path-{i}" }));

            await Task.WhenAll(tasks);

            var loaded = await service.LoadAsync();
            Assert.StartsWith("/tmp/path-", loaded.InstallRootPath);
            Assert.Single(Directory.GetFiles(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
