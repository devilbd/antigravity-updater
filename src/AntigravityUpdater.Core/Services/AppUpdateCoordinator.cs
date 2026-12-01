using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public enum RunningProcessChoice
{
    Cancel,
    CloseAndContinue,
    ContinueWithoutClosing
}

public sealed record RunningProcessDecision(
    RunningProcessChoice Choice,
    IReadOnlyList<RunningProcessInfo> ProcessesToTerminate);

public interface IAppUpdateCoordinator
{
    Task<UpdateCheckResult> CheckForUpdatesAsync(
        AntigravityProduct product,
        string installRoot,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken = default);

    Task<InstalledVersionInfo> UpdateOrReinstallAsync(
        AntigravityProduct product,
        string installRoot,
        bool forceReinstall,
        ReleaseInfo? cachedRelease,
        Func<IReadOnlyList<RunningProcessInfo>, AntigravityProduct, Task<RunningProcessDecision>> confirmRunningProcesses,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates end-to-end single-app update checking, running-process checks, download,
/// checksum verification, clean target wipe with atomic rollback, extraction/hoisting, and cleanup.
/// </summary>
public sealed class AppUpdateCoordinator : IAppUpdateCoordinator
{
    private readonly IRuntimePlatformInfo _platform;
    private readonly ILocalVersionDetector _localVersionDetector;
    private readonly IOfficialReleaseSourceService _releaseSources;
    private readonly IFileDownloader _downloader;
    private readonly IArchiveExtractor _extractor;
    private readonly IWindowsInstallerRunner _windowsInstaller;
    private readonly IProcessDetectionService _processDetector;

    public AppUpdateCoordinator(
        IRuntimePlatformInfo platform,
        ILocalVersionDetector localVersionDetector,
        IOfficialReleaseSourceService releaseSources,
        IFileDownloader downloader,
        IArchiveExtractor extractor,
        IWindowsInstallerRunner windowsInstaller,
        IProcessDetectionService processDetector)
    {
        _platform = platform;
        _localVersionDetector = localVersionDetector;
        _releaseSources = releaseSources;
        _downloader = downloader;
        _extractor = extractor;
        _windowsInstaller = windowsInstaller;
        _processDetector = processDetector;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        AntigravityProduct product,
        string installRoot,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Checking,
            "Inspecting local installation..."));

        var installed = await _localVersionDetector.DetectAsync(product, installRoot, cancellationToken);

        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Checking,
            "Querying official Antigravity update servers..."));

        var latest = await _releaseSources.GetLatestReleaseAsync(product, cancellationToken);

        bool updateAvailable = !installed.IsInstalled ||
                               string.IsNullOrWhiteSpace(installed.Version) ||
                               OfficialReleaseSourceService.CompareVersions(latest.Version, installed.Version) > 0;

        string summary = !installed.IsInstalled
            ? $"Not installed (Latest: {latest.Version})"
            : updateAvailable
                ? $"Update available: {installed.Version ?? "?"} → {latest.Version}"
                : $"Up to date ({installed.Version})";

        progress?.Report(new UpdateProgress(
            UpdateStage.Completed,
            100,
            0,
            null,
            null,
            summary));

        return new UpdateCheckResult(product, installed, latest, updateAvailable, summary);
    }

    public async Task<InstalledVersionInfo> UpdateOrReinstallAsync(
        AntigravityProduct product,
        string installRoot,
        bool forceReinstall,
        ReleaseInfo? cachedRelease,
        Func<IReadOnlyList<RunningProcessInfo>, AntigravityProduct, Task<RunningProcessDecision>> confirmRunningProcesses,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new ArgumentException("Install root path cannot be empty.", nameof(installRoot));

        var fullInstallRoot = Path.GetFullPath(installRoot);
        Directory.CreateDirectory(fullInstallRoot);

        // 1. Check for any running Antigravity App / IDE processes.
        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.CheckingProcesses,
            "Checking for running Antigravity processes..."));

        var running = await _processDetector.FindRunningAntigravityProcessesAsync(fullInstallRoot, cancellationToken);
        if (running.Count > 0)
        {
            var decision = await confirmRunningProcesses(running, product);
            if (decision.Choice == RunningProcessChoice.Cancel)
            {
                progress?.Report(UpdateProgress.Indeterminate(
                    UpdateStage.Cancelled,
                    "Cancelled because Antigravity is running."));
                throw new OperationCanceledException("Update cancelled by user while Antigravity is running.");
            }

            if (decision.Choice == RunningProcessChoice.CloseAndContinue &&
                decision.ProcessesToTerminate.Count > 0)
            {
                progress?.Report(UpdateProgress.Indeterminate(
                    UpdateStage.CheckingProcesses,
                    "Closing running Antigravity process(es)..."));
                await _processDetector.TerminateProcessesAsync(decision.ProcessesToTerminate, cancellationToken);
            }
        }

        // 2. Resolve release metadata.
        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Checking,
            "Resolving latest official package..."));
        var release = cachedRelease ?? await _releaseSources.GetLatestReleaseAsync(product, cancellationToken);

        var stagingRoot = Path.Combine(fullInstallRoot, ".updater-staging");
        var runStagingDir = Path.Combine(stagingRoot, $"{product}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runStagingDir);

        var targetSiblingDir = _platform.GetTargetDirectory(fullInstallRoot, product);
        var backupDir = Path.Combine(runStagingDir, $"{_platform.GetSiblingFolderName(product)}.bak");
        var archiveFileName = GetStagingFileName(release);
        var downloadedPath = Path.Combine(runStagingDir, archiveFileName);

        bool movedExistingToBackup = false;

        try
        {
            // 3. Download package & verify integrity.
            await _downloader.DownloadAndVerifyAsync(release, downloadedPath, progress, cancellationToken);

            if (release.PackageFormat == PackageFormat.WindowsExe)
            {
                // Backup & cleanly wipe only the chosen sibling directory before silent Windows install.
                if (Directory.Exists(targetSiblingDir))
                {
                    progress?.Report(UpdateProgress.Indeterminate(
                        UpdateStage.WipingExisting,
                        $"Wiping previous '{_platform.GetSiblingFolderName(product)}' folder..."));
                    Directory.Move(targetSiblingDir, backupDir);
                    movedExistingToBackup = true;
                }

                await _windowsInstaller.RunSilentInstallAsync(
                    product,
                    downloadedPath,
                    targetSiblingDir,
                    progress,
                    cancellationToken);

                if (movedExistingToBackup && Directory.Exists(backupDir))
                {
                    Directory.Delete(backupDir, recursive: true);
                    movedExistingToBackup = false;
                }
            }
            else
            {
                // 4. Extract archive & normalize/hoist subfolder inside staging.
                var hoistedPayloadDir = await _extractor.ExtractAndNormalizePayloadAsync(
                    downloadedPath,
                    release.PackageFormat,
                    product,
                    runStagingDir,
                    progress,
                    cancellationToken);

                // 5. Clean wipe ONLY the chosen app's sibling folder (atomic move + rollback protection).
                if (Directory.Exists(targetSiblingDir))
                {
                    progress?.Report(UpdateProgress.Indeterminate(
                        UpdateStage.WipingExisting,
                        $"Wiping old '{_platform.GetSiblingFolderName(product)}' folder..."));
                    Directory.Move(targetSiblingDir, backupDir);
                    movedExistingToBackup = true;
                }

                progress?.Report(UpdateProgress.Indeterminate(
                    UpdateStage.Installing,
                    $"Placing '{_platform.GetSiblingFolderName(product)}' in '{fullInstallRoot}'..."));
                Directory.Move(hoistedPayloadDir, targetSiblingDir);

                if (movedExistingToBackup && Directory.Exists(backupDir))
                {
                    Directory.Delete(backupDir, recursive: true);
                    movedExistingToBackup = false;
                }
            }

            // 6. Explicitly remove downloaded archive & staging files before finishing.
            progress?.Report(UpdateProgress.Indeterminate(
                UpdateStage.CleaningUp,
                "Removing downloaded archive and temporary files..."));
            CleanupStaging(downloadedPath, runStagingDir, stagingRoot);

            var updatedInfo = await _localVersionDetector.DetectAsync(product, fullInstallRoot, cancellationToken);
            var actionVerb = forceReinstall ? "Reinstalled" : "Updated";
            progress?.Report(new UpdateProgress(
                UpdateStage.Completed,
                100,
                0,
                null,
                null,
                $"{actionVerb} to {updatedInfo.Version ?? release.Version} successfully."));

            return updatedInfo;
        }
        catch (Exception)
        {
            // Restore the previous folder if wipe occurred before the new payload was moved in.
            if (movedExistingToBackup && Directory.Exists(backupDir) && !Directory.Exists(targetSiblingDir))
            {
                try
                {
                    Directory.Move(backupDir, targetSiblingDir);
                }
                catch
                {
                    // Best-effort rollback.
                }
            }

            throw;
        }
        finally
        {
            CleanupStaging(downloadedPath, runStagingDir, stagingRoot);
        }
    }

    private static string GetStagingFileName(ReleaseInfo release) => release.PackageFormat switch
    {
        PackageFormat.TarGz => $"{release.Product}-package.tar.gz",
        PackageFormat.Zip => $"{release.Product}-package.zip",
        PackageFormat.WindowsExe => $"{release.Product}-installer.exe",
        _ => $"{release.Product}-package.bin"
    };

    private static void CleanupStaging(string downloadedPath, string runStagingDir, string stagingRoot)
    {
        try
        {
            if (File.Exists(downloadedPath))
                File.Delete(downloadedPath);
        }
        catch
        {
            // Best-effort archive cleanup.
        }

        try
        {
            if (Directory.Exists(runStagingDir))
                Directory.Delete(runStagingDir, recursive: true);
        }
        catch
        {
            // Best-effort staging cleanup.
        }

        try
        {
            if (Directory.Exists(stagingRoot) &&
                !Directory.EnumerateFileSystemEntries(stagingRoot).Any())
            {
                Directory.Delete(stagingRoot, recursive: false);
            }
        }
        catch
        {
            // Best-effort parent staging directory cleanup.
        }
    }
}
