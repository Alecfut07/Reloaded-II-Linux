using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;
using Reloaded.Linux.Tests.Install;
using Reloaded.Linux.Tests.Steam;
using Reloaded.Linux.ViewModels;
using Reloaded.Linux.Views;

namespace Reloaded.Linux.Tests.Ui;

/// <summary>Drives the real main window with controller actions (no SDL; the same entry point SDL calls).</summary>
public sealed class GamepadNavigationTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-pad-").FullName;
    private readonly AppServices _services;
    private readonly List<string> _opened = [];
    private readonly GameRecord _heroes;

    public GamepadNavigationTests()
    {
        var steamRoot = Path.Combine(_tmp, "Steam");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        var layout = new HostLayout(Path.Combine(_tmp, "data"));
        _services = new AppServices
        {
            Layout = layout, Steam = new SteamInstall(steamRoot, () => false), SteamControl = new NoSteam(),
            Profiles = new ProfileStore(), Registry = GameRegistry.Load(layout.DataRoot), Mods = new ModManager(layout),
            Http = new HttpClient(), FilePicker = new NoPicker(), OpenUrl = _opened.Add,
        };
        _heroes = new GameRecord
        {
            AppId = "tsonic_win.exe", Name = "Sonic Heroes", ExePath = "/g/Tsonic_win.exe", SteamAppId = 0x8000_0001,
            Account = 1, Architecture = PeArchitecture.X86, Proxy = "dsound", Stage = SetupStage.Enabled,
        };
        _services.Registry.Upsert(_heroes);
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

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

    private (MainWindow Window, MainViewModel Vm) Open()
    {
        var vm = new MainViewModel(_services);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    private static void Press(MainWindow window, GamepadAction action)
    {
        window.HandleGamepad(action);
        Dispatcher.UIThread.RunJobs();
    }

    private static object? Focused(MainWindow window) => window.FocusManager?.GetFocusedElement();

    private async Task InstallMod(string id, string name)
    {
        var zip = Path.Combine(_tmp, id + ".zip");
        File.WriteAllBytes(zip, ZipFixture.Make(("ModConfig.json",
            $$"""{ "ModId": "{{id}}", "ModName": "{{name}}", "SupportedAppId": ["tsonic_win.exe"] }""")));
        await _services.Mods.InstallFromArchiveAsync(zip);
    }

    [AvaloniaFact]
    public void FirstPressFocusesThenDownMovesAndAOpensAGame()
    {
        // Arrange
        var (window, vm) = Open();

        // Act: nothing focused yet, so the first direction just lands on the first control.
        Press(window, GamepadAction.Down);
        var first = Focused(window) as Button;
        Press(window, GamepadAction.Down);
        var second = (Focused(window) as Button)?.DataContext; // read before A replaces the page
        Press(window, GamepadAction.Activate);

        // Assert
        Assert.Equal("Add game", first?.Content);
        Assert.IsType<GameItem>(second);
        Assert.IsType<GamePageViewModel>(vm.Current);
    }

    [AvaloniaFact]
    public async Task APressFlipsAModSwitchAndBGoesHome()
    {
        // Arrange
        AppConfigWriter.Write(_services.Layout, "tsonic_win.exe", "Sonic Heroes", _heroes.ExePath, null);
        await InstallMod("heroes.graphics", "Graphics Essentials");
        var (window, vm) = Open();
        vm.Navigate(new GamePageViewModel(_services, vm, _heroes));
        Dispatcher.UIThread.RunJobs();
        var page = (GamePageViewModel)vm.Current;

        // Act: walk down to the switch, press A.
        for (var x = 0; x < 6 && Focused(window) is not ToggleSwitch; x++)
            Press(window, GamepadAction.Down);
        Press(window, GamepadAction.Activate);

        // Assert: still on the same switch afterwards, so the user doesn't lose their place.
        Assert.IsType<ToggleSwitch>(Focused(window));
        Assert.True(Assert.Single(page.Mods).Enabled);
        Press(window, GamepadAction.Activate);
        Assert.False(page.Mods[0].Enabled);
        Press(window, GamepadAction.Activate);
        Assert.Equal(["heroes.graphics"], AppConfigWriter.Read(_services.Layout, "tsonic_win.exe")!.EnabledMods);

        Press(window, GamepadAction.Back);
        Assert.IsType<GamesViewModel>(vm.Current);
        Assert.False(vm.GoBack()); // nowhere further back from home
    }

    [AvaloniaFact]
    public void BCancelsAPendingRemoveBeforeLeaving()
    {
        // Arrange
        var (window, vm) = Open();
        var page = new GamePageViewModel(_services, vm, _heroes);
        vm.Navigate(page);
        page.RemoveCommand.Execute(null);

        // Act
        Press(window, GamepadAction.Back);

        // Assert
        Assert.False(page.ConfirmRemove);
        Assert.Same(page, vm.Current);
    }

    [AvaloniaFact]
    public void NewPageGetsFocusOnItsFirstControl()
    {
        // Arrange
        var (window, vm) = Open();

        // Act
        vm.Navigate(new GamePageViewModel(_services, vm, _heroes));
        Dispatcher.UIThread.RunJobs();

        // Assert
        Assert.Equal("‹ Games", (Focused(window) as Button)?.Content);
    }

    [AvaloniaFact]
    public void ControllerIsIgnoredWhileAnotherWindowIsInFront()
    {
        // Arrange: our window active, focus on Play (as after pressing it)
        var (window, vm) = Open();
        var page = new GamePageViewModel(_services, vm, _heroes);
        vm.Navigate(page);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.AcceptsGamepad); // never activated yet (some compositors never say): input works
        window.NoteActivation(true);

        // Act: the game's window comes to the front; B is pressed in the game
        window.NoteActivation(false);
        Press(window, GamepadAction.Back);

        // Assert: our page didn't react
        Assert.False(window.AcceptsGamepad);
        Assert.Same(page, vm.Current);

        // Act 2: back to our window
        window.NoteActivation(true);
        Press(window, GamepadAction.Back);

        // Assert 2
        Assert.IsType<GamesViewModel>(vm.Current);
    }
}
