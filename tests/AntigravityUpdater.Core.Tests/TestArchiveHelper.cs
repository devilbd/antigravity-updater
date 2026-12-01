using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace AntigravityUpdater.Core.Tests;

internal static class TestArchiveHelper
{
    public static byte[] BuildSyntheticAsar(Dictionary<string, byte[]> files)
    {
        using var dataStream = new MemoryStream();
        var fileEntries = new Dictionary<string, object>();

        foreach (var (name, content) in files)
        {
            long offset = dataStream.Position;
            dataStream.Write(content, 0, content.Length);
            fileEntries[name] = new
            {
                size = content.Length,
                offset = offset.ToString()
            };
        }

        var headerObj = new { files = fileEntries };
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(headerObj));
        int alignedJsonLength = (jsonBytes.Length + 3) & ~3;
        int jsonPickleSize = alignedJsonLength + 4;
        int headerPickleSize = jsonPickleSize + 4;

        using var outStream = new MemoryStream();
        Span<byte> prefix = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix[..4], 4);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.Slice(4, 4), (uint)headerPickleSize);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.Slice(8, 4), (uint)jsonPickleSize);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.Slice(12, 4), (uint)jsonBytes.Length);
        outStream.Write(prefix);
        outStream.Write(jsonBytes);

        int padding = alignedJsonLength - jsonBytes.Length;
        for (int i = 0; i < padding; i++)
            outStream.WriteByte(0);

        dataStream.Position = 0;
        dataStream.CopyTo(outStream);
        return outStream.ToArray();
    }

    public static void CreateTarGz(
        string outputTarGzPath,
        IEnumerable<(string Path, byte[]? Data, UnixFileMode Mode, string? SymlinkTarget)> entries)
    {
        var dir = Path.GetDirectoryName(outputTarGzPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        using var fileStream = File.Create(outputTarGzPath);
        using var gzipStream = new GZipStream(fileStream, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzipStream, TarEntryFormat.Pax);

        foreach (var (path, data, mode, symlinkTarget) in entries)
        {
            if (symlinkTarget is not null)
            {
                var sym = new PaxTarEntry(TarEntryType.SymbolicLink, path)
                {
                    LinkName = symlinkTarget,
                    Mode = mode
                };
                writer.WriteEntry(sym);
            }
            else if (data is null || path.EndsWith('/'))
            {
                var dirEntry = new PaxTarEntry(TarEntryType.Directory, path)
                {
                    Mode = mode == UnixFileMode.None
                        ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                          UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                          UnixFileMode.OtherRead | UnixFileMode.OtherExecute
                        : mode
                };
                writer.WriteEntry(dirEntry);
            }
            else
            {
                var fileEntry = new PaxTarEntry(TarEntryType.RegularFile, path)
                {
                    Mode = mode == UnixFileMode.None
                        ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead
                        : mode,
                    DataStream = new MemoryStream(data)
                };
                writer.WriteEntry(fileEntry);
            }
        }
    }
}
