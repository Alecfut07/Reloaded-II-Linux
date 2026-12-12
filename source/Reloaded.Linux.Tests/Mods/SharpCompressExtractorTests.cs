using System.IO.Compression;
using Reloaded.Linux.Core.Mods;
using Reloaded.Mod.Loader.Update.Providers;

namespace Reloaded.Linux.Tests.Mods;

public sealed class SharpCompressExtractorTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-tests-").FullName;

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private string MakeZip(params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_tmp, "mod.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
        return path;
    }

    [Fact]
    public async Task ExtractsNestedFilesAndWindowsSeparators()
    {
        // Arrange
        var zip = MakeZip(("MyMod/ModConfig.json", "{}"), ("MyMod\\Redirector\\file.txt", "x"));
        var dest = Path.Combine(_tmp, "out");
        var reports = new List<double>();

        // Act
        await new SharpCompressExtractor().ExtractPackageAsync(zip, dest, new SyncProgress(reports.Add));

        // Assert
        Assert.Equal("{}", File.ReadAllText(Path.Combine(dest, "MyMod", "ModConfig.json")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(dest, "MyMod", "Redirector", "file.txt")));
        Assert.Equal(1, reports[^1]);
    }

    [Fact]
    public async Task RefusesEntriesThatEscapeTheTarget()
    {
        // Arrange
        var zip = MakeZip(("../evil.txt", "x"));

        // Act & Assert
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SharpCompressExtractor().ExtractPackageAsync(zip, Path.Combine(_tmp, "out")));
        Assert.False(File.Exists(Path.Combine(_tmp, "evil.txt")));
    }

    [Fact]
    public void ProviderAcceptsReplacement()
    {
        // Arrange
        var original = PackageExtractorProvider.Default;
        try
        {
            // Act
            PackageExtractorProvider.Default = new SharpCompressExtractor();

            // Assert
            Assert.IsType<SharpCompressExtractor>(PackageExtractorProvider.Default);
            Assert.Throws<ArgumentNullException>(() => PackageExtractorProvider.Default = null!);
        }
        finally
        {
            PackageExtractorProvider.Default = original;
        }
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
