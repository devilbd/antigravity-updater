namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Represents an active Antigravity process that may lock files during an update.
/// </summary>
public sealed record RunningProcessInfo(
    int Pid,
    string ProcessName,
    string? ExecutablePath,
    AntigravityProduct Product);
