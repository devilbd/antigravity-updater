using System.Runtime.InteropServices;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public enum TargetOs
{
    Linux,
    Windows,
    MacOs
}

public enum TargetArch
{
    X64,
    Arm64
}

public interface IRuntimePlatformInfo
{
    TargetOs Os { get; }
    TargetArch Arch { get; }
    string SessionDisplay { get; }

    string GetSiblingFolderName(AntigravityProduct product);
    string GetTargetDirectory(string installRoot, AntigravityProduct product);
    string GetExpectedExecutableRelativePath(AntigravityProduct product);
    string GetIdeUpdatePlatformKey();
    string GetDownloadPagePlatformKey(AntigravityProduct product);
    string GetHubYamlFileName();
}

/// <summary>
/// Resolves OS, CPU architecture, platform endpoint identifiers, and canonical sibling directory layouts.
/// </summary>
public sealed class RuntimePlatformInfo : IRuntimePlatformInfo
{
    public TargetOs Os { get; }
    public TargetArch Arch { get; }
    public string SessionDisplay { get; }

    public RuntimePlatformInfo()
        : this(DetectOs(), DetectArch(), DetectSessionDisplay())
    {
    }

    public RuntimePlatformInfo(TargetOs os, TargetArch arch, string? sessionDisplay = null)
    {
        Os = os;
        Arch = arch;
        SessionDisplay = sessionDisplay ?? $"{os} {arch.ToString().ToLowerInvariant()}";
    }

    public string GetSiblingFolderName(AntigravityProduct product) => product switch
    {
        AntigravityProduct.AntigravityApp => Arch == TargetArch.Arm64 ? "Antigravity-arm64" : "Antigravity-x64",
        AntigravityProduct.AntigravityIde => "Antigravity IDE",
        _ => throw new ArgumentOutOfRangeException(nameof(product), product, null)
    };

    public string GetTargetDirectory(string installRoot, AntigravityProduct product) =>
        Path.Combine(installRoot, GetSiblingFolderName(product));

    public string GetExpectedExecutableRelativePath(AntigravityProduct product) => (Os, product) switch
    {
        (TargetOs.Linux, AntigravityProduct.AntigravityApp) => "antigravity",
        (TargetOs.Linux, AntigravityProduct.AntigravityIde) => "antigravity-ide",
        (TargetOs.Windows, AntigravityProduct.AntigravityApp) => "Antigravity.exe",
        (TargetOs.Windows, AntigravityProduct.AntigravityIde) => "Antigravity IDE.exe",
        (TargetOs.MacOs, AntigravityProduct.AntigravityApp) => Path.Combine("Antigravity.app", "Contents", "MacOS", "Antigravity"),
        (TargetOs.MacOs, AntigravityProduct.AntigravityIde) => Path.Combine("Antigravity IDE.app", "Contents", "MacOS", "Electron"),
        _ => throw new ArgumentOutOfRangeException(nameof(product), product, null)
    };

    public string GetIdeUpdatePlatformKey() => (Os, Arch) switch
    {
        (TargetOs.Linux, TargetArch.X64) => "linux-x64",
        (TargetOs.Linux, TargetArch.Arm64) => "linux-arm64",
        (TargetOs.Windows, TargetArch.X64) => "win32-x64-user",
        (TargetOs.Windows, TargetArch.Arm64) => "win32-arm64-user",
        (TargetOs.MacOs, TargetArch.X64) => "darwin",
        (TargetOs.MacOs, TargetArch.Arm64) => "darwin-arm64",
        _ => "linux-x64"
    };

    public string GetDownloadPagePlatformKey(AntigravityProduct product) => (Os, Arch, product) switch
    {
        (TargetOs.Linux, TargetArch.X64, _) => "linux-x64",
        (TargetOs.Linux, TargetArch.Arm64, _) => "linux-arm",
        (TargetOs.Windows, TargetArch.X64, _) => "windows-x64",
        (TargetOs.Windows, TargetArch.Arm64, _) => "windows-arm64",
        (TargetOs.MacOs, TargetArch.X64, _) => "darwin-x64",
        (TargetOs.MacOs, TargetArch.Arm64, _) => "darwin-arm",
        _ => "linux-x64"
    };

    public string GetHubYamlFileName()
    {
        var archToken = Arch == TargetArch.Arm64 ? "arm64" : "x64";
        return Os switch
        {
            TargetOs.Windows => $"latest-{archToken}-win.yml",
            TargetOs.MacOs => $"latest-{archToken}-mac.yml",
            _ => $"latest-{archToken}-linux.yml"
        };
    }

    private static TargetOs DetectOs()
    {
        if (OperatingSystem.IsWindows())
            return TargetOs.Windows;
        if (OperatingSystem.IsMacOS())
            return TargetOs.MacOs;
        return TargetOs.Linux;
    }

    private static TargetArch DetectArch() =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? TargetArch.Arm64
            : TargetArch.X64;

    private static string DetectSessionDisplay()
    {
        var archLabel = DetectArch() == TargetArch.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows())
            return $"Windows {archLabel}";
        if (OperatingSystem.IsMacOS())
            return $"macOS {archLabel}";

        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        if (!string.IsNullOrWhiteSpace(wayland) || string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase))
            return $"Linux {archLabel} • Wayland";

        return $"Linux {archLabel} • X11";
    }
}
