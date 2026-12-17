using Reloaded.Linux.Core.Games;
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
    public async Task EnableAlsoEnablesInstalledDependenciesAndKeepsTheListOrder()
    {
        // Arrange
        await InstallStandardSet();

        // Act
        var result = _mods.Enable("tsonic_win.exe", "heroes.graphics");

        // Assert
        Assert.Equal(["reloaded.sharedlib.hooks", "heroes.graphics"], result.Enabled);
        Assert.Empty(result.MissingDependencies);
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        // The visible order (by name until the user moves something); the loader itself starts dependencies first.
        Assert.Equal(["heroes.graphics", "reloaded.sharedlib.hooks"], app.SortedMods);
        Assert.Equal(["heroes.graphics", "reloaded.sharedlib.hooks"], app.EnabledMods);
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
    public async Task TurningOffTheLastModThatNeedsALibraryTurnsTheLibraryOff()
    {
        // Arrange: two Heroes mods share the redirector (a library for no game, so it has no switch in the list)
        await _mods.InstallFromArchiveAsync(Archive("a.zip",
            ("ModConfig.json", ModConfig("heroes.a", "A", ["tsonic_win.exe"], ["reloaded.universal.redirector"]))));
        await _mods.InstallFromArchiveAsync(Archive("b.zip",
            ("ModConfig.json", ModConfig("heroes.b", "B", ["tsonic_win.exe"], ["reloaded.universal.redirector"]))));
        await _mods.InstallFromArchiveAsync(Archive("r.zip",
            ("ModConfig.json", ModConfig("reloaded.universal.redirector", "Redirector", ["reloaded-ii"]))));
        _mods.Enable("tsonic_win.exe", "heroes.a");
        _mods.Enable("tsonic_win.exe", "heroes.b");

        // Act
        _mods.Disable("tsonic_win.exe", "heroes.a");
        var afterFirst = AppConfigWriter.Read(_layout, "tsonic_win.exe")!.EnabledMods;
        _mods.Disable("tsonic_win.exe", "heroes.b");
        var afterBoth = AppConfigWriter.Read(_layout, "tsonic_win.exe")!.EnabledMods;

        // Assert
        Assert.Contains("reloaded.universal.redirector", afterFirst);
        Assert.Empty(afterBoth);
    }

    [Fact]
    public async Task LibrariesLeftOnWithNoModNeedingThemAreTurnedOff()
    {
        // Arrange: what earlier versions left behind (every mod off, the library still on)
        await _mods.InstallFromArchiveAsync(Archive("r.zip",
            ("ModConfig.json", ModConfig("reloaded.universal.redirector", "Redirector", ["reloaded-ii"]))));
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        app.EnabledMods = ["reloaded.universal.redirector", "not.installed"];
        AppConfigWriter.Save(_layout, app);

        // Act
        var disabled = _mods.DisableUnusedLibraries("tsonic_win.exe");

        // Assert
        Assert.Equal(["reloaded.universal.redirector"], disabled);
        Assert.Equal(["not.installed"], AppConfigWriter.Read(_layout, "tsonic_win.exe")!.EnabledMods);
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

    [Fact]
    public async Task MoveChangesLoadOrderAndEnabledModsFollowIt()
    {
        // Arrange
        await InstallStandardSet();
        await _mods.InstallFromArchiveAsync(Archive("fe.zip", ("ModConfig.json", ModConfig("sonicheroes.utils.fixededition", "SH:FE", ["tsonic_win.exe"]))));
        _mods.Enable("tsonic_win.exe", "heroes.graphics");
        _mods.Enable("tsonic_win.exe", "sonicheroes.utils.fixededition");

        // Act
        var index = _mods.Move("tsonic_win.exe", "sonicheroes.utils.fixededition", 0);

        // Assert
        Assert.Equal(0, index);
        Assert.Equal(["SH:FE", "Graphics", "Hooks"], _mods.ForGame("tsonic_win.exe").Select(m => m.Config.ModName));
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        Assert.Equal(["sonicheroes.utils.fixededition", "heroes.graphics", "reloaded.sharedlib.hooks"], app.EnabledMods);
        Assert.Equal(-1, _mods.Move("tsonic_win.exe", "other.mod", 0)); // not this game's
        Assert.Equal(2, _mods.Move("tsonic_win.exe", "sonicheroes.utils.fixededition", 99)); // clamped
        Assert.Equal("SH:FE", _mods.ForGame("tsonic_win.exe")[^1].Config.ModName);
    }

    [Fact]
    public async Task LowercaseModConfigIsFound()
    {
        // Act: SH:FE ships "modconfig.json"
        var ids = await _mods.InstallFromArchiveAsync(Archive("fe.7z",
            ("modconfig.json", ModConfig("sonicheroes.utils.fixededition", "SH:FE", ["tsonic_win.exe"])), ("bridge.dll", "dll")));

        // Assert
        Assert.Equal(["sonicheroes.utils.fixededition"], ids);
        Assert.True(File.Exists(Path.Combine(_layout.ModsDir, "sonicheroes.utils.fixededition", "ModConfig.json")));
        Assert.Single(_mods.ForGame("tsonic_win.exe"));
    }

    [Fact]
    public async Task ArchivesWithoutModConfigAreClassified()
    {
        // Act
        using var dsound = await _mods.OpenArchiveAsync(Archive("dsound.7z", ("dsound.ini", "x"), ("dsound.dll", "x")));
        using var wrapped = await _mods.OpenArchiveAsync(Archive("wrapped.zip", ("IndirectSound/dsound.dll", "x")));
        using var addon = await _mods.OpenArchiveAsync(Archive("gui.zip",
            ("00b_addon/Redirector/dvdroot/adv_save.one", "b"), ("00a_main/Redirector/dvdroot/adv_save.one", "a"), ("readme.txt", "hi")));
        using var junk = await _mods.OpenArchiveAsync(Archive("junk.zip", ("readme.txt", "hi")));

        // Assert
        Assert.Equal(ArchiveKind.GameFiles, dsound.Kind);
        Assert.Equal(["dsound.dll", "dsound.ini"], dsound.GameFiles);
        Assert.Equal(ArchiveKind.GameFiles, wrapped.Kind);
        Assert.Equal(["dsound.dll"], wrapped.GameFiles);
        Assert.Equal(ArchiveKind.AddonFiles, addon.Kind);
        Assert.Equal(["00a_main", "00b_addon"], addon.Parts.Select(p => p.Name));
        Assert.Null(junk.Kind);
    }

    [Fact]
    public async Task ZipInsideAZipWithVariantFoldersOffersEachVariant()
    {
        // Arrange
        var path = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(path, ZipFixture.Dsoal());

        // Act
        using var dsoal = await _mods.OpenArchiveAsync(path);

        // Assert: four sets beside the docs, parent folder's first; helper scripts and readmes stay behind
        Assert.Equal(ArchiveKind.GameFiles, dsoal.Kind);
        Assert.Equal(["DSOAL/Win32", "DSOAL/Win64", "DSOAL+HRTF/Win32", "DSOAL+HRTF/Win64"], dsoal.Variants.Select(v => v.Name));
        Assert.Equal([PeArchitecture.X86, PeArchitecture.X64, PeArchitecture.X86, PeArchitecture.X64], dsoal.Variants.Select(v => v.Architecture));
        Assert.Equal("DSOAL/Win32", dsoal.Variant!.Name);
        Assert.Equal(["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"], dsoal.GameFiles);
        Assert.Equal("DSOAL.zip", dsoal.FileName);
    }

    [Fact]
    public async Task AddonPartsMergeIntoTheSuggestedModInOrder()
    {
        // Arrange: a mod with Redirector files, and a pack with two parts that both replace one file
        await _mods.InstallFromArchiveAsync(Archive("wr.zip",
            ("ModConfig.json", ModConfig("sonicheroes.guis.widescreenrevamp", "Widescreen Revamp", ["tsonic_win.exe"])),
            ("Redirector/dvdroot/advertise/adv_save.one", "original"),
            ("Redirector/dvdroot/advertise/adv_help.one", "original")));
        await InstallStandardSet();
        using var pack = await _mods.OpenArchiveAsync(Archive("gui4x.zip",
            ("00a_main/Redirector/dvdroot/advertise/ADV_SAVE.ONE", "4x"),
            ("00a_main/Redirector/dvdroot/advertise/adv_new.one", "new"),
            ("00b_addon/Redirector/dvdroot/advertise/adv_save.one", "addon"),
            ("00b_addon/_Use this if you want.txt", "readme"),
            ("Redirector/dvdroot/advertise/adv_help.one", "bare")));
        var mods = _mods.ForGame("tsonic_win.exe");

        // Act
        var target = _mods.SuggestAddonTarget(pack.Parts[0], mods);
        var copied = _mods.InstallAddon(pack.Parts.Select(p => (p, target!)));

        // Assert
        Assert.Equal("sonicheroes.guis.widescreenrevamp", target);
        Assert.Equal(4, copied); // the readme is skipped
        var advertise = Path.Combine(_layout.ModsDir, "sonicheroes.guis.widescreenrevamp", "Redirector", "dvdroot", "advertise");
        Assert.Equal("addon", File.ReadAllText(Path.Combine(advertise, "adv_save.one"))); // later part wins, existing spelling kept
        Assert.False(File.Exists(Path.Combine(advertise, "ADV_SAVE.ONE")) && !OperatingSystem.IsMacOS());
        Assert.Equal("new", File.ReadAllText(Path.Combine(advertise, "adv_new.one")));
        Assert.Equal("bare", File.ReadAllText(Path.Combine(advertise, "adv_help.one"))); // a part named like the mod's own folder goes into it
        Assert.False(File.Exists(Path.Combine(_layout.ModsDir, "sonicheroes.guis.widescreenrevamp", "_Use this if you want.txt")));
    }

    [Fact]
    public async Task AddonsSurviveAModUpdateAndCanBeRemoved()
    {
        // Arrange: Widescreen Revamp 1.0 and a 4x pack applied over it
        string Wr(string version, string save) => Archive($"wr-{version}.zip",
            ("ModConfig.json", ModConfig("sonicheroes.guis.widescreenrevamp", "Widescreen Revamp", ["tsonic_win.exe"])),
            ("Redirector/dvdroot/advertise/adv_save.one", save),
            ("Redirector/dvdroot/advertise/adv_help.one", "help " + version));
        await _mods.InstallFromArchiveAsync(Wr("1.0", "save 1.0"));
        using var pack = await _mods.OpenArchiveAsync(Archive("gui4x.zip",
            ("00a_main/Redirector/dvdroot/advertise/adv_save.one", "4x"),
            ("00a_main/Redirector/dvdroot/advertise/adv_new.one", "new"),
            ("00b_sonic/Redirector/dvdroot/advertise/adv_save.one", "sonic")));
        _mods.InstallAddon(pack.Parts.Select(p => (p, "sonicheroes.guis.widescreenrevamp")), "gui4x.zip",
            p => p.Name == "00a_main" ? "4x GUI textures (main)" : null);
        var advertise = Path.Combine(_layout.ModsDir, "sonicheroes.guis.widescreenrevamp", "Redirector", "dvdroot", "advertise");
        string Read(string name) => File.ReadAllText(Path.Combine(advertise, name));

        // Act 1: the mod is updated (its folder is replaced)
        await _mods.InstallFromArchiveAsync(Wr("2.0", "save 2.0"));

        // Assert 1: add-ons back on top of the new version, in order
        Assert.Equal(("sonic", "new", "help 2.0"), (Read("adv_save.one"), Read("adv_new.one"), Read("adv_help.one")));
        Assert.Equal(["4x GUI textures (main)", "00b_sonic"], _mods.Addons.List("sonicheroes.guis.widescreenrevamp").Select(a => a.Label));

        // Act 2: remove the add-ons
        _mods.RemoveAddons("sonicheroes.guis.widescreenrevamp");

        // Assert 2: the 2.0 files are back and the add-on's own file is gone
        Assert.Equal("save 2.0", Read("adv_save.one"));
        Assert.False(File.Exists(Path.Combine(advertise, "adv_new.one")));
        Assert.Empty(_mods.Addons.List("sonicheroes.guis.widescreenrevamp"));

        // Act 3: apply again, then uninstall the mod
        _mods.InstallAddon([(pack.Parts[0], "sonicheroes.guis.widescreenrevamp")], "gui4x.zip");
        _mods.Uninstall("sonicheroes.guis.widescreenrevamp");
        await _mods.InstallFromArchiveAsync(Wr("3.0", "save 3.0"));

        // Assert 3: uninstalling forgot them, so a fresh install is plain
        Assert.Equal("save 3.0", Read("adv_save.one"));
        Assert.Empty(_mods.Addons.List("sonicheroes.guis.widescreenrevamp"));
    }

    [Fact]
    public async Task ApplyingTheSameFolderAgainReplacesIt()
    {
        // Arrange
        await _mods.InstallFromArchiveAsync(Archive("wr.zip",
            ("ModConfig.json", ModConfig("wr", "WR", ["tsonic_win.exe"])), ("a.one", "original")));
        using var v1 = await _mods.OpenArchiveAsync(Archive("p1.zip", ("00a_main/a.one", "v1")));
        using var v2 = await _mods.OpenArchiveAsync(Archive("p2.zip", ("00a_main/a.one", "v2")));

        // Act
        _mods.InstallAddon([(v1.Parts[0], "wr")]);
        _mods.InstallAddon([(v2.Parts[0], "wr")]);
        _mods.RemoveAddons("wr");

        // Assert: one entry while applied; the original (not v1) restored after
        Assert.Equal("original", File.ReadAllText(Path.Combine(_layout.ModsDir, "wr", "a.one")));
    }
}
