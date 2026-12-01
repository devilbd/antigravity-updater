namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Result of comparing local installation metadata against the latest official release.
/// </summary>
public sealed record UpdateCheckResult(
    AntigravityProduct Product,
    InstalledVersionInfo Installed,
    ReleaseInfo Latest,
    bool IsUpdateAvailable,
    string StatusSummary);
