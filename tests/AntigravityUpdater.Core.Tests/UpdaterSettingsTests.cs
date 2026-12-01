using AntigravityUpdater.Core.Models;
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
}
