using System.Diagnostics;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface IProcessDetectionService
{
    Task<IReadOnlyList<RunningProcessInfo>> FindRunningAntigravityProcessesAsync(
        string installRoot,
        CancellationToken cancellationToken = default);

    Task TerminateProcessesAsync(
        IReadOnlyList<RunningProcessInfo> processes,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Detects and optionally terminates running Antigravity App / Antigravity IDE processes.
/// </summary>
public sealed class ProcessDetectionService : IProcessDetectionService
{
    private readonly IRuntimePlatformInfo _platform;

    public ProcessDetectionService(IRuntimePlatformInfo platform)
    {
        _platform = platform;
    }

    public Task<IReadOnlyList<RunningProcessInfo>> FindRunningAntigravityProcessesAsync(
        string installRoot,
        CancellationToken cancellationToken = default)
    {
        var results = new List<RunningProcessInfo>();
        var currentPid = Environment.ProcessId;

        var appDir = NormalizeDir(_platform.GetTargetDirectory(installRoot, AntigravityProduct.AntigravityApp));
        var ideDir = NormalizeDir(_platform.GetTargetDirectory(installRoot, AntigravityProduct.AntigravityIde));

        foreach (var proc in Process.GetProcesses())
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (proc.Id == currentPid)
                    continue;

                var procName = proc.ProcessName;
                if (procName.Contains("AntigravityUpdater", StringComparison.OrdinalIgnoreCase))
                    continue;

                var exePath = TryGetExecutablePath(proc);
                var matchedProduct = ClassifyProcess(procName, exePath, appDir, ideDir);

                if (matchedProduct is not null)
                {
                    results.Add(new RunningProcessInfo(proc.Id, procName, exePath, matchedProduct.Value));
                }
            }
            catch
            {
                // Process exited or permission denied; skip safely.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return Task.FromResult<IReadOnlyList<RunningProcessInfo>>(results);
    }

    public async Task TerminateProcessesAsync(
        IReadOnlyList<RunningProcessInfo> processes,
        CancellationToken cancellationToken = default)
    {
        if (processes.Count == 0)
            return;

        var pids = processes.Select(p => p.Pid).Distinct().ToList();
        var liveProcesses = new List<Process>();

        foreach (var pid in pids)
        {
            try
            {
                var proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                {
                    liveProcesses.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                // Already exited.
            }
        }

        if (liveProcesses.Count == 0)
            return;

        try
        {
            // Attempt graceful close first.
            foreach (var proc in liveProcesses)
            {
                try
                {
                    if (OperatingSystem.IsWindows())
                    {
                        proc.CloseMainWindow();
                    }
                    else
                    {
                        // On Linux/macOS, send SIGTERM via kill -TERM to let Electron exit cleanly.
                        SendSigTerm(proc.Id);
                    }
                }
                catch
                {
                    // Ignore individual close failures.
                }
            }

            // Wait up to 4 seconds for graceful exit.
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (liveProcesses.All(p => SafeHasExited(p)))
                    return;

                await Task.Delay(200, cancellationToken);
            }

            // Force-kill remaining hung helper/renderer processes.
            foreach (var proc in liveProcesses)
            {
                try
                {
                    if (!SafeHasExited(proc))
                        proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore if already exited.
                }
            }

            // Brief wait for OS process cleanup and file-handle release.
            var killDeadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < killDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (liveProcesses.All(p => SafeHasExited(p)))
                    break;

                await Task.Delay(150, cancellationToken);
            }
        }
        finally
        {
            foreach (var proc in liveProcesses)
                proc.Dispose();
        }
    }

    internal static AntigravityProduct? ClassifyProcess(
        string processName,
        string? exePath,
        string appDirNormalized,
        string ideDirNormalized)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var normalizedExe = exePath.Replace('\\', '/');
            if (normalizedExe.EndsWith(" (deleted)", StringComparison.Ordinal))
                normalizedExe = normalizedExe[..^" (deleted)".Length];

            if (!string.IsNullOrWhiteSpace(ideDirNormalized) &&
                normalizedExe.StartsWith(ideDirNormalized, StringComparison.OrdinalIgnoreCase))
            {
                return AntigravityProduct.AntigravityIde;
            }

            if (!string.IsNullOrWhiteSpace(appDirNormalized) &&
                normalizedExe.StartsWith(appDirNormalized, StringComparison.OrdinalIgnoreCase))
            {
                return AntigravityProduct.AntigravityApp;
            }
        }

        if (string.Equals(processName, "antigravity-ide", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(processName, "Antigravity IDE", StringComparison.OrdinalIgnoreCase))
        {
            return AntigravityProduct.AntigravityIde;
        }

        if (string.Equals(processName, "antigravity", StringComparison.OrdinalIgnoreCase))
        {
            return AntigravityProduct.AntigravityApp;
        }

        return null;
    }

    private static string? TryGetExecutablePath(Process proc)
    {
        if (OperatingSystem.IsLinux())
        {
            var procExe = $"/proc/{proc.Id}/exe";
            try
            {
                var info = new FileInfo(procExe);
                return info.LinkTarget;
            }
            catch
            {
                // Fall back to MainModule below if permission allows.
            }
        }

        try
        {
            return proc.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static void SendSigTerm(int pid)
    {
        using var kill = Process.Start(new ProcessStartInfo
        {
            FileName = "kill",
            ArgumentList = { "-TERM", pid.ToString() },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        kill?.WaitForExit(1000);
    }

    private static bool SafeHasExited(Process proc)
    {
        try
        {
            return proc.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var normalized = path.Replace('\\', '/').TrimEnd('/');
        return normalized + "/";
    }
}
