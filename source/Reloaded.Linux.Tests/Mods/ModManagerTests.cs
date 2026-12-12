using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Tests.Install;

namespace Reloaded.Linux.Tests.Mods;

/// <summary>Synthetic mod archives (ModConfig.json plus placeholder files).</summary>
public sealed class ModManagerTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-mods-").FullName;
    private readonly HostLayout _layout;
    private readonly ModManager _mods;

    public ModManagerTests()
    {
        _layout = new HostLayout(Path.Combine(_tmp, "data"));
        _mods = new ModManager(_layout);
        AppConfigWriter.Write(_layout, "tsonic_win.exe", "Sonic Heroes", "/games/heroes/Tsonic_win.exe", null);
        AppConfigWriter.Write(_layout, "other.exe", "Other", "/games/other/other.exe", null);
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private static string ModConfig(string id, string name, string[]? apps = null, string[]? deps = null, bool universal = false) => $$"""
        {
          "ModId": "{{id}}", "ModName": "{{name}}", "ModVersion": "1.0.0",
          "SupportedAppId": [{{string.Join(",", (apps ?? []).Select(a => $"\"{a}\""))}}],
          "ModDependencies": [{{string.Join(",", (deps ?? []).Select(d => $"\"{d}\""))}}],
          "IsUniversalMod": {{(universal ? "true" : "false")}}
        }
        """;

    private string Archive(string name, params (string Path, string Content)[] entries)
    {
        var path = Path.Combine(_tmp, name);
        File.WriteAllBytes(path, ZipFixture.Make(entries));
        return path;
    }

    private async Task InstallStandardSet()
    {
        await _mods.InstallFromArchiveAsync(Archive("graphics.zip",
            ("Heroes Graphics/ModConfig.json", ModConfig("heroes.graphics", "Graphics", ["tsonic_win.exe"], ["reloaded.sharedlib.hooks"])),
            ("Heroes Graphics/heroes.graphics.dll", "dll")));
        await _mods.InstallFromArchiveAsync(Archive("hooks.zip",
            ("ModConfig.json", ModConfig("reloaded.sharedlib.hooks", "Hooks", universal: true)),
            ("Hooks.dll", "dll")));
        await _mods.InstallFromArchiveAsync(Archive("other.zip",
            ("Other/ModConfig.json", ModConfig("other.mod", "Other Mod", ["other.exe"]))));
    }

    [Fact]
    public async Task InstallsIntoFolderNamedByModIdAndFiltersByGame()
    {
        // Act
        await InstallStandardSet();

        // Assert
        Assert.True(File.Exists(Path.Combine(_layout.ModsDir, "heroes.graphics", "heroes.graphics.dll")));
        var heroes = _mods.ForGame("tsonic_win.exe");
        Assert.Equal(["Graphics", "Hooks"], heroes.Select(m => m.Config.ModName));
        Assert.All(heroes, m => Assert.False(m.Enabled));
        Assert.Equal(3, _mods.All().Count);
        Assert.Empty(Directory.EnumerateDirectories(_layout.DataRoot, ".extract-*")); // temp cleaned up
    }

    [Fact]
    public async Task ArchiveWithoutModConfigIsRejected()
    {
        // Act & Assert
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _mods.InstallFromArchiveAsync(Archive("readme.zip", ("readme.txt", "not a mod"))));
        Assert.Empty(_mods.All());
    }

    [Fact]
    public async Task EnableBringsInstalledDependenciesFirst()
    {
        // Arrange
        await InstallStandardSet();

        // Act
        var result = _mods.Enable("tsonic_win.exe", "heroes.graphics");

        // Assert
        Assert.Equal(["reloaded.sharedlib.hooks", "heroes.graphics"], result.Enabled);
        Assert.Empty(result.MissingDependencies);
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        Assert.Equal(["reloaded.sharedlib.hooks", "heroes.graphics"], app.SortedMods);
        Assert.Empty(AppConfigWriter.Read(_layout, "other.exe")!.EnabledMods); // other games untouched
        Assert.Empty(_mods.Enable("tsonic_win.exe", "heroes.graphics").Enabled); // idempotent
    }

    [Fact]
    public async Task MissingDependencyIsReported()
    {
        // Arrange
        await _mods.InstallFromArchiveAsync(Archive("g.zip",
            ("ModConfig.json", ModConfig("heroes.graphics", "Graphics", ["tsonic_win.exe"], ["reloaded.sharedlib.hooks"]))));

        // Act
        var result = _mods.Enable("tsonic_win.exe", "heroes.graphics");

        // Assert
        Assert.Equal(["heroes.graphics"], result.Enabled);
        Assert.Equal(["reloaded.sharedlib.hooks"], result.MissingDependencies);
    }

    [Fact]
    public async Task DisableKeepsOrderAndUninstallCleansEveryGame()
    {
        // Arrange
        await InstallStandardSet();
        _mods.Enable("tsonic_win.exe", "heroes.graphics");

        // Act
        var disabled = _mods.Disable("tsonic_win.exe", "heroes.graphics");
        var dependents = _mods.Dependents("reloaded.sharedlib.hooks");
        var uninstalled = _mods.Uninstall("reloaded.sharedlib.hooks");

        // Assert
        Assert.True(disabled);
        Assert.False(_mods.Disable("tsonic_win.exe", "heroes.graphics"));
        Assert.Equal(["heroes.graphics"], dependents);
        Assert.True(uninstalled);
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        Assert.Empty(app.EnabledMods);
        Assert.Equal(["heroes.graphics"], app.SortedMods);
        Assert.False(Directory.Exists(Path.Combine(_layout.ModsDir, "reloaded.sharedlib.hooks")));
        Assert.False(_mods.Uninstall("reloaded.sharedlib.hooks"));
    }

    [Fact]
    public async Task ReinstallReplacesTheOldCopy()
    {
        // Arrange
        await _mods.InstallFromArchiveAsync(Archive("v1.zip", ("ModConfig.json", ModConfig("m", "M", ["tsonic_win.exe"])), ("old.txt", "1")));

        // Act
        await _mods.InstallFromArchiveAsync(Archive("v2.zip", ("ModConfig.json", ModConfig("m", "M", ["tsonic_win.exe"])), ("new.txt", "2")));

        // Assert
        var folder = Path.Combine(_layout.ModsDir, "m");
        Assert.True(File.Exists(Path.Combine(folder, "new.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "old.txt")));
    }
}
