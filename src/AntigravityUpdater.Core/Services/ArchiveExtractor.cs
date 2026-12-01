using System.Formats.Tar;
using System.IO.Compression;
using AntigravityUpdater.Core.Models;

namespace AntigravityUpdater.Core.Services;

public interface IArchiveExtractor
{
    Task<string> ExtractAndNormalizePayloadAsync(
        string archivePath,
        PackageFormat format,
        AntigravityProduct product,
        string stagingDirectory,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Extracts .tar.gz and .zip archives with byte-level progress, traversal protection,
/// Unix permission/symlink preservation, and automatic subfolder hoisting.
/// </summary>
public sealed class ArchiveExtractor : IArchiveExtractor
{
    private readonly IRuntimePlatformInfo _platform;

    public ArchiveExtractor(IRuntimePlatformInfo platform)
    {
        _platform = platform;
    }

    public async Task<string> ExtractAndNormalizePayloadAsync(
        string archivePath,
        PackageFormat format,
        AntigravityProduct product,
        string stagingDirectory,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var rawExtractDir = Path.Combine(stagingDirectory, "extracted");
        if (Directory.Exists(rawExtractDir))
            Directory.Delete(rawExtractDir, recursive: true);
        Directory.CreateDirectory(rawExtractDir);

        switch (format)
        {
            case PackageFormat.TarGz:
                await ExtractTarGzAsync(archivePath, rawExtractDir, progress, cancellationToken);
                break;
            case PackageFormat.Zip:
                await ExtractZipAsync(archivePath, rawExtractDir, progress, cancellationToken);
                break;
            default:
                throw new NotSupportedException($"Archive format '{format}' is not extractable as an archive.");
        }

        var payloadRoot = ResolvePayloadRoot(rawExtractDir, product);
        var normalizedPayloadDir = Path.Combine(stagingDirectory, "payload");
        if (Directory.Exists(normalizedPayloadDir))
            Directory.Delete(normalizedPayloadDir, recursive: true);

        if (string.Equals(
                Path.GetFullPath(payloadRoot),
                Path.GetFullPath(rawExtractDir),
                StringComparison.Ordinal))
        {
            Directory.Move(rawExtractDir, normalizedPayloadDir);
        }
        else
        {
            Directory.Move(payloadRoot, normalizedPayloadDir);
            if (Directory.Exists(rawExtractDir))
                Directory.Delete(rawExtractDir, recursive: true);
        }

        EnsureExecutablePermissions(normalizedPayloadDir, product);
        return normalizedPayloadDir;
    }

    private static async Task ExtractTarGzAsync(
        string archivePath,
        string destinationDir,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var totalBytes = new FileInfo(archivePath).Length;
        await using var fileStream = File.OpenRead(archivePath);
        using var countingStream = new CountingReadStream(fileStream, totalBytes, bytesRead =>
        {
            double pct = totalBytes > 0 ? Math.Clamp(bytesRead * 100.0 / totalBytes, 0, 100) : 0;
            progress?.Report(UpdateProgress.Determinate(
                UpdateStage.Extracting,
                pct,
                bytesRead,
                totalBytes,
                null,
                $"Extracting archive: {pct:F0}%"));
        });

        await using var gzipStream = new GZipStream(countingStream, CompressionMode.Decompress);
        await using var tarReader = new TarReader(gzipStream);

        var rootFullPath = Path.GetFullPath(destinationDir);
        var deferredPermissions = new List<(string Path, UnixFileMode Mode)>();

        TarEntry? entry;
        while ((entry = await tarReader.GetNextEntryAsync(copyData: false, cancellationToken)) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(entry.Name) || entry.Name is "." or "./")
                continue;

            var targetPath = ResolveSafePath(rootFullPath, entry.Name);

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(targetPath);
                    if (!OperatingSystem.IsWindows())
                        deferredPermissions.Add((targetPath, entry.Mode));
                    break;

                case TarEntryType.SymbolicLink:
                {
                    EnsureParentDirectory(targetPath);
                    if (File.Exists(targetPath) || Directory.Exists(targetPath))
                        File.Delete(targetPath);

                    if (!string.IsNullOrEmpty(entry.LinkName))
                    {
                        ValidateSymlinkTarget(rootFullPath, targetPath, entry.LinkName);
                        File.CreateSymbolicLink(targetPath, entry.LinkName);
                    }
                    break;
                }

                case TarEntryType.RegularFile:
                case TarEntryType.V7RegularFile:
                {
                    EnsureParentDirectory(targetPath);
                    if (File.Exists(targetPath))
                        File.Delete(targetPath);

                    if (entry.DataStream is not null)
                    {
                        await using var outStream = File.Create(targetPath);
                        await entry.DataStream.CopyToAsync(outStream, cancellationToken);
                    }
                    else
                    {
                        await File.WriteAllBytesAsync(targetPath, [], cancellationToken);
                    }

                    if (!OperatingSystem.IsWindows())
                    {
                        TrySetUnixMode(targetPath, entry.Mode);
                    }
                    break;
                }

                case TarEntryType.HardLink:
                {
                    if (!string.IsNullOrWhiteSpace(entry.LinkName))
                    {
                        var linkTarget = ResolveSafePath(rootFullPath, entry.LinkName);
                        EnsureParentDirectory(targetPath);
                        if (File.Exists(linkTarget))
                            File.Copy(linkTarget, targetPath, overwrite: true);
                    }
                    break;
                }
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            // Apply directory modes deepest-first so restrictive modes do not block child creation.
            foreach (var (dirPath, mode) in deferredPermissions.OrderByDescending(x => x.Path.Length))
            {
                TrySetUnixMode(dirPath, mode);
            }
        }

        progress?.Report(UpdateProgress.Determinate(
            UpdateStage.Extracting,
            100,
            totalBytes,
            totalBytes,
            null,
            "Extraction complete (100%)"));
    }

    private static async Task ExtractZipAsync(
        string archivePath,
        string destinationDir,
        IProgress<UpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read);

        var rootFullPath = Path.GetFullPath(destinationDir);
        long totalUncompressed = archive.Entries.Sum(e => Math.Max(0, e.Length));
        long processedBytes = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetPath = ResolveSafePath(rootFullPath, entry.FullName);

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            EnsureParentDirectory(targetPath);
            await using var entryStream = entry.Open();
            await using var outStream = File.Create(targetPath);
            await entryStream.CopyToAsync(outStream, cancellationToken);

            processedBytes += Math.Max(0, entry.Length);
            double pct = totalUncompressed > 0
                ? Math.Clamp(processedBytes * 100.0 / totalUncompressed, 0, 100)
                : 100;

            progress?.Report(UpdateProgress.Determinate(
                UpdateStage.Extracting,
                pct,
                processedBytes,
                totalUncompressed,
                null,
                $"Extracting zip: {pct:F0}%"));
        }

