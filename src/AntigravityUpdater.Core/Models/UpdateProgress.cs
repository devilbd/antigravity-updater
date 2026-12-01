namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Distinct lifecycle stages during an update check or update/reinstall operation.
/// </summary>
public enum UpdateStage
{
    Idle,
    Checking,
    CheckingProcesses,
    Downloading,
    Verifying,
    WipingExisting,
    Extracting,
    Installing,
    CleaningUp,
    Completed,
    Cancelled,
    Failed
}

/// <summary>
/// Progress snapshot reported during update checks, downloads, extraction, and cleanup.
/// </summary>
public sealed record UpdateProgress(
    UpdateStage Stage,
    double? Percentage,
    long BytesProcessed,
    long? TotalBytes,
    double? BytesPerSecond,
    string Message)
{
    public static UpdateProgress Indeterminate(UpdateStage stage, string message) =>
        new(stage, null, 0, null, null, message);

    public static UpdateProgress Determinate(
        UpdateStage stage,
        double percentage,
        long bytesProcessed,
        long? totalBytes,
        double? bytesPerSecond,
        string message) =>
        new(stage, Math.Clamp(percentage, 0, 100), bytesProcessed, totalBytes, bytesPerSecond, message);
}
