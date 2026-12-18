using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Tests.Install;
using Reloaded.Linux.Tests.Steam;

namespace Reloaded.Linux.Tests.Setup;

/// <summary>Whole setup sequence against a synthetic Steam folder, game folder and a fake Steam client.</summary>
public sealed class GameSetupTests : IDisposable
{
    private const uint Account = 12345;
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-setup-").FullName;
    private readonly FakeSteamControl _control = new();
    private readonly string _steamRoot;
    private readonly string _gameDir;
    private readonly string _exe;
    private readonly HostLayout _layout;

    public GameSetupTests()
    {
        _steamRoot = Path.Combine(_tmp, "Steam");
        Directory.CreateDirectory(Path.Combine(_steamRoot, "steamapps", "common", "Proton - Experimental"));
        Directory.CreateDirectory(Path.Combine(_steamRoot, "userdata", Account.ToString(), "config"));
        File.WriteAllText(Path.Combine(_steamRoot, "config", "loginusers.vdf").CreateParent(),
            $"\"users\" {{ \"{76561197960265728UL + Account}\" {{ \"PersonaName\" \"Deck\" \"MostRecent\" \"1\" }} }}");

        _gameDir = Path.Combine(_tmp, "Games", "Sonic Heroes");
        Directory.CreateDirectory(Path.Combine(_gameDir, "dvdroot"));
        _exe = Path.Combine(_gameDir, "Tsonic_win.EXE"); // a pressing's spelling
        File.WriteAllText(_exe, "placeholder");

        _layout = new HostLayout(Path.Combine(_tmp, "data"));
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private SteamInstall Steam => new(_steamRoot, _control.IsRunning);

    private GameSetup NewSetup(out GameRegistry registry)
    {
        registry = GameRegistry.Load(_layout.DataRoot);
        return new GameSetup(Steam, _control, _layout, new ProfileStore(), registry);
    }

    private ExeIdentity Heroes(params string[] sections) => new(
        _exe, ExeIdentifier.DefaultAppId(_exe), "33A911467398D820",
        new PeInfo(PeArchitecture.X86, sections.Length > 0 ? sections : [".text", ".rdata", ".data"],
            ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"]),
        ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"],
        [new Reloaded.Mod.Loader.Community.Config.IndexAppEntry { AppName = "Sonic Heroes" }], HashMatches: true);

    private void MakePrefix(uint appId) =>
        File.WriteAllText(Path.Combine(Steam.PrefixDir(appId), "pfx", "system.reg").CreateParent(), "");

    [Fact]
    public async Task FullSequenceForANewHeroesInstall()
    {
        // Arrange
        var setup = NewSetup(out var registry);
        _control.Running = true;
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var http = new FakeHttp().Serve(loader.Url, release);

        // Act 1: plan and add to Steam
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, plan.CompatToolChoices[0]);

        // Assert 1
        Assert.Null(plan.AdoptAppId);
        Assert.Equal("winmm", record.Proxy); // not dsound: that corrupts Heroes' sound effects under Proton
        Assert.Equal(SetupStage.ShortcutAdded, record.Stage);
        var shortcut = Assert.Single(Steam.ListShortcuts(Account));
        Assert.Equal($"\"{_exe}\"", shortcut.ExeField);
        Assert.Equal("", shortcut.LaunchOptions); // empty until mods are enabled
        var ini = Path.Combine(Steam.AppDataDir(record.SteamAppId), "Sega", "SONICHEROES", "sonic_h.ini");
        Assert.Contains("\r\nLanguage 1\r\n", File.ReadAllText(ini)); // before the first launch
        Assert.Equal(1, _control.Closes);
        Assert.Equal(1, _control.Starts); // was running, so restarted

        // Act 2: the user presses Play once; Proton builds the prefix
        var waiting = setup.WaitForPrefixAsync(record, TimeSpan.FromMilliseconds(5), CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        MakePrefix(record.SteamAppId);
        record = await waiting;

        // Act 3: loader (with .NET already in the prefix, so no download)
        var pfx = Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx");
        FakeDotNet(pfx);
        record = await setup.InstallLoaderAsync(record, http.Client(), loader);

        // Assert 3
        Assert.Equal(SetupStage.LoaderInstalled, record.Stage);
        Assert.Equal("asi32", File.ReadAllText(Path.Combine(_gameDir, "winmm.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, AsiDeployer.BootstrapperAsiName)));
        Assert.True(File.Exists(LoaderConfigWriter.PathIn(Steam.AppDataDir(record.SteamAppId))));
        var app = AppConfigWriter.Read(_layout, "tsonic_win.exe")!;
        Assert.Equal(WinePath.FromHost(_exe), app.AppLocation);
        Assert.DoesNotContain(http.Requests, r => r.Contains("release-metadata")); // .NET was already there

        // Act 4: enable
        record = await setup.EnableAsync(record);

        // Assert 4
        Assert.Equal(SetupStage.Enabled, record.Stage);
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.Equal(SetupStage.Enabled, GameRegistry.Load(_layout.DataRoot).Find(record.SteamAppId)!.Stage); // persisted
        Assert.Equal(2, _control.Starts); // restarted after each Steam write
        Assert.True(_control.Running);
    }

    [Fact]
    public async Task GameFolderDllWithTheLoadersNameMovesTheLoaderAndIsUndoable()
    {
        // Arrange: a fully set-up Heroes (loader as dsound.dll), and IndirectSound (dsound.dll + dsound.ini).
        var setup = NewSetup(out var registry);
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var http = new FakeHttp().Serve(loader.Url, release);
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, plan.CompatToolChoices[0]);
        MakePrefix(record.SteamAppId);
        FakeDotNet(Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx"));
        record = await setup.InstallLoaderAsync(record, http.Client(), loader);
        record = setup.MoveLoader(record, "dsound"); // as set up before Heroes avoided dsound
        record = await setup.EnableAsync(record);
        File.WriteAllText(Path.Combine(_gameDir, "dsound.ini"), "the user's own ini");
        var zip = Path.Combine(_tmp, "dsound.7z");
        File.WriteAllBytes(zip, ZipFixture.Make(("dsound.dll", "indirectsound"), ("dsound.ini", "hardwareBufferCount = 128")));
        using var archive = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(zip);

        // Act
        record = await setup.InstallGameFilesAsync(record, archive, ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"]);

        // Assert: loader moved to winmm, wrapper in place, both overridden
        Assert.Equal(Core.Mods.ArchiveKind.GameFiles, archive.Kind);
        Assert.Equal("winmm", record.Proxy);
        Assert.Equal("asi32", File.ReadAllText(Path.Combine(_gameDir, "winmm.dll")));
        Assert.Equal("indirectsound", File.ReadAllText(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b;dsound=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.Equal(["dsound.dll", "dsound.ini"], registry.Find(record.SteamAppId)!.GameFiles);

        // Act 2: remove them again
        record = await setup.RemoveGameFilesAsync(record);

        // Assert 2: wrapper gone, the user's ini back, loader stays on winmm
        Assert.False(File.Exists(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Equal("the user's own ini", File.ReadAllText(Path.Combine(_gameDir, "dsound.ini")));
        Assert.Equal("asi32", File.ReadAllText(Path.Combine(_gameDir, "winmm.dll")));
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
    }

    [Fact]
    public async Task DsoalHrtfGetsHeroesOwnOpenAlSettings()
    {
        // Arrange: Heroes set up (loader as winmm.dll), and DSOAL's +HRTF Win32 variant chosen
        var setup = NewSetup(out var registry);
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var http = new FakeHttp().Serve(loader.Url, release);
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, plan.CompatToolChoices[0]);
        MakePrefix(record.SteamAppId);
        FakeDotNet(Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx"));
        record = await setup.InstallLoaderAsync(record, http.Client(), loader);
        record = await setup.EnableAsync(record);
        var zip = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(zip, ZipFixture.Dsoal());
        using var archive = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(zip);
        archive.Variant = archive.Variants.Single(v => v.Name == "DSOAL+HRTF/Win32");

        // Act
        record = await setup.InstallGameFilesAsync(record, archive, ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"]);

        // Assert: the 32-bit DLLs, the profile's alsoft.ini instead of DSOAL's, loader untouched
        Assert.Equal("winmm", record.Proxy);
        Assert.Equal(0x014C, BitConverter.ToUInt16(File.ReadAllBytes(Path.Combine(_gameDir, "dsound.dll")), 0x44));
        Assert.True(File.Exists(Path.Combine(_gameDir, "dsoal-aldrv.dll")));
        Assert.Contains("frequency = 48000", File.ReadAllText(Path.Combine(_gameDir, "alsoft.ini")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "log.cmd")));
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b;dsoal-aldrv=n,b;dsound=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.Equal(["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"], registry.Find(record.SteamAppId)!.GameFiles);
    }

    /// <summary>Heroes set up with mods enabled, the loader as winmm.dll.</summary>
    private async Task<GameRecord> EnabledHeroesAsync(GameSetup setup)
    {
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var http = new FakeHttp().Serve(loader.Url, release);
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, plan.CompatToolChoices[0]);
        MakePrefix(record.SteamAppId);
        FakeDotNet(Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx"));
        record = await setup.InstallLoaderAsync(record, http.Client(), loader);
        return await setup.EnableAsync(record);
    }

    private static readonly string[] HeroesImports = ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"];

    [Fact]
    public async Task DsoalSwitchesBetweenSpeakersAndHeadphonesWithoutTheArchive()
    {
        // Arrange: DSOAL installed for headphones, its archive gone
        var setup = NewSetup(out var registry);
        var record = await EnabledHeroesAsync(setup);
        var zip = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(zip, ZipFixture.Dsoal());
        using (var archive = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(zip))
        {
            archive.Variant = archive.Variants.Single(v => v.Name == "DSOAL+HRTF/Win32");
            record = await setup.InstallGameFilesAsync(record, archive, HeroesImports);
        }
        var set = Assert.Single(record.GameFileSets);
        Assert.Equal(["DSOAL/Win32", "DSOAL+HRTF/Win32"], set.Variants); // only the 32-bit ones fit Heroes
        var options = Steam.ListShortcuts(Account)[0].LaunchOptions;
        var closes = _control.Closes;

        // Act: speakers
        record = await setup.SwitchGameFileVariantAsync(record, set.Id, "DSOAL/Win32");

        // Assert: DSOAL's own alsoft.ini, same DLLs, so the launch options stay and Steam isn't restarted
        Assert.Equal("# all commented", File.ReadAllText(Path.Combine(_gameDir, "alsoft.ini")));
        Assert.Equal("DSOAL/Win32", registry.Find(record.SteamAppId)!.GameFileSets.Single().Variant);
        Assert.Equal(options, Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.Equal(closes, _control.Closes);
        Assert.False(File.Exists(Path.Combine(_gameDir, "alsoft.ini.rl-partial")));

        // Act 2: back to headphones
        record = await setup.SwitchGameFileVariantAsync(record, set.Id, "DSOAL+HRTF/Win32");

        // Assert 2: Heroes' own HRTF settings again
        Assert.Contains("stereo-encoding = hrtf", File.ReadAllText(Path.Combine(_gameDir, "alsoft.ini")));
        Assert.Equal(["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"], record.GameFiles);

        // Act 3: remove
        record = await setup.RemoveGameFilesAsync(record);

        // Assert 3: nothing left, in the game folder or the app's copy
        Assert.False(File.Exists(Path.Combine(_gameDir, "alsoft.ini")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Empty(record.GameFileSets);
        Assert.False(Directory.Exists(Path.Combine(_layout.DataRoot, "GameFiles", record.SteamAppId.ToString())));
    }

    [Fact]
    public async Task DsoalAfterIndirectSoundLeavesNoneOfItsFilesBehind()
    {
        // Arrange: the user's own dsound.ini, then IndirectSound over it
        var setup = NewSetup(out var registry);
        var record = await EnabledHeroesAsync(setup);
        File.WriteAllText(Path.Combine(_gameDir, "dsound.ini"), "the user's own ini");
        var indirect = Path.Combine(_tmp, "dsound.7z");
        File.WriteAllBytes(indirect, ZipFixture.Make(("dsound.dll", "indirectsound"), ("dsound.ini", "hardwareBufferCount = 128")));
        using (var archive = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(indirect))
            record = await setup.InstallGameFilesAsync(record, archive, HeroesImports);
        var zip = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(zip, ZipFixture.Dsoal());
        using var dsoal = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(zip);
        Assert.Equal("dsound.7z", Assert.Single(GameSetup.ReplacedBy(record, dsoal.GameFiles)).Archive);

        // Act
        record = await setup.InstallGameFilesAsync(record, dsoal, HeroesImports);

        // Assert: IndirectSound's ini gone and the user's back; DSOAL alone in the record
        Assert.Equal("the user's own ini", File.ReadAllText(Path.Combine(_gameDir, "dsound.ini")));
        Assert.NotEqual("indirectsound", File.ReadAllText(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Equal("DSOAL.zip", Assert.Single(record.GameFileSets).Archive);
        Assert.Equal(["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"], record.GameFiles);
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b;dsoal-aldrv=n,b;dsound=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);

        // Act 2: remove
        await setup.RemoveGameFilesAsync(record);

        // Assert 2: DSOAL's dsound.dll gone (Heroes had none), the user's ini untouched
        Assert.False(File.Exists(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Equal("the user's own ini", File.ReadAllText(Path.Combine(_gameDir, "dsound.ini")));
    }

    [Fact]
    public async Task GameFilesRecordedBeforeSetsAreReplacedAsOneSet()
    {
        // Arrange: IndirectSound recorded the old way (no sets)
        var setup = NewSetup(out var registry);
        var record = await EnabledHeroesAsync(setup);
        File.WriteAllText(Path.Combine(_gameDir, "dsound.dll"), "indirectsound");
        File.WriteAllText(Path.Combine(_gameDir, "dsound.ini"), "hardwareBufferCount = 128");
        record = record with { GameFiles = ["dsound.dll", "dsound.ini"], DllOverrides = ["dsound"] };
        registry.Upsert(record);
        var zip = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(zip, ZipFixture.Dsoal());
        using var dsoal = await new Core.Mods.ModManager(_layout).OpenArchiveAsync(zip);

        // Act
        record = await setup.InstallGameFilesAsync(record, dsoal, HeroesImports);

        // Assert
        Assert.False(File.Exists(Path.Combine(_gameDir, "dsound.ini")));
        Assert.Equal(["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"], record.GameFiles);
        Assert.Equal(["dsoal-aldrv", "dsound"], record.DllOverrides.Order());
    }

    [Fact]
    public async Task HeroesSetUpWithTheLoaderAsDsoundIsMovedToWinmmByRepair()
    {
        // Arrange: an older setup (loader as dsound.dll, which corrupts the sound effects under Proton)
        var setup = NewSetup(out var registry);
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var http = new FakeHttp().Serve(loader.Url, release);
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, plan.CompatToolChoices[0]);
        MakePrefix(record.SteamAppId);
        FakeDotNet(Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx"));
        record = await setup.InstallLoaderAsync(record, http.Client(), loader);
        record = setup.MoveLoader(record, "dsound");
        record = await setup.EnableAsync(record);
        string[] imports = ["KERNEL32.dll", "d3d8.dll", "DSOUND.dll", "WINMM.dll"];

        // Act
        var better = setup.BetterProxy(record, imports);
        record = setup.MoveLoader(record, better!);
        record = await setup.EnableAsync(record);

        // Assert
        Assert.Equal("winmm", better);
        Assert.False(File.Exists(Path.Combine(_gameDir, "dsound.dll")));
        Assert.Equal("asi32", File.ReadAllText(Path.Combine(_gameDir, "winmm.dll")));
        Assert.Equal("WINEDLLOVERRIDES=\"winmm=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.Equal("winmm", registry.Find(record.SteamAppId)!.Proxy);
        Assert.Null(setup.BetterProxy(record, imports));
    }

    [Fact]
    public async Task AdoptsShPcInstallerShortcutAndKeepsItsIni()
    {
        // Arrange: sh-pc-installer added the shortcut and wrote its own ini.
        var existing = new Shortcut("Sonic Heroes", _exe, _gameDir);
        Steam.AddShortcut(Account, existing, "proton_experimental");
        File.WriteAllText(Path.Combine(_gameDir, ShinstallManifest.FileName),
            $$"""{ "version": 1, "files": [], "steam_shortcut": { "appid": {{existing.AppId}}, "account": {{Account}} } }""");
        var ini = Path.Combine(Steam.AppDataDir(existing.AppId), "Sega", "SONICHEROES", "sonic_h.ini");
        File.WriteAllText(ini.CreateParent(), "Language 3\r\n");
        var configBefore = File.ReadAllText(Steam.ConfigPath);
        var setup = NewSetup(out _);

        // Act
        var plan = setup.Prepare(Heroes(), "Sonic Heroes");
        var record = await setup.AddToSteamAsync(plan, "proton_9");

        // Assert
        Assert.Equal(existing.AppId, plan.AdoptAppId);
        Assert.True(record.Adopted);
        Assert.Null(record.CompatTool);
        Assert.Single(Steam.ListShortcuts(Account));
        Assert.Equal(configBefore, File.ReadAllText(Steam.ConfigPath)); // its Proton choice untouched
        Assert.Equal("Language 3\r\n", File.ReadAllText(ini));
        Assert.Equal(0, _control.Starts); // Steam wasn't running
    }

    [Fact]
    public void SafeDiscIsBlocked()
    {
        // Act & Assert
        var e = Assert.Throws<SetupBlockedException>(() => NewSetup(out _).Prepare(Heroes(".text", "stxt774", "stxt371"), "Sonic Heroes"));
        Assert.Contains("SafeDisc", e.Message);
    }

    [Fact]
    public void MissingDvdrootIsBlockedButCaseDoesNotMatter()
    {
        // Arrange
        Directory.Move(Path.Combine(_gameDir, "dvdroot"), Path.Combine(_gameDir, "DVDROOT"));

        // Act & Assert: different case is fine
        NewSetup(out _).Prepare(Heroes(), "Sonic Heroes");
        Directory.Delete(Path.Combine(_gameDir, "DVDROOT"));
        Assert.Throws<SetupBlockedException>(() => NewSetup(out _).Prepare(Heroes(), "Sonic Heroes"));
    }

    [Fact]
    public void WidescreenFixIsReportedAndCanBeDisabled()
    {
        // Arrange
        var asi = Path.Combine(_gameDir, "scripts", "SonicHeroes.WidescreenFix.asi").CreateParent();
        File.WriteAllText(asi, "plugin");
        var setup = NewSetup(out _);

        // Act
        var conflict = Assert.Single(setup.Prepare(Heroes(), "Sonic Heroes").Conflicts);
        var moved = setup.FixConflict(conflict);

        // Assert
        Assert.Equal(asi + ".disabled", moved);
        Assert.False(File.Exists(asi));
        Assert.Empty(setup.Prepare(Heroes(), "Sonic Heroes").Conflicts);
    }

    [Fact]
    public async Task InstallBeforePrefixAndEnableBeforeInstallAreRefused()
    {
        // Arrange
        var setup = NewSetup(out _);
        var record = await setup.AddToSteamAsync(setup.Prepare(Heroes(), "Sonic Heroes"), "proton_experimental");

        // Act & Assert
        await Assert.ThrowsAsync<SetupBlockedException>(() =>
            setup.InstallLoaderAsync(record, new FakeHttp().Client(), LoaderRelease.Default));
        await Assert.ThrowsAsync<SetupBlockedException>(() => setup.EnableAsync(record));
    }

    private async Task<GameRecord> EnabledGame(GameSetup setup)
    {
        var release = ZipFixture.SyntheticRelease();
        var loader = new LoaderRelease("test", "https://x.invalid/Release.zip", ZipFixture.Sha256(release));
        var record = await setup.AddToSteamAsync(setup.Prepare(Heroes(), "Sonic Heroes"), "proton_experimental");
        MakePrefix(record.SteamAppId);
        FakeDotNet(Path.Combine(Steam.PrefixDir(record.SteamAppId), "pfx"));
        record = await setup.WaitForPrefixAsync(record, TimeSpan.FromMilliseconds(1), CancellationToken.None);
        record = await setup.InstallLoaderAsync(record, new FakeHttp().Serve(loader.Url, release).Client(), loader);
        return await setup.EnableAsync(record);
    }

    [Fact]
    public async Task RemovingOurGameBacksUpSavesThenDeletesShortcutAndPrefix()
    {
        // Arrange
        var setup = NewSetup(out var registry);
        var record = await EnabledGame(setup);
        File.WriteAllText(Path.Combine(Steam.AppDataDir(record.SteamAppId), "Sega", "SONICHEROES", "SONICHEROES_00"), "save");

        // Act
        var backup = await setup.RemoveGameAsync(record);

        // Assert
        Assert.Equal("save", File.ReadAllText(Path.Combine(backup!, "Sega", "SONICHEROES", "SONICHEROES_00")));
        Assert.Empty(Steam.ListShortcuts(Account));
        Assert.False(Directory.Exists(Steam.PrefixDir(record.SteamAppId)));
        Assert.False(File.Exists(Path.Combine(_gameDir, "winmm.dll")));
        Assert.Empty(registry.Games);
        Assert.True(File.Exists(_exe)); // game files untouched
    }

    [Fact]
    public async Task RemovingAnAdoptedGameKeepsShortcutPrefixAndSaves()
    {
        // Arrange
        var existing = new Shortcut("Sonic Heroes", _exe, _gameDir);
        Steam.AddShortcut(Account, existing, "proton_experimental");
        File.WriteAllText(Path.Combine(_gameDir, ShinstallManifest.FileName),
            $$"""{ "version": 1, "steam_shortcut": { "appid": {{existing.AppId}}, "account": {{Account}} } }""");
        var setup = NewSetup(out _);
        var record = await EnabledGame(setup);
        Assert.True(record.Adopted);

        // Act
        await setup.RemoveGameAsync(record);

        // Assert
        Assert.Equal("", Assert.Single(Steam.ListShortcuts(Account)).LaunchOptions);
        Assert.True(Steam.PrefixReady(existing.AppId));
        Assert.False(File.Exists(Path.Combine(_gameDir, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(_gameDir, AsiDeployer.BootstrapperAsiName)));
    }

    [Fact]
    public async Task DisableModLoadingRestoresAPlainLaunch()
    {
        // Arrange
        var setup = NewSetup(out _);
        var record = await EnabledGame(setup);

        // Act
        record = await setup.DisableModLoadingAsync(record);

        // Assert
        Assert.Equal(SetupStage.PrefixReady, record.Stage);
        Assert.Equal("", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.False(File.Exists(Path.Combine(_gameDir, "winmm.dll")));
        Assert.True(Steam.PrefixReady(record.SteamAppId));
    }

    [Fact]
    public void RemovePrefixRefusesStoreAppIds()
    {
        // Act & Assert
        Assert.Throws<ArgumentException>(() => Steam.RemovePrefix(1245620));
    }

    [Fact]
    public void LaunchOptionsIncludeExtrasAndArguments()
    {
        // Arrange
        var record = new GameRecord
        {
            AppId = "game.exe", Name = "Game", ExePath = "/g/game.exe", SteamAppId = 1, Account = 1,
            Architecture = PeArchitecture.X64, Proxy = "version", Stage = SetupStage.LoaderInstalled,
            LaunchOptionsExtra = "PROTON_USE_WINED3D=1", AppArguments = "-windowed",
        };

        // Act & Assert
        Assert.Equal("WINEDLLOVERRIDES=\"version=n,b\" PROTON_USE_WINED3D=1 %command% -windowed", GameSetup.LaunchOptionsFor(record));
    }

    [Fact]
    public void RegistryRoundTrips()
    {
        // Arrange
        var registry = GameRegistry.Load(_layout.DataRoot);
        var record = new GameRecord
        {
            AppId = "a.exe", Name = "A", ExePath = "/a.exe", SteamAppId = 0x8000_0001, Account = 1,
            Architecture = PeArchitecture.X86, Proxy = "dsound", Stage = SetupStage.ShortcutAdded,
        };

        // Act
        registry.Upsert(record);
        registry.Upsert(record with { Stage = SetupStage.PrefixReady });

        // Assert
        var reloaded = GameRegistry.Load(_layout.DataRoot);
        Assert.Equal(SetupStage.PrefixReady, Assert.Single(reloaded.Games).Stage);
        Assert.Contains("\"PrefixReady\"", File.ReadAllText(Path.Combine(_layout.DataRoot, "state.json")));
        Assert.True(reloaded.Remove(0x8000_0001));
        Assert.Empty(GameRegistry.Load(_layout.DataRoot).Games);
    }

    private static void FakeDotNet(string pfx)
    {
        var root = DotNetRuntimeInstaller.DotNetRoot(pfx, PeArchitecture.X86);
        File.WriteAllText(Path.Combine(root, "host", "fxr", "9.0.23", "hostfxr.dll").CreateParent(), "");
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "9.0.23"));
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", "9.0.23"));
    }

    private sealed class FakeSteamControl : ISteamControl
    {
        public bool Running { get; set; }
        public int Closes { get; private set; }
        public int Starts { get; private set; }

        public bool IsRunning() => Running;

        public Task<bool> CloseAsync(CancellationToken token)
        {
            Closes++;
            var was = Running;
            Running = false;
            return Task.FromResult(was);
        }

        public void Start()
        {
            Starts++;
            Running = true;
        }
    }
}