        progress?.Report(UpdateProgress.Determinate(
            UpdateStage.Extracting,
            100,
            totalUncompressed,
            totalUncompressed,
            null,
            "Extraction complete (100%)"));
    }

    /// <summary>
    /// Locates the canonical application directory inside the extracted folder tree so any
    /// extra wrapper subfolder is hoisted away and both apps sit at the same sibling level.
    /// </summary>
    internal string ResolvePayloadRoot(string extractedRoot, AntigravityProduct product)
    {
        var queue = new Queue<string>();
        queue.Enqueue(extractedRoot);

        while (queue.Count > 0)
        {
            var candidate = queue.Dequeue();
            if (HasCanonicalMarkers(candidate, product))
                return candidate;

            foreach (var subDir in Directory.GetDirectories(candidate).OrderBy(d => d, StringComparer.Ordinal))
            {
                queue.Enqueue(subDir);
            }
        }

        // Fallback: unwrap single-directory wrappers until we reach multi-entry app content.
        var current = extractedRoot;
        while (true)
        {
            var files = Directory.GetFiles(current);
            var dirs = Directory.GetDirectories(current);
            if (files.Length == 0 && dirs.Length == 1)
            {
                current = dirs[0];
                continue;
            }

            return current;
        }
    }

    private bool HasCanonicalMarkers(string directory, AntigravityProduct product)
    {
        if (product == AntigravityProduct.AntigravityApp)
        {
            bool hasExe = File.Exists(Path.Combine(directory, "antigravity")) ||
                          File.Exists(Path.Combine(directory, "Antigravity.exe"));
            bool hasAsar = File.Exists(Path.Combine(directory, "resources", "app.asar"));
            return hasExe && hasAsar;
        }

        bool hasIdeExe = File.Exists(Path.Combine(directory, "antigravity-ide")) ||
                         File.Exists(Path.Combine(directory, "Antigravity IDE.exe"));
        bool hasProductJson = File.Exists(Path.Combine(directory, "resources", "app", "product.json"));
        return hasIdeExe && hasProductJson;
    }

    private void EnsureExecutablePermissions(string payloadDir, AntigravityProduct product)
    {
        if (OperatingSystem.IsWindows())
            return;

        var candidates = product == AntigravityProduct.AntigravityApp
            ? new[]
            {
                "antigravity",
                "chrome-sandbox",
                "chrome_crashpad_handler",
                Path.Combine("resources", "bin", "language_server")
            }
            : new[]
            {
                "antigravity-ide",
                Path.Combine("bin", "antigravity-ide"),
                "chrome-sandbox",
                "chrome_crashpad_handler"
            };

        foreach (var relPath in candidates)
        {
            var fullPath = Path.Combine(payloadDir, relPath);
            if (!File.Exists(fullPath) || File.ResolveLinkTarget(fullPath, returnFinalTarget: false) is not null)
                continue;

            try
            {
                var current = File.GetUnixFileMode(fullPath);
                var updated = current | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if (updated != current)
                    File.SetUnixFileMode(fullPath, updated);
            }
            catch
            {
                // Ignore if filesystem does not support POSIX permissions (e.g. NTFS/exFAT mount).
            }
        }
    }

    internal static string ResolveSafePath(string rootFullPath, string entryRelativePath)
    {
        var normalizedRoot = rootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
        var cleanRel = entryRelativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);

        if (Path.IsPathRooted(cleanRel))
            throw new InvalidDataException($"Archive entry '{entryRelativePath}' attempts to write to a rooted path.");

        var combined = Path.GetFullPath(Path.Combine(rootFullPath, cleanRel));
        if (!combined.StartsWith(normalizedRoot, StringComparison.Ordinal) &&
            !string.Equals(combined, rootFullPath, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Archive entry '{entryRelativePath}' escapes the extraction directory.");
        }

        return combined;
    }

    private static void ValidateSymlinkTarget(string rootFullPath, string linkPath, string linkTarget)
    {
        if (Path.IsPathRooted(linkTarget))
        {
            throw new InvalidDataException(
                $"Archive symlink '{linkPath}' points to an absolute target '{linkTarget}'.");
        }

        var linkDir = Path.GetDirectoryName(linkPath) ?? rootFullPath;
        var resolved = Path.GetFullPath(Path.Combine(linkDir, linkTarget));
        var normalizedRoot = rootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;

        if (!resolved.StartsWith(normalizedRoot, StringComparison.Ordinal) &&
            !string.Equals(resolved, rootFullPath, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Archive symlink '{linkPath}' targets '{linkTarget}' outside the extraction root.");
        }
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parent))
            Directory.CreateDirectory(parent);
    }

    private static void TrySetUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows() || mode == UnixFileMode.None)
            return;

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch
        {
            // Ignore on filesystems without POSIX mode bits.
        }
    }

    private sealed class CountingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _totalBytes;
        private readonly Action<long> _onBytesRead;
        private long _totalRead;
        private long _lastReported;

        public CountingReadStream(Stream inner, long totalBytes, Action<long> onBytesRead)
        {
            _inner = inner;
            _totalBytes = totalBytes;
            _onBytesRead = onBytesRead;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _inner.Read(buffer, offset, count);
            Advance(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await _inner.ReadAsync(buffer, cancellationToken);
            Advance(read);
            return read;
        }

        private void Advance(int read)
        {
            if (read <= 0)
                return;

            _totalRead += read;
            if (_totalBytes <= 0 || _totalRead - _lastReported >= Math.Max(65536, _totalBytes / 100))
            {
                _lastReported = _totalRead;
                _onBytesRead(_totalRead);
            }
        }

        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
