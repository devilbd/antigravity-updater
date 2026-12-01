namespace AntigravityUpdater.Core.Models;

/// <summary>
/// Supported official package archive or installer formats.
/// </summary>
public enum PackageFormat
{
    TarGz,
    Zip,
    WindowsExe
}

/// <summary>
/// Represents a resolved official release for an Antigravity product.
/// </summary>
public sealed record ReleaseInfo(
    AntigravityProduct Product,
    string Version,
    string? BuildId,
    string? Commit,
    string DownloadUrl,
    string? Sha256,
    string? Sha512,
    long? ExpectedSizeBytes,
    PackageFormat PackageFormat,
    string SourceName);
