namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Represents the locally installed state and version metadata for an Antigravity application.
/// </summary>
public sealed record InstalledVersionInfo(
    AntigravityProduct Product,
    bool IsInstalled,
    string? Version,
    string? Commit,
    string InstallDirectory,
    string? ExecutablePath);
