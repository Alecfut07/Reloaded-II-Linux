using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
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
}
