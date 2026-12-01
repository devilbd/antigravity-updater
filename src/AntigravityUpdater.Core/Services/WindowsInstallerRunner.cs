using System.Diagnostics;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface IWindowsInstallerRunner
{
    Task RunSilentInstallAsync(
        AntigravityProduct product,
        string installerPath,
        string targetSiblingDirectory,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Executes official Windows Inno Setup / NSIS installers silently into the configured sibling folder.
/// </summary>
public sealed class WindowsInstallerRunner : IWindowsInstallerRunner
{
    public async Task RunSilentInstallAsync(
        AntigravityProduct product,
        string installerPath,
        string targetSiblingDirectory,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Windows .exe installer execution is only supported when running on Windows.");
        }

        Directory.CreateDirectory(targetSiblingDirectory);
        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Installing,
            $"Running silent installer into '{targetSiblingDirectory}'..."));

        var psi = new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            Arguments = BuildSilentArguments(product, targetSiblingDirectory)
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start installer '{installerPath}'.");

        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Installer exited with non-zero code {process.ExitCode}.");
        }
    }

    internal static string BuildSilentArguments(AntigravityProduct product, string targetDirectory)
    {
        var cleanDir = targetDirectory.TrimEnd('\\', '/');
        return product switch
        {
            // Inno Setup installer for Antigravity IDE
            AntigravityProduct.AntigravityIde =>
                $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /DIR=\"{cleanDir}\"",
            // NSIS installer for Antigravity App (NSIS requires /D=path unquoted at the end)
            AntigravityProduct.AntigravityApp =>
                $"/S /D={cleanDir}",
            _ => throw new ArgumentOutOfRangeException(nameof(product), product, null)
        };
    }
}
