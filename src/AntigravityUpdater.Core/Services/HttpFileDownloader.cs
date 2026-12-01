using System.Diagnostics;
using System.Security.Cryptography;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface IFileDownloader
{
    Task<string> DownloadAndVerifyAsync(
        ReleaseInfo release,
        string destinationFilePath,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Streams package downloads with speed/percentage progress and SHA-256/SHA-512 integrity verification.
/// </summary>
public sealed class HttpFileDownloader : IFileDownloader
{
    private readonly HttpClient _httpClient;

    public HttpFileDownloader(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<string> DownloadAndVerifyAsync(
        ReleaseInfo release,
        string destinationFilePath,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Downloading,
            $"Connecting to {new Uri(release.DownloadUrl).Host}..."));

        using var response = await _httpClient.GetAsync(
            release.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength ?? release.ExpectedSizeBytes;
        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);

        await using (var fileStream = new FileStream(
            destinationFilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true))
        {
            var buffer = new byte[81920];
            long totalRead = 0;
            var sw = Stopwatch.StartNew();
            var lastReportMs = 0L;

            while (true)
            {
                int read = await contentStream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                    break;

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                totalRead += read;

                long elapsedMs = sw.ElapsedMilliseconds;
                if (elapsedMs - lastReportMs >= 100)
                {
                    lastReportMs = elapsedMs;
                    ReportDownloadProgress(progress, totalRead, totalBytes, elapsedMs);
                }
            }

            await fileStream.FlushAsync(cancellationToken);
            ReportDownloadProgress(progress, totalRead, totalBytes, Math.Max(1, sw.ElapsedMilliseconds));
        }

        progress?.Report(UpdateProgress.Indeterminate(
            UpdateStage.Verifying,
            "Verifying package integrity..."));

        await VerifyDownloadedFileAsync(release, destinationFilePath, cancellationToken);
        return destinationFilePath;
    }

    public static async Task VerifyDownloadedFileAsync(
        ReleaseInfo release,
        string filePath,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists || info.Length == 0)
            throw new InvalidDataException("Downloaded package file is empty.");

        if (release.ExpectedSizeBytes is long expectedSize && expectedSize > 0 && info.Length != expectedSize)
        {
            throw new InvalidDataException(
                $"Downloaded file size mismatch: expected {expectedSize} bytes, got {info.Length} bytes.");
        }

        if (!string.IsNullOrWhiteSpace(release.Sha256))
        {
            await using var stream = File.OpenRead(filePath);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken);
            var actualHex = Convert.ToHexString(hash);
            if (!string.Equals(actualHex, release.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"SHA-256 checksum mismatch. Expected {release.Sha256}, computed {actualHex}.");
            }
        }

        if (!string.IsNullOrWhiteSpace(release.Sha512))
        {
            await using var stream = File.OpenRead(filePath);
            var hash = await SHA512.HashDataAsync(stream, cancellationToken);
            var expected = release.Sha512.Trim();
            var actualBase64 = Convert.ToBase64String(hash);
            var actualHex = Convert.ToHexString(hash);

            if (!string.Equals(actualBase64, expected, StringComparison.Ordinal) &&
                !string.Equals(actualHex, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("SHA-512 checksum mismatch.");
            }
        }
    }

    private static void ReportDownloadProgress(
        IProgress<UpdateProgress>? progress,
        long totalRead,
        long? totalBytes,
        long elapsedMs)
    {
        if (progress is null)
            return;

        double seconds = Math.Max(0.001, elapsedMs / 1000.0);
        double bytesPerSec = totalRead / seconds;
        double mbRead = totalRead / (1024.0 * 1024.0);
        double mbPerSec = bytesPerSec / (1024.0 * 1024.0);

        if (totalBytes is long total && total > 0)
        {
            double pct = Math.Clamp(totalRead * 100.0 / total, 0, 100);
            double mbTotal = total / (1024.0 * 1024.0);
            progress.Report(UpdateProgress.Determinate(
                UpdateStage.Downloading,
                pct,
                totalRead,
                total,
                bytesPerSec,
                $"Downloading: {mbRead:F1} / {mbTotal:F1} MB ({mbPerSec:F1} MB/s)"));
        }
        else
        {
            progress.Report(new UpdateProgress(
                UpdateStage.Downloading,
                null,
                totalRead,
                null,
                bytesPerSec,
                $"Downloading: {mbRead:F1} MB ({mbPerSec:F1} MB/s)"));
        }
    }
}
