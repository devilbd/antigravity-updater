using System.Text.Json;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface ILocalVersionDetector
{
    Task<InstalledVersionInfo> DetectAsync(
        AntigravityProduct product,
        string installRoot,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Inspects the configured installation root to determine installed version, commit, and executable paths.
/// </summary>
public sealed class LocalVersionDetector : ILocalVersionDetector
{
    private readonly IRuntimePlatformInfo _platform;

    public LocalVersionDetector(IRuntimePlatformInfo platform)
    {
        _platform = platform;
    }

    public async Task<InstalledVersionInfo> DetectAsync(
        AntigravityProduct product,
        string installRoot,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return new InstalledVersionInfo(product, false, null, null, string.Empty, null);
        }

        return product switch
        {
            AntigravityProduct.AntigravityApp => await DetectAppAsync(installRoot, cancellationToken),
            AntigravityProduct.AntigravityIde => await DetectIdeAsync(installRoot, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(product), product, null)
        };
    }

    private Task<InstalledVersionInfo> DetectAppAsync(string installRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var preferredDir = _platform.GetTargetDirectory(installRoot, AntigravityProduct.AntigravityApp);
        var alternateFolder = _platform.Arch == TargetArch.Arm64 ? "Antigravity-x64" : "Antigravity-arm64";
        var alternateDir = Path.Combine(installRoot, alternateFolder);

        var installDir = Directory.Exists(preferredDir)
            ? preferredDir
            : Directory.Exists(alternateDir)
                ? alternateDir
                : preferredDir;

        if (!Directory.Exists(installDir))
        {
            return Task.FromResult(new InstalledVersionInfo(
                AntigravityProduct.AntigravityApp,
                IsInstalled: false,
                Version: null,
                Commit: null,
                InstallDirectory: preferredDir,
                ExecutablePath: null));
        }

        var exeCandidate = Path.Combine(installDir, _platform.GetExpectedExecutableRelativePath(AntigravityProduct.AntigravityApp));
        var exePath = File.Exists(exeCandidate) ? exeCandidate : null;

        var asarPath = Path.Combine(installDir, "resources", "app.asar");
        string? version = null;
        if (File.Exists(asarPath))
        {
            try
            {
                version = AsarPackageReader.ReadPackageVersion(asarPath);
            }
            catch
            {
                version = null;
            }
        }

        var isInstalled = exePath is not null || version is not null || File.Exists(asarPath);
        return Task.FromResult(new InstalledVersionInfo(
            AntigravityProduct.AntigravityApp,
            isInstalled,
            version,
            Commit: null,
            installDir,
            exePath));
    }

    private async Task<InstalledVersionInfo> DetectIdeAsync(string installRoot, CancellationToken cancellationToken)
    {
        var installDir = _platform.GetTargetDirectory(installRoot, AntigravityProduct.AntigravityIde);
        if (!Directory.Exists(installDir))
        {
            return new InstalledVersionInfo(
                AntigravityProduct.AntigravityIde,
                IsInstalled: false,
                Version: null,
                Commit: null,
                InstallDirectory: installDir,
                ExecutablePath: null);
        }

        var exeCandidate = Path.Combine(installDir, _platform.GetExpectedExecutableRelativePath(AntigravityProduct.AntigravityIde));
        var exePath = File.Exists(exeCandidate) ? exeCandidate : null;

        var productJsonPath = Path.Combine(installDir, "resources", "app", "product.json");
        string? ideVersion = null;
        string? commit = null;

        if (File.Exists(productJsonPath))
        {
            try
            {
                await using var stream = File.OpenRead(productJsonPath);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = doc.RootElement;

                if (root.TryGetProperty("ideVersion", out var ideVerProp) &&
                    ideVerProp.ValueKind == JsonValueKind.String)
                {
                    ideVersion = ideVerProp.GetString();
                }

                if (string.IsNullOrWhiteSpace(ideVersion) &&
                    root.TryGetProperty("version", out var fallbackVerProp) &&
                    fallbackVerProp.ValueKind == JsonValueKind.String)
                {
                    ideVersion = fallbackVerProp.GetString();
                }

                if (root.TryGetProperty("commit", out var commitProp) &&
                    commitProp.ValueKind == JsonValueKind.String)
                {
                    commit = commitProp.GetString();
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Keep partial install info if product.json is unreadable or corrupt.
            }
        }

        var isInstalled = exePath is not null || ideVersion is not null || File.Exists(productJsonPath);
        return new InstalledVersionInfo(
            AntigravityProduct.AntigravityIde,
            isInstalled,
            ideVersion,
            commit,
            installDir,
            exePath);
    }
}
