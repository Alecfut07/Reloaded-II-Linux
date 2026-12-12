using System.Text.Json;
using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

public sealed class LoaderConfigWriterTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-cfg-").FullName;

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    [Fact]
    public void WritesBootstrapperFieldsAsZPaths()
    {
        // Arrange
        var layout = HostLayout.Default("/home/deck");

        // Act
        var path = LoaderConfigWriter.Write(_tmp, layout);

        // Assert
        Assert.Equal(Path.Combine(_tmp, "Reloaded-Mod-Loader-II", "ReloadedII.json"), path);
        var json = JsonDocument.Parse(File.ReadAllBytes(path)).RootElement;
        Assert.Equal(@"Z:\home\deck\.local\share\ReloadedIILinux\Reloaded\Loader\x86\Reloaded.Mod.Loader.dll", json.GetProperty("LoaderPath32").GetString());
        Assert.Equal(@"Z:\home\deck\.local\share\ReloadedIILinux\Reloaded\Loader\x64\Reloaded.Mod.Loader.dll", json.GetProperty("LoaderPath64").GetString());
        Assert.Equal(@"Z:\home\deck\.local\share\ReloadedIILinux\Reloaded\Reloaded-II.exe", json.GetProperty("LauncherPath").GetString());
        Assert.Equal(@"Z:\home\deck\.local\share\ReloadedIILinux\Mods", json.GetProperty("ModConfigDirectory").GetString());
        Assert.Equal(@"Z:\home\deck\.local\share\ReloadedIILinux\Apps", json.GetProperty("ApplicationConfigDirectory").GetString());
        Assert.False(json.GetProperty("ShowConsole").GetBoolean());
    }

    [Fact]
    public void KeepsFieldsItDoesNotOwn()
    {
        // Arrange
        var path = LoaderConfigWriter.PathIn(_tmp);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "LoaderPath32": "C:\\old.dll", "ForceModPrereleases": true, "ShowConsole": true }""");

        // Act
        LoaderConfigWriter.Write(_tmp, HostLayout.Default("/home/deck"));

        // Assert
        var json = JsonDocument.Parse(File.ReadAllBytes(path)).RootElement;
        Assert.True(json.GetProperty("ForceModPrereleases").GetBoolean());
        Assert.False(json.GetProperty("ShowConsole").GetBoolean());
        Assert.StartsWith(@"Z:\", json.GetProperty("LoaderPath32").GetString());
    }

    [Fact]
    public void LoaderCanReadWhatWeWrite()
    {
        // Arrange
        var path = LoaderConfigWriter.Write(_tmp, HostLayout.Default("/home/deck"));

        // Act: deserialize with Reloaded's own config type (no SanitizeConfig).
        var config = JsonSerializer.Deserialize<Reloaded.Mod.Loader.IO.Config.LoaderConfig>(File.ReadAllBytes(path))!;

        // Assert
        Assert.EndsWith(@"x86\Reloaded.Mod.Loader.dll", config.LoaderPath32);
        Assert.False(config.ShowConsole);
        Assert.False(config.FirstLaunch);
    }
}
