using System.Text;
using AntigravityUpdater.Core.Services;
using Xunit;

namespace AntigravityUpdater.Core.Tests;

public sealed class AsarPackageReaderTests
{
    [Fact]
    public void ReadPackageVersion_ValidAsar_ReturnsExactVersion()
    {
        var pkgJson = Encoding.UTF8.GetBytes("""{"name":"antigravity","version":"2.37.0"}""");
        var asarBytes = TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
        {
            ["package.json"] = pkgJson,
            ["other.txt"] = Encoding.UTF8.GetBytes("hello")
        });

        using var ms = new MemoryStream(asarBytes);
        var version = AsarPackageReader.ReadTextFile(ms, "package.json");
        Assert.NotNull(version);
        Assert.Contains("2.37.0", version);

        var tempFile = Path.Combine(Path.GetTempPath(), $"test-{Guid.NewGuid():N}.asar");
        try
        {
            File.WriteAllBytes(tempFile, asarBytes);
            Assert.Equal("2.37.0", AsarPackageReader.ReadPackageVersion(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTextFile_MissingEntry_ReturnsNull()
    {
        var asarBytes = TestArchiveHelper.BuildSyntheticAsar(new Dictionary<string, byte[]>
        {
            ["other.txt"] = Encoding.UTF8.GetBytes("hello")
        });

        using var ms = new MemoryStream(asarBytes);
        Assert.Null(AsarPackageReader.ReadTextFile(ms, "package.json"));
    }

    [Fact]
    public void ReadTextFile_TruncatedHeader_ThrowsInvalidDataException()
    {
        using var ms = new MemoryStream([1, 2, 3, 4]);
        Assert.Throws<InvalidDataException>(() => AsarPackageReader.ReadTextFile(ms, "package.json"));
    }
}
