using System.IO.Compression;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

/// <summary>Synthetic loader release and game folder; the "DLLs" are placeholder bytes.</summary>
public sealed class AsiDeployerTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-asi-").FullName;
    private readonly HostLayout _layout;
    private readonly string _exe;

    public AsiDeployerTests()
    {
        _layout = new HostLayout(Path.Combine(_tmp, "data"));

        // SharpCompress detects archives by content, so a zip stands in for UltimateAsiLoader.7z.
        var archive = AsiDeployer.AsiLoaderArchive(_layout);
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "ASILoader32.dll", "ASILoader64.dll" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("asi-" + name);
            }
        }
        foreach (var arch in new[] { PeArchitecture.X86, PeArchitecture.X64 })
        {
            var boot = AsiDeployer.BootstrapperDll(_layout, arch);
            Directory.CreateDirectory(Path.GetDirectoryName(boot)!);
            File.WriteAllText(boot, "bootstrapper-" + arch);
        }

        var game = Path.Combine(_tmp, "Sonic Heroes");
        Directory.CreateDirectory(Path.Combine(game, "scripts"));
        File.WriteAllText(Path.Combine(game, "scripts", "SonicHeroes.WidescreenFix.asi"), "other plugin");
        _exe = Path.Combine(game, "Tsonic_win.EXE");
        File.WriteAllText(_exe, "exe");
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    [Fact]
    public void DeploysEvenWhenAnotherAsiIsPresent()
    {
        // Act
        var result = AsiDeployer.Deploy(_exe, PeArchitecture.X86, "dsound", _layout);

        // Assert
        Assert.Equal("asi-ASILoader32.dll", File.ReadAllText(result.ProxyPath));
        Assert.Equal("dsound.dll", Path.GetFileName(result.ProxyPath));
        Assert.Equal("bootstrapper-X86", File.ReadAllText(result.BootstrapperPath));
        Assert.Equal(Path.GetDirectoryName(_exe), Path.GetDirectoryName(result.BootstrapperPath));
    }

    [Fact]
    public void RedeployOverwritesOurOwnButRefusesForeign()
    {
        // Arrange
        AsiDeployer.Deploy(_exe, PeArchitecture.X64, "version", _layout);
        var foreign = Path.Combine(Path.GetDirectoryName(_exe)!, "DSOUND.DLL");
        File.WriteAllText(foreign, "someone else's dsound");

        // Act & Assert
        AsiDeployer.Deploy(_exe, PeArchitecture.X64, "version", _layout); // ours: fine
        var e = Assert.Throws<ForeignProxyException>(() => AsiDeployer.Deploy(_exe, PeArchitecture.X86, "dsound", _layout));
        Assert.Equal(foreign, e.Path);
        Assert.Equal("someone else's dsound", File.ReadAllText(foreign));
    }

    [Fact]
    public void RemoveDeletesOnlyOurFiles()
    {
        // Arrange
        var deployed = AsiDeployer.Deploy(_exe, PeArchitecture.X86, "dsound", _layout);
        var foreign = Path.Combine(Path.GetDirectoryName(_exe)!, "winmm.dll");
        File.WriteAllText(foreign, "foreign");

        // Act
        var removed = AsiDeployer.Remove(_exe, PeArchitecture.X86, "dsound", _layout);
        var removedForeign = AsiDeployer.Remove(_exe, PeArchitecture.X86, "winmm", _layout);

        // Assert
        Assert.Equal([deployed.ProxyPath, deployed.BootstrapperPath], removed);
        Assert.Empty(removedForeign);
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(_exe)!, "scripts", "SonicHeroes.WidescreenFix.asi")));
    }
}
