namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Persisted user configuration for the updater application.
/// </summary>
public sealed class UpdaterSettings
{
    public string InstallRootPath { get; set; } = GetDefaultInstallRoot();

    /// <summary>
    /// Computes the default sibling installation root directory:
    /// Windows: &lt;ProgramFiles&gt;\Antigravity Environment; Linux/macOS: &lt;Desktop&gt;/Antigravity Environment.
    /// </summary>
    public static string GetDefaultInstallRoot() =>
        GetDefaultInstallRoot(OperatingSystem.IsWindows());

    internal static string GetDefaultInstallRoot(bool isWindows)
    {
        if (isWindows)
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrWhiteSpace(programFiles))
                programFiles = Environment.GetEnvironmentVariable("ProgramFiles");

            if (string.IsNullOrWhiteSpace(programFiles))
            {
                var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var winRoot = !string.IsNullOrWhiteSpace(windowsDir)
                    ? Path.GetPathRoot(windowsDir)
                    : null;

                programFiles = string.IsNullOrWhiteSpace(winRoot)
                    ? @"C:\Program Files"
                    : Path.Combine(winRoot, "Program Files");
            }

            return Path.Combine(programFiles, "Antigravity Environment");
        }

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            desktop = string.IsNullOrWhiteSpace(home)
                ? Environment.CurrentDirectory
                : Path.Combine(home, "Desktop");
        }

        return Path.Combine(desktop, "Antigravity Environment");
    }
}
