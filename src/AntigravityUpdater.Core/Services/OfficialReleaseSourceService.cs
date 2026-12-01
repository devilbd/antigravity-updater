using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface IOfficialReleaseSourceService
{
    Task<ReleaseInfo> GetLatestReleaseAsync(
        AntigravityProduct product,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Queries Google's official Antigravity auto-updater endpoints and download page concurrently
/// and resolves the highest available release version for the current OS/architecture.
/// </summary>
public sealed partial class OfficialReleaseSourceService : IOfficialReleaseSourceService
{
    public const string DownloadPageUrl = "https://antigravity.google/download";
    public const string IdeAutoUpdaterBaseUrl = "https://antigravity-ide-auto-updater-974169037036.us-central1.run.app";
    public const string HubAutoUpdaterBaseUrl = "https://antigravity-hub-auto-updater-974169037036.us-central1.run.app";
    private const string ZeroCommit = "0000000000000000000000000000000000000000";

    private readonly HttpClient _httpClient;
    private readonly IRuntimePlatformInfo _platform;

    public OfficialReleaseSourceService(HttpClient httpClient, IRuntimePlatformInfo platform)
    {
        _httpClient = httpClient;
        _platform = platform;
    }

    public async Task<ReleaseInfo> GetLatestReleaseAsync(
        AntigravityProduct product,
        CancellationToken cancellationToken = default)
    {
        return product switch
        {
            AntigravityProduct.AntigravityIde => await ResolveIdeReleaseAsync(cancellationToken),
            AntigravityProduct.AntigravityApp => await ResolveAppReleaseAsync(cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(product), product, null)
        };
    }

    private async Task<ReleaseInfo> ResolveIdeReleaseAsync(CancellationToken cancellationToken)
    {
        var apiPlatform = _platform.GetIdeUpdatePlatformKey();
        var apiUrl = $"{IdeAutoUpdaterBaseUrl}/api/update/{apiPlatform}/stable/{ZeroCommit}";
        var downloadPlatform = _platform.GetDownloadPagePlatformKey(AntigravityProduct.AntigravityIde);

        var apiTask = TryFetchStringAsync(apiUrl, cancellationToken);
        var htmlTask = TryFetchStringAsync(DownloadPageUrl, cancellationToken);
        await Task.WhenAll(apiTask, htmlTask);

        ReleaseInfo? apiRelease = null;
        if (!string.IsNullOrWhiteSpace(apiTask.Result))
        {
            apiRelease = ParseIdeAutoUpdaterJson(apiTask.Result);
        }

        ReleaseInfo? htmlRelease = null;
        if (!string.IsNullOrWhiteSpace(htmlTask.Result))
        {
            htmlRelease = ParseDownloadPageLink(
                htmlTask.Result,
                AntigravityProduct.AntigravityIde,
                "data-ide-platform",
                downloadPlatform);
        }

        return SelectPreferredRelease(apiRelease, htmlRelease, AntigravityProduct.AntigravityIde);
    }

    private async Task<ReleaseInfo> ResolveAppReleaseAsync(CancellationToken cancellationToken)
    {
        var yamlUrl = $"{HubAutoUpdaterBaseUrl}/manifest/{_platform.GetHubYamlFileName()}";
        var downloadPlatform = _platform.GetDownloadPagePlatformKey(AntigravityProduct.AntigravityApp);

        var yamlTask = TryFetchStringAsync(yamlUrl, cancellationToken);
        var htmlTask = TryFetchStringAsync(DownloadPageUrl, cancellationToken);
        await Task.WhenAll(yamlTask, htmlTask);

        ReleaseInfo? htmlRelease = null;
        if (!string.IsNullOrWhiteSpace(htmlTask.Result))
        {
            htmlRelease = ParseDownloadPageLink(
                htmlTask.Result,
                AntigravityProduct.AntigravityApp,
                "data-hub-platform",
                downloadPlatform);
        }

        ReleaseInfo? yamlRelease = null;
        if (!string.IsNullOrWhiteSpace(yamlTask.Result))
        {
            yamlRelease = ParseHubYamlManifest(yamlTask.Result, _platform.Os);
            if (yamlRelease is not null &&
                _platform.Os == TargetOs.Linux &&
                yamlRelease.PackageFormat != PackageFormat.TarGz)
            {
                // On Linux, electron-updater YAML lists AppImage/deb; check if a sibling Antigravity.tar.gz exists.
                var tarUrl = DeriveLinuxAppTarGzUrl(yamlRelease.DownloadUrl);
                if (tarUrl is not null && await UrlExistsAsync(tarUrl, cancellationToken))
                {
                    yamlRelease = yamlRelease with
                    {
                        DownloadUrl = tarUrl,
                        Sha512 = null, // Do not apply AppImage SHA-512 to the sibling tarball.
                        ExpectedSizeBytes = null,
                        PackageFormat = PackageFormat.TarGz,
                        SourceName = "Hub Auto-Updater Manifest (Tarball)"
                    };
                }
                else
                {
                    // On Linux we require a tarball; fall back to HTML release if sibling tarball wasn't published.
                    yamlRelease = null;
                }
            }
        }

        return SelectPreferredRelease(yamlRelease, htmlRelease, AntigravityProduct.AntigravityApp);
    }

    internal static ReleaseInfo SelectPreferredRelease(
        ReleaseInfo? autoUpdaterRelease,
        ReleaseInfo? downloadPageRelease,
        AntigravityProduct product)
    {
        if (autoUpdaterRelease is null && downloadPageRelease is null)
        {
            throw new InvalidOperationException(
                $"Unable to resolve an official release for {product} from either the auto-updater API or antigravity.google/download.");
        }

        if (autoUpdaterRelease is null)
            return downloadPageRelease!;

        if (downloadPageRelease is null)
            return autoUpdaterRelease;

        int cmp = CompareVersions(autoUpdaterRelease.Version, downloadPageRelease.Version);
        // Tie-breaker prefers autoUpdaterRelease because it includes SHA-256/SHA-512 checksums.
        return cmp >= 0 ? autoUpdaterRelease : downloadPageRelease;
    }

    internal static ReleaseInfo? ParseIdeAutoUpdaterJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("url", out var urlProp) || urlProp.ValueKind != JsonValueKind.String)
            return null;

        var rawUrl = urlProp.GetString();
        if (string.IsNullOrWhiteSpace(rawUrl))
            return null;

        var encodedUrl = EncodeSpacesInUrl(rawUrl);
        var (version, buildId) = ExtractVersionAndBuildFromUrl(encodedUrl);
        if (string.IsNullOrWhiteSpace(version))
        {
            if (root.TryGetProperty("productVersion", out var pv) && pv.ValueKind == JsonValueKind.String)
                version = pv.GetString();
        }

        if (string.IsNullOrWhiteSpace(version))
            return null;

        var commit = root.TryGetProperty("version", out var commitProp) && commitProp.ValueKind == JsonValueKind.String
            ? commitProp.GetString()
            : null;
        var sha256 = root.TryGetProperty("sha256hash", out var shaProp) && shaProp.ValueKind == JsonValueKind.String
            ? shaProp.GetString()
            : null;

        return new ReleaseInfo(
            AntigravityProduct.AntigravityIde,
            version,
            buildId,
            commit,
            encodedUrl,
            sha256,
            Sha512: null,
            ExpectedSizeBytes: null,
            DeterminePackageFormat(encodedUrl),
            "IDE Auto-Updater API");
    }

    internal static ReleaseInfo? ParseHubYamlManifest(string yaml, TargetOs os)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return null;

        string? version = null;
        string? firstUrl = null;
        string? firstSha512 = null;
        long? firstSize = null;
        string? topSha512 = null;

        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        bool inFiles = false;
        bool capturedFirstFile = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;

            if (trimmed.StartsWith("version:", StringComparison.Ordinal))
            {
                version = UnquoteYaml(trimmed["version:".Length..]);
                inFiles = false;
            }
            else if (trimmed.StartsWith("files:", StringComparison.Ordinal))
            {
                inFiles = true;
            }
            else if (trimmed.StartsWith("- url:", StringComparison.Ordinal) && inFiles && !capturedFirstFile)
            {
                firstUrl = UnquoteYaml(trimmed["- url:".Length..]);
            }
            else if (trimmed.StartsWith("url:", StringComparison.Ordinal) && inFiles && !capturedFirstFile && firstUrl is null)
            {
                firstUrl = UnquoteYaml(trimmed["url:".Length..]);
            }
            else if (trimmed.StartsWith("sha512:", StringComparison.Ordinal))
            {
                var value = UnquoteYaml(trimmed["sha512:".Length..]);
                if (inFiles && !capturedFirstFile && firstUrl is not null && firstSha512 is null)
                    firstSha512 = value;
                else if (!inFiles)
                    topSha512 ??= value;
            }
            else if (trimmed.StartsWith("size:", StringComparison.Ordinal) && inFiles && !capturedFirstFile && firstUrl is not null)
            {
                if (long.TryParse(UnquoteYaml(trimmed["size:".Length..]), out var parsedSize))
                    firstSize = parsedSize;
                capturedFirstFile = true;
            }
            else if (!rawLine.StartsWith(' ') && !rawLine.StartsWith('\t') && !trimmed.StartsWith('-'))
            {
                inFiles = false;
            }
        }

        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(firstUrl))
            return null;

        var encodedUrl = EncodeSpacesInUrl(firstUrl);
        var (_, buildId) = ExtractVersionAndBuildFromUrl(encodedUrl);

        return new ReleaseInfo(
            AntigravityProduct.AntigravityApp,
            version,
            buildId,
            Commit: null,
            encodedUrl,
            Sha256: null,
            firstSha512 ?? topSha512,
            firstSize,
            DeterminePackageFormat(encodedUrl),
            "Hub Auto-Updater Manifest");
    }

    internal static ReleaseInfo? ParseDownloadPageLink(
        string html,
        AntigravityProduct product,
        string platformAttributeName,
        string platformValue)
    {
        if (string.IsNullOrWhiteSpace(html))
            return null;

        foreach (Match match in AnchorTagRegex().Matches(html))
        {
            var tag = match.Value;
            var attrMatch = Regex.Match(
                tag,
                $@"\b{Regex.Escape(platformAttributeName)}\s*=\s*[""']([^""']+)[""']",
                RegexOptions.IgnoreCase);

            if (!attrMatch.Success ||
                !string.Equals(attrMatch.Groups[1].Value, platformValue, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var hrefMatch = HrefRegex().Match(tag);
            if (!hrefMatch.Success)
                continue;

            var url = EncodeSpacesInUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value));
            var (version, buildId) = ExtractVersionAndBuildFromUrl(url);
            if (string.IsNullOrWhiteSpace(version))
                continue;

            return new ReleaseInfo(
                product,
                version,
                buildId,
                Commit: null,
                url,
                Sha256: null,
                Sha512: null,
                ExpectedSizeBytes: null,
                DeterminePackageFormat(url),
                "antigravity.google/download");
        }

        return null;
    }

    internal static string? DeriveLinuxAppTarGzUrl(string existingArtifactUrl)
    {
        var lastSlash = existingArtifactUrl.LastIndexOf('/');
        if (lastSlash <= 0)
            return null;

        return existingArtifactUrl[..(lastSlash + 1)] + "Antigravity.tar.gz";
    }

    internal static (string? Version, string? BuildId) ExtractVersionAndBuildFromUrl(string url)
    {
        var match = VersionBuildRegex().Match(url);
        if (!match.Success)
            return (null, null);

        var version = match.Groups[1].Value;
        var buildId = match.Groups[2].Success ? match.Groups[2].Value : null;
        return (version, buildId);
    }

    internal static PackageFormat DeterminePackageFormat(string url)
    {
        var cleanUrl = url.Split('?', '#')[0];
        if (cleanUrl.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
            cleanUrl.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
        {
            return PackageFormat.TarGz;
        }

        if (cleanUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return PackageFormat.Zip;

        if (cleanUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return PackageFormat.WindowsExe;

        return PackageFormat.TarGz;
    }

    /// <summary>
    /// Compares two semantic version strings (e.g., "2.37.0" vs "2.36.0").
    /// Returns &gt; 0 if left &gt; right, &lt; 0 if left &lt; right, 0 if equal.
    /// </summary>
    public static int CompareVersions(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right))
            return 0;
        if (string.IsNullOrWhiteSpace(left))
            return -1;
        if (string.IsNullOrWhiteSpace(right))
            return 1;

        var leftClean = left.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        var rightClean = right.Trim().TrimStart('v', 'V').Split('-', '+')[0];

        if (Version.TryParse(leftClean, out var vLeft) && Version.TryParse(rightClean, out var vRight))
            return vLeft.CompareTo(vRight);

        return string.Compare(leftClean, rightClean, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> TryFetchStringAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> UrlExistsAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static string EncodeSpacesInUrl(string url) =>
        url.Trim().Replace(" ", "%20", StringComparison.Ordinal);

    private static string UnquoteYaml(string value) =>
        value.Trim().Trim('\'', '"');

    [GeneratedRegex(@"<a\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    [GeneratedRegex(@"/(?:stable|antigravity-hub)/(\d+\.\d+\.\d+)(?:-(\d+))?/", RegexOptions.IgnoreCase)]
    private static partial Regex VersionBuildRegex();
}
