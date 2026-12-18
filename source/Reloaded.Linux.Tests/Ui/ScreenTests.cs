using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Services;
using Reloaded.Linux.Tests.Install;
using Reloaded.Linux.Tests.Steam;
using Reloaded.Linux.ViewModels;
using Reloaded.Linux.Views;

namespace Reloaded.Linux.Tests.Ui;

/// <summary>
/// Renders each screen at the Steam Deck's 1280x800 with synthetic data and checks view-model behaviour.
/// Set RL_SCREENSHOTS to a folder to save the frames as PNGs.
/// </summary>
public sealed class ScreenTests : IDisposable
{
    private const uint Account = 12345;
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-ui-").FullName;
    private readonly AppServices _services;
    private readonly List<string> _opened = [];
    private readonly GameRecord _heroes;

    public ScreenTests()
    {
        var steamRoot = Path.Combine(_tmp, "Steam");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps", "common", "Proton - Experimental"));
        Directory.CreateDirectory(Path.Combine(steamRoot, "userdata", Account.ToString(), "config"));
        File.WriteAllText(Path.Combine(steamRoot, "config", "loginusers.vdf").CreateParent(),
            $"\"users\" {{ \"{76561197960265728UL + Account}\" {{ \"PersonaName\" \"Deck\" \"MostRecent\" \"1\" }} }}");

        var layout = new HostLayout(Path.Combine(_tmp, "data"));
        _services = new AppServices
        {
            Layout = layout,
            Steam = new SteamInstall(steamRoot, () => false),
            SteamControl = new NoSteam(),
            Profiles = new ProfileStore(),
            Registry = GameRegistry.Load(layout.DataRoot),
            Mods = new ModManager(layout),
            Http = new FakeHttp().Client(),
            FilePicker = new NoPicker(),
            OpenUrl = _opened.Add,
        };

        _heroes = new GameRecord
        {
            AppId = "tsonic_win.exe", Name = "Sonic Heroes", ExePath = "/home/deck/Games/Sonic Heroes/Tsonic_win.exe",
            SteamAppId = 0x8123_4567, Account = Account, Architecture = PeArchitecture.X86, Proxy = "dsound",
            Stage = SetupStage.Enabled,
        };
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private sealed class Nav : INavigator
    {
        public ViewModelBase? Page { get; private set; }
        public int HomeCount { get; private set; }
        public void Navigate(ViewModelBase page) => Page = page;
        public void GoHome() => HomeCount++;
    }

    private sealed class NoSteam : ISteamControl
    {
        public bool IsRunning() => false;
        public Task<bool> CloseAsync(CancellationToken token) => Task.FromResult(false);
        public void Start() { }
    }

    private sealed class NoPicker : IFilePicker
    {
        public Task<string?> PickAsync(string title, IReadOnlyList<(string Name, string[] Patterns)> filters) => Task.FromResult<string?>(null);
    }

    /// <summary>Shows <paramref name="page"/> in the real main window at 1280x800 and returns the window.</summary>
    private static Window Show(ViewModelBase page, string screenshotName)
    {
        var main = new MainViewModel(new AppServices
        {
            Layout = new HostLayout("/nonexistent"), Steam = null, SteamControl = new NoSteam(), Profiles = new ProfileStore(),
            Registry = GameRegistry.Load(Path.Combine(Path.GetTempPath(), "rl-ui-unused-" + Guid.NewGuid().ToString("N"))),
            Mods = new ModManager(new HostLayout("/nonexistent")), Http = new HttpClient(), FilePicker = new NoPicker(),
        });
        main.Navigate(page);
        var window = new MainWindow { DataContext = main, Width = 1280, Height = 800 };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var dir = Environment.GetEnvironmentVariable("RL_SCREENSHOTS");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, screenshotName + ".png"));
        }
        return window;
    }

    private async Task InstallMods()
    {
        string Config(string id, string name, string author, string[] deps) => $$"""
            { "ModId": "{{id}}", "ModName": "{{name}}", "ModAuthor": "{{author}}", "ModVersion": "1.2.0",
              "SupportedAppId": ["tsonic_win.exe"], "ModDependencies": [{{string.Join(",", deps.Select(d => $"\"{d}\""))}}] }
            """;
        foreach (var (id, name, author, deps) in new[]
                 {
                     ("heroes.graphics", "Graphics Essentials", "Sewer56", new[] { "heroes.utils.lib" }),
                     ("heroes.utils.lib", "Heroes Utilities", "Sewer56", Array.Empty<string>()),
                     ("heroes.controller", "Controller Hook", "Sewer56", Array.Empty<string>()),
                 })
        {
            var zip = Path.Combine(_tmp, id + ".zip");
            File.WriteAllBytes(zip, ZipFixture.Make(("ModConfig.json", Config(id, name, author, deps))));
            await _services.Mods.InstallFromArchiveAsync(zip);
        }
    }

    [AvaloniaFact]
    public void HomeShowsGamesAndOpensEnabledOnes()
    {
        // Arrange
        _services.Registry.Upsert(_heroes);
        _services.Registry.Upsert(_heroes with { AppId = "other.exe", Name = "Another Game", SteamAppId = 0x8000_0002, Stage = SetupStage.ShortcutAdded });
        var nav = new Nav();
        var vm = new GamesViewModel(_services, nav);

        // Act
        Show(vm, "1-home");
        vm.OpenCommand.Execute(vm.Games[0]);
        var opened = nav.Page;
        vm.OpenCommand.Execute(vm.Games[1]);

        // Assert
        Assert.Equal(["Mods ready", "Waiting for the first launch"], vm.Games.Select(g => g.Status));
        Assert.IsType<GamePageViewModel>(opened);
        Assert.IsType<SetupViewModel>(nav.Page); // unfinished setup resumes
    }

    [AvaloniaFact]
    public async Task HomeOffersToAddThisAppToSteamOnce()
    {
        // Arrange
        var vm = new GamesViewModel(_services, new Nav());
        Show(vm, "1b-home-add-to-steam");

        // Act
        await vm.AddToSteamCommand.ExecuteAsync(null);

        // Assert
        Assert.False(vm.CanAddToSteam);
        Assert.Contains("Non-Steam", vm.Message);
        Assert.Equal(_services.ManagerShortcut.ExeField, Assert.Single(_services.Steam!.ListShortcuts(Account)).ExeField);
        Assert.False(new GamesViewModel(_services, new Nav()).CanAddToSteam); // remembered via the library itself
    }

    [AvaloniaFact]
    public void HomeWithoutSteamExplainsAndBlocksAdding()
    {
        // Arrange
        var services = new AppServices
        {
            Layout = _services.Layout, Steam = null, SteamControl = new NoSteam(), Profiles = _services.Profiles,
            Registry = _services.Registry, Mods = _services.Mods, Http = _services.Http, FilePicker = _services.FilePicker,
        };
        var vm = new GamesViewModel(services, new Nav());

        // Act
        Show(vm, "2-home-no-steam");

        // Assert
        Assert.True(vm.SteamMissing);
        Assert.False(vm.AddGameCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task AddGameShowsBlockedExe()
    {
        // Arrange: a "game exe" that isn't a PE file.
        var exe = Path.Combine(_tmp, "Games", "Broken", "game.exe").CreateParent();
        File.WriteAllText(exe, "not a program");
        var vm = new AddGameViewModel(_services, new Nav()) { ExePath = exe };

        // Act
        await vm.CheckCommand.ExecuteAsync(null);
        Show(vm, "3-add-game-error");

        // Assert
        Assert.NotNull(vm.Error);
        Assert.False(vm.SetUpCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void SetupWaitingForFirstLaunch()
    {
        // Arrange: resume a game whose shortcut exists but whose prefix doesn't yet.
        var record = _heroes with { Stage = SetupStage.ShortcutAdded };
        var vm = new SetupViewModel(_services, new Nav(), record);

        // Act
        Show(vm, "4-setup-first-launch");
        vm.PlayOnceCommand.Execute(null);

        // Assert
        Assert.True(vm.WaitingForFirstLaunch);
        Assert.Equal(StepState.Done, vm.AddToSteam.State);
        Assert.Equal(StepState.Waiting, vm.FirstLaunch.State);
        Assert.Equal($"steam://rungameid/{Shortcuts.RunGameId(record.SteamAppId)}", Assert.Single(_opened));
        vm.LeaveCommand.Execute(null); // stop waiting
    }

    [AvaloniaFact]
    public async Task GamePageTogglesModsWithDependencies()
    {
        // Arrange
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        await InstallMods();
        var vm = new GamePageViewModel(_services, new Nav(), _heroes);

        // Act
        vm.Mods.First(m => m.Id == "heroes.graphics").Enabled = true;
        Show(vm, "5-game-mods");

        // Assert
        Assert.Equal(["heroes.graphics", "heroes.utils.lib"], vm.Mods.Where(m => m.Enabled).Select(m => m.Id).Order());
        Assert.Contains("1 mod(s) it needs", vm.Status);
        vm.PlayCommand.Execute(null);
        Assert.Single(_opened);
    }

    [AvaloniaFact]
    public void RemoveNeedsTwoPresses()
    {
        // Arrange
        var vm = new GamePageViewModel(_services, new Nav(), _heroes with { Adopted = true });

        // Act
        vm.RemoveCommand.Execute(null);
        Show(vm, "6-game-remove-confirm");

        // Assert
        Assert.True(vm.ConfirmRemove);
        Assert.Equal("Press again to remove", vm.RemoveLabel);
        Assert.Contains("saves stay", vm.Status);
    }

    private string ModZip(string id, string name, string? modDll = null, string configFileName = "ModConfig.json")
    {
        var dll = modDll == null ? "" : $", \"ModDll\": {System.Text.Json.JsonSerializer.Serialize(modDll)}";
        var zip = Path.Combine(_tmp, id + ".zip");
        File.WriteAllBytes(zip, ZipFixture.Make((configFileName,
            $$"""{ "ModId": "{{id}}", "ModName": "{{name}}", "ModAuthor": "Someone", "ModVersion": "2.0", "SupportedAppId": ["tsonic_win.exe"]{{dll}} }""")));
        return zip;
    }

    [AvaloniaFact]
    public async Task LoadOrderFollowsTheProfileAndArrowsKeepControllerFocus()
    {
        // Arrange: SH:FE (lowercase modconfig.json, "load first") installed after two other mods
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        await InstallMods();
        var vm = new GamePageViewModel(_services, new Nav(), _heroes);
        await vm.InstallArchiveAsync(ModZip("sonicheroes.utils.noexit", "No Exit Prompt"));
        await vm.InstallArchiveAsync(ModZip("sonicheroes.utils.fixededition", "SH:FE", configFileName: "modconfig.json"));

        // Act
        vm.Mods.First(m => m.Name == "No Exit Prompt").Enabled = true;
        vm.Mods.First(m => m.Name == "SH:FE").Enabled = true;
        var window = Show(vm, "7-game-load-order");

        // Assert: FE moved to the top on install; the mod it includes is flagged
        Assert.Equal("SH:FE", vm.Mods[0].Name);
        Assert.Equal(1, vm.Mods[0].Position);
        Assert.Contains("Already included in SH Fixed Edition", vm.Mods.First(m => m.Name == "No Exit Prompt").Note);
        Assert.Null(vm.Mods[0].Note);

        // Act 2: with the controller, press ▼ on the first row
        var fe = vm.Mods[0];
        var down = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MoveDown" && b.DataContext == fe);
        down.Focus(Avalonia.Input.NavigationMethod.Directional);
        ((MainWindow)window).HandleGamepad(Reloaded.Linux.Input.GamepadAction.Activate);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // Assert 2: it moved, the file agrees, and focus followed the row
        Assert.Equal(2, fe.Position);
        Assert.Equal("sonicheroes.utils.fixededition", AppConfigWriter.Read(_services.Layout, "tsonic_win.exe")!.SortedMods[1]);
        var focused = window.FocusManager!.GetFocusedElement() as Button;
        Assert.Equal(("MoveDown", (object)fe), (focused?.Name, focused?.DataContext));
        Assert.Null(fe.Note); // only a switched-off mod is above it, so it still loads first

        // Act 3: switch that mod on
        vm.Mods[0].Enabled = true;

        // Assert 3: now FE asks to go back up
        Assert.Contains("top of the list", fe.Note);
    }

    [AvaloniaFact]
    public async Task ModSettingsOpenEditAndSave()
    {
        // Arrange: a mod whose DLL declares settings (the fixture types in this test assembly)
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        await _services.Mods.InstallFromArchiveAsync(ModZip("test.settings", "Settings Mod", typeof(Mods.SettingsFixture.Config).Assembly.Location));
        var nav = new Nav();
        var page = new GamePageViewModel(_services, nav, _heroes);
        var row = Assert.Single(page.Mods);
        Assert.True(row.HasSettings);

        // Act
        row.SettingsCommand.Execute(null);
        var vm = Assert.IsType<ModSettingsViewModel>(nav.Page);
        Assert.False(vm.SaveCommand.CanExecute(null));
        vm.Items.First(i => i.Setting.Key == "DemoMode").ToggleValue = false;
        vm.Items.First(i => i.Setting.Key == "HUDStyle").NextChoiceCommand.Execute(null);
        vm.Items.First(i => i.Setting.Key == "Width").NumberValue = 1280;
        Show(vm, "8-mod-settings");
        vm.SaveCommand.Execute(null);

        // Assert
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(
            Path.Combine(_services.Layout.ModUserConfigDir, "test.settings", "Graphics.json")))!;
        Assert.False(saved["DemoMode"]!.GetValue<bool>());
        Assert.Equal(1, saved["HUDStyle"]!.GetValue<int>());
        Assert.Equal(1280, saved["Width"]!.GetValue<int>());
        Assert.Null(saved["Volume"]); // never known, never written
        Assert.Contains("Saved", vm.Status);
        Assert.Equal("Volume", vm.Items.First(i => i.Setting.Key == "Volume").Label);
        Assert.Equal(1.3333334m, vm.Items.First(i => i.Setting.Key == "AspectRatioLimit").NumberValue); // declared default shown
    }

    [AvaloniaFact]
    public async Task GameFolderArchiveOpensItsOwnPage()
    {
        // Arrange
        var nav = new Nav();
        var vm = new GamePageViewModel(_services, nav, _heroes);
        var zip = Path.Combine(_tmp, "dsound.7z");
        File.WriteAllBytes(zip, ZipFixture.Make(("dsound.dll", "x"), ("dsound.ini", "y")));

        // Act
        await vm.InstallArchiveAsync(zip);

        // Assert
        var page = Assert.IsType<ArchiveInstallViewModel>(nav.Page);
        Assert.True(page.IsGameFiles);
        Assert.Contains("dsound.dll is also the name Reloaded's loader uses", page.GameFilesNote);
        Show(page, "9-archive-game-files");
        page.Dispose();
    }

    [AvaloniaFact]
    public async Task DsoalOffersOnlyThe32BitVersionsForHeroes()
    {
        // Arrange
        var nav = new Nav();
        var vm = new GamePageViewModel(_services, nav, _heroes);
        var zip = Path.Combine(_tmp, "DSOAL.zip");
        File.WriteAllBytes(zip, ZipFixture.Dsoal());

        // Act
        await vm.InstallArchiveAsync(zip);
        var page = Assert.IsType<ArchiveInstallViewModel>(nav.Page);
        var first = page.VariantName;
        var firstFiles = page.GameFilesText;
        page.NextVariantCommand.Execute(null);

        // Assert
        Assert.True(page.HasVariantChoice);
        Assert.Equal(["DSOAL/Win32", "DSOAL+HRTF/Win32"], page.Variants.Select(v => v.Name));
        Assert.Equal("Speakers  (DSOAL/Win32)", first);
        Assert.DoesNotContain("replaced", firstFiles);
        Assert.Equal("Headphones (HRTF)  (DSOAL+HRTF/Win32)", page.VariantName);
        Assert.Contains("alsoft.ini  (replaced: Reloaded-II Linux's OpenAL settings", page.GameFilesText);
        Assert.Contains("works with Sonic Heroes under Proton", page.GameFilesWarning);
        Show(page, "9-archive-dsoal");
        page.Dispose();
    }

    [AvaloniaFact]
    public async Task GamePageSwitchesDsoalBetweenHeadphonesAndSpeakers()
    {
        // Arrange: DSOAL for headphones in the game folder, both variants kept by the app
        var gameDir = Path.Combine(_tmp, "Games", "Sonic Heroes");
        string[] files = ["alsoft.ini", "dsoal-aldrv.dll", "dsound.dll"];
        foreach (var file in files)
            File.WriteAllText(Path.Combine(gameDir, file).CreateParent(), file == "alsoft.ini" ? "stereo-encoding = hrtf" : "dll");
        var store = Path.Combine(_services.Layout.DataRoot, "GameFiles", _heroes.SteamAppId.ToString(), "abc");
        foreach (var file in files)
            File.WriteAllText(Path.Combine(store, "0", file).CreateParent(), file == "alsoft.ini" ? "# all commented" : "dll");
        var record = _heroes with
        {
            ExePath = Path.Combine(gameDir, "Tsonic_win.exe"), Proxy = "winmm",
            GameFiles = [.. files], DllOverrides = ["dsoal-aldrv", "dsound"],
            GameFileSets = [new GameFileSet
            {
                Id = "abc", Archive = "DSOAL.zip", Variant = "DSOAL+HRTF/Win32", Variants = ["DSOAL/Win32", "DSOAL+HRTF/Win32"],
                Files = [.. files], Dlls = ["dsoal-aldrv", "dsound"],
            }],
        };
        _services.Registry.Upsert(record);
        var vm = new GamePageViewModel(_services, new Nav(), record);
        var row = Assert.Single(vm.VariantSwitches);
        Assert.Equal("DSOAL sound output", row.Title);
        Assert.Equal(["Speakers", "✓ Headphones (HRTF)"], row.Options.Select(o => o.Text));
        Show(vm, "10-game-dsoal-switch");

        // Act
        await row.Options[0].SelectCommand.ExecuteAsync(null);

        // Assert
        Assert.Null(vm.Error);
        Assert.Equal(["✓ Speakers", "Headphones (HRTF)"], row.Options.Select(o => o.Text));
        Assert.Equal("# all commented", File.ReadAllText(Path.Combine(gameDir, "alsoft.ini")));
        Assert.Equal("DSOAL/Win32", _services.Registry.Find(record.SteamAppId)!.GameFileSets.Single().Variant);
        Assert.Contains("Speakers", vm.Status);
    }

    [AvaloniaFact]
    public async Task FourXGuiFollowsItsAuthorsInstructions()
    {
        // Arrange: Widescreen Revamp installed (Character Overhaul isn't), then the 4x GUI zip
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        var wr = Path.Combine(_tmp, "wr.zip");
        File.WriteAllBytes(wr, ZipFixture.Make(
            ("ModConfig.json", """{ "ModId": "sonicheroes.guis.widescreenrevamp", "ModName": "SH Essentials: Widescreen Revamp", "SupportedAppId": ["tsonic_win.exe"] }"""),
            ("Redirector/dvdroot/advertise/adv_save.one", "original")));
        await _services.Mods.InstallFromArchiveAsync(wr);
        var pack = Path.Combine(_tmp, "sonicheroesgui4xgui-2-01.zip");
        File.WriteAllBytes(pack, ZipFixture.Make(
            ("00a_widescreen_revamp_main/Redirector/dvdroot/advertise/adv_save.one", "4x"),
            ("00b_widescreen_revamp_addon_sonic/Redirector/dvdroot/advertise/adv_save.one", "sonic"),
            ("00b_widescreen_revamp_addon_sonic/_Use this mod if you want to undo addon_emblem.txt", ""),
            ("00c_widescreen_revamp_addon_emblem/Redirector/dvdroot/advertise/adv_save.one", "emblem"),
            ("01_definitive_character_visual_overhaul_support/Redirector/dvdroot/playmodel/so.txd", "dcvo")));
        var nav = new Nav();
        var vm = new GamePageViewModel(_services, nav, _heroes);

        // Act
        await vm.InstallArchiveAsync(pack);
        var page = Assert.IsType<ArchiveInstallViewModel>(nav.Page);

        // Assert: recognised; main on, add-ons off, DCVO part unavailable
        Assert.Equal("Sonic Heroes 4x GUI", page.Title);
        Assert.Equal([true, false, false, false], page.Parts.Select(p => p.Include));
        Assert.Equal([true, true, true, false], page.Parts.Select(p => p.IsAvailable));
        Assert.Equal("Install Definitive Character Visual Overhaul first to use this.", page.Parts[3].Hint);
        Assert.Equal("Definitive Character Visual Overhaul", page.Parts[3].TargetName);

        // Act 2: choose the emblem, then the Sonic icons instead (alternatives)
        page.Parts[2].Include = true;
        page.Parts[1].Include = true;
        Show(page, "10-archive-addon");

        // Assert 2
        Assert.Equal([true, true, false, false], page.Parts.Select(p => p.Include));

        // Act 3
        await page.InstallCommand.ExecuteAsync(null);

        // Assert 3: main then the Sonic add-on, into Widescreen Revamp's folder
        Assert.Equal("sonic", File.ReadAllText(Path.Combine(_services.Layout.ModsDir, "sonicheroes.guis.widescreenrevamp",
            "Redirector", "dvdroot", "advertise", "adv_save.one")));
        var back = Assert.IsType<GamePageViewModel>(nav.Page);
        Assert.Contains("Copied 2 file(s)", back.Status);
        var wrRow = back.Mods.Single(m => m.Id == "sonicheroes.guis.widescreenrevamp");
        Assert.Equal("Add-ons: 4x GUI textures (main), Add-on: Sonic's silhouette icons (optional)", wrRow.Addons);
        Show(back, "11-game-addons");

        // Act 4: remove them from the mod row
        wrRow.RemoveAddonsCommand.Execute(null);

        // Assert 4
        Assert.Equal("original", File.ReadAllText(Path.Combine(_services.Layout.ModsDir, "sonicheroes.guis.widescreenrevamp",
            "Redirector", "dvdroot", "advertise", "adv_save.one")));
        Assert.False(back.Mods.Single(m => m.Id == "sonicheroes.guis.widescreenrevamp").HasAddons);
    }

    [AvaloniaFact]
    public async Task InstallingAModDownloadsWhatItNeeds()
    {
        // Arrange
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        var resolver = new Mods.FakeResolver(new() { ["reloaded.sharedlib.hooks"] = new("reloaded.sharedlib.hooks") });
        var services = new AppServices
        {
            Layout = _services.Layout, Steam = _services.Steam, SteamControl = _services.SteamControl, Profiles = _services.Profiles,
            Registry = _services.Registry, Mods = _services.Mods, Http = _services.Http, FilePicker = _services.FilePicker,
            Dependencies = new DependencyDownloader(_services.Mods, _services.Layout.ModsDir, resolver, fallback: null),
        };
        var zip = Path.Combine(_tmp, "ge.zip");
        File.WriteAllBytes(zip, ZipFixture.Make(("ModConfig.json",
            """{ "ModId": "sonicheroes.essentials.graphics", "ModName": "SH Essentials: Graphics", "SupportedAppId": ["tsonic_win.exe"], "ModDependencies": ["reloaded.sharedlib.hooks", "not.anywhere"] }""")));
        var vm = new GamePageViewModel(services, new Nav(), _heroes);

        // Act
        await vm.InstallArchiveAsync(zip);

        // Assert
        Assert.Contains("Also downloaded 1 mod(s) it needs", vm.Status);
        Assert.Contains("not.anywhere (needed by SH Essentials: Graphics) wasn't found online", vm.Error);
        Assert.Equal("Needs mods that aren't installed: not.anywhere", vm.Mods.Single(m => m.Id == "sonicheroes.essentials.graphics").Note);
        Assert.True(vm.CanDownloadMissing);
    }

    [AvaloniaFact]
    public async Task AddonArchiveSuggestsTheModItBelongsTo()
    {
        // Arrange: Widescreen Revamp installed, then a pack of folders for it
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        var wr = Path.Combine(_tmp, "wr.zip");
        File.WriteAllBytes(wr, ZipFixture.Make(
            ("ModConfig.json", """{ "ModId": "sonicheroes.guis.widescreenrevamp", "ModName": "SH Essentials: Widescreen Revamp", "SupportedAppId": ["tsonic_win.exe"] }"""),
            ("Redirector/dvdroot/advertise/adv_save.one", "original")));
        await _services.Mods.InstallFromArchiveAsync(wr);
        await InstallMods();
        var pack = Path.Combine(_tmp, "gui4x.zip");
        File.WriteAllBytes(pack, ZipFixture.Make(
            ("00a_widescreen_revamp_main/Redirector/dvdroot/advertise/adv_save.one", "4x"),
            ("00b_widescreen_revamp_addon_sonic/Redirector/dvdroot/advertise/adv_save.one", "sonic"),
            ("00b_widescreen_revamp_addon_sonic/_Use this mod if you want to undo addon_emblem.txt", "")));
        var nav = new Nav();
        var vm = new GamePageViewModel(_services, nav, _heroes);

        // Act
        await vm.InstallArchiveAsync(pack);
        var page = Assert.IsType<ArchiveInstallViewModel>(nav.Page);
        Show(page, "10-archive-addon");
        await page.InstallCommand.ExecuteAsync(null);

        // Assert: only the first (main) folder was on by default
        Assert.Equal([true, false], page.Parts.Select(p => p.Include));
        Assert.All(page.Parts, p => Assert.Equal("SH Essentials: Widescreen Revamp", p.TargetName));
        Assert.Equal("Use this mod if you want to undo addon_emblem", page.Parts[1].Readme);
        Assert.Equal("4x", File.ReadAllText(Path.Combine(_services.Layout.ModsDir, "sonicheroes.guis.widescreenrevamp",
            "Redirector", "dvdroot", "advertise", "adv_save.one")));
        var back = Assert.IsType<GamePageViewModel>(nav.Page);
        Assert.Contains("Copied 1 file(s)", back.Status);
    }

    [AvaloniaFact]
    public async Task LibrariesAreListedWithWhyAndControllerMappingIsAdded()
    {
        // Arrange: SH:FE needs the redirector (a library), CriFs V2 is for other games, and Custom Mapping
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        string Zip(string name, string json)
        {
            var path = Path.Combine(_tmp, name + ".zip");
            File.WriteAllBytes(path, ZipFixture.Make(("ModConfig.json", json)));
            return path;
        }
        await _services.Mods.InstallFromArchiveAsync(Zip("fe",
            """{ "ModId": "sonicheroes.utils.fixededition", "ModName": "SH:FE", "SupportedAppId": ["tsonic_win.exe"], "ModDependencies": ["reloaded.universal.redirector"] }"""));
        var custom = Path.Combine(_services.Layout.ModUserConfigDir, "sonicheroes.controller.hook.custom");
        Directory.CreateDirectory(custom);
        File.WriteAllText(Path.Combine(custom, "Controller2.json"), "the user's own");
        var nav = new Nav();
        var vm = new GamePageViewModel(_services, nav, _heroes);

        // Act
        await vm.InstallArchiveAsync(Zip("redirector",
            """{ "ModId": "reloaded.universal.redirector", "ModName": "Reloaded File Redirector", "IsLibrary": true, "SupportedAppId": [] }"""));
        var redirectorStatus = vm.Status;
        await vm.InstallArchiveAsync(Zip("crifs",
            """{ "ModId": "crifs.v2.hook", "ModName": "CRI FileSystem V2 Hook", "SupportedAppId": ["p4g.exe", "p5r.exe"] }"""));
        await vm.InstallArchiveAsync(Zip("custom",
            """{ "ModId": "sonicheroes.controller.hook.custom", "ModName": "Custom Mapping for Heroes Controller Hook", "SupportedAppId": ["tsonic_win.exe"] }"""));
        var customStatus = vm.Status;
        Show(vm, "12-game-libraries");

        // Assert: both visible under libraries, with the reason; no "switch it on" for them
        Assert.Contains("under Libraries and other mods", redirectorStatus);
        Assert.DoesNotContain("Switch it on", redirectorStatus);
        Assert.Equal("Loads automatically when these are on: SH:FE.", vm.Libraries.Single(l => l.Id == "reloaded.universal.redirector").Reason);
        Assert.StartsWith("Made for other games (p4g.exe, p5r.exe)", vm.Libraries.Single(l => l.Id == "crifs.v2.hook").Reason);
        vm.Libraries.Single(l => l.Id == "crifs.v2.hook").UninstallCommand.Execute(null);
        Assert.DoesNotContain(vm.Libraries, l => l.Id == "crifs.v2.hook");

        // Assert: default Steam Deck mapping written for players 1, 3, 4; the user's own player 2 kept
        Assert.Contains("Steam Deck controller mapping", customStatus);
        var player1 = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(custom, "Controller1.json")))!;
        Assert.Equal("XInput 0", player1["Mappings"]!["0"]!["Mappings"]!["0"]!["ControllerId"]!.GetValue<string>()); // Jump
        Assert.Equal(12, player1["Mappings"]!["0"]!["Mappings"]!["0"]!["Index"]!.GetValue<int>()); // A
        Assert.Equal(1, player1["Mappings"]!["12"]!["MappingType"]!.GetValue<int>()); // left stick X is an axis
        Assert.Equal("the user's own", File.ReadAllText(Path.Combine(custom, "Controller2.json")));
        Assert.Contains("XInput 3", File.ReadAllText(Path.Combine(custom, "Controller4.json")));
    }

    [AvaloniaFact]
    public async Task PlayRestsAfterAPress()
    {
        // Arrange
        var previous = GamePageViewModel.PlayCooldown;
        GamePageViewModel.PlayCooldown = TimeSpan.FromMilliseconds(50);
        try
        {
            var vm = new GamePageViewModel(_services, new Nav(), _heroes);

            // Act
            var play = vm.PlayCommand.ExecuteAsync(null);

            // Assert
            Assert.False(vm.PlayCommand.CanExecute(null));
            Assert.Equal("Starting…", vm.PlayLabel);
            Assert.Single(_opened);
            await play;
            Assert.True(vm.PlayCommand.CanExecute(null));
        }
        finally
        {
            GamePageViewModel.PlayCooldown = previous;
        }
    }
}
