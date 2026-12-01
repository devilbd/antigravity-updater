using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace AntigravityUpdater.Core.Services;

/// <summary>
/// Pure-C# reader for Electron .asar archives (Chromium Pickle header + JSON file index).
/// </summary>
public static class AsarPackageReader
{
    private const int HeaderPrefixBytes = 16;

    /// <summary>
    /// Reads a UTF-8 text file (such as "package.json") from an Electron .asar archive.
    /// </summary>
    public static string? ReadTextFile(string asarPath, string entryPath)
    {
        if (!File.Exists(asarPath))
            return null;

        using var stream = File.OpenRead(asarPath);
        return ReadTextFile(stream, entryPath);
    }

    /// <summary>
    /// Reads a UTF-8 text file from an open .asar archive stream.
    /// </summary>
    public static string? ReadTextFile(Stream stream, string entryPath)
    {
        if (stream.Length < HeaderPrefixBytes)
            throw new InvalidDataException("Invalid ASAR archive: file is smaller than the 16-byte header.");

        Span<byte> prefix = stackalloc byte[HeaderPrefixBytes];
        stream.ReadExactly(prefix);

        // Chromium Pickle header layout:
        // [0..3]: uint32 payloadSize (typically 4)
        // [4..7]: uint32 headerPickleSize (total byte length of header pickle payload; base data offset = 8 + headerPickleSize)
        // [8..11]: uint32 jsonPicklePayloadSize
        // [12..15]: uint32 jsonStringByteLength
        var headerPickleSize = BinaryPrimitives.ReadUInt32LittleEndian(prefix.Slice(4, 4));
        var jsonByteLength = BinaryPrimitives.ReadUInt32LittleEndian(prefix.Slice(12, 4));

        if (jsonByteLength == 0 || jsonByteLength > 64 * 1024 * 1024)
            throw new InvalidDataException($"Invalid ASAR JSON index size: {jsonByteLength} bytes.");

        long dataSectionOffset = 8L + headerPickleSize;
        if (dataSectionOffset < HeaderPrefixBytes + jsonByteLength || dataSectionOffset > stream.Length)
            throw new InvalidDataException("Invalid ASAR archive: corrupt header offset.");

        var jsonBytes = new byte[jsonByteLength];
        stream.ReadExactly(jsonBytes);

        using var doc = JsonDocument.Parse(jsonBytes);
        var current = doc.RootElement;
        var segments = entryPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

        for (int i = 0; i < segments.Length; i++)
        {
            if (!current.TryGetProperty("files", out var filesElement) ||
                !filesElement.TryGetProperty(segments[i], out var next))
            {
                return null;
            }

            current = next;
        }

        if (!current.TryGetProperty("offset", out var offsetElement) ||
            !current.TryGetProperty("size", out var sizeElement))
        {
            return null;
        }

        var relativeOffset = offsetElement.ValueKind == JsonValueKind.String
            ? long.Parse(offsetElement.GetString()!)
            : offsetElement.GetInt64();
        var size = sizeElement.GetInt32();

        if (size < 0 || dataSectionOffset + relativeOffset + size > stream.Length)
            throw new InvalidDataException($"Invalid ASAR entry bounds for '{entryPath}'.");

        stream.Seek(dataSectionOffset + relativeOffset, SeekOrigin.Begin);
        var entryBuffer = new byte[size];
        stream.ReadExactly(entryBuffer);
        return Encoding.UTF8.GetString(entryBuffer);
    }

    /// <summary>
    /// Extracts the "version" property from the root package.json inside an .asar archive.
    /// </summary>
    public static string? ReadPackageVersion(string asarPath)
    {
        var packageJson = ReadTextFile(asarPath, "package.json");
        if (string.IsNullOrWhiteSpace(packageJson))
            return null;

        using var doc = JsonDocument.Parse(packageJson);
        if (doc.RootElement.TryGetProperty("version", out var versionProp) &&
            versionProp.ValueKind == JsonValueKind.String)
        {
            return versionProp.GetString();
        }

        return null;
    }
}
