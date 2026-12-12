using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A game on the home screen.</summary>
public sealed record GameItem(GameRecord Record)
{
    public string Name => Record.Name;

    public string Status => Record.Stage switch
    {
        SetupStage.Enabled => "Mods ready",
        SetupStage.LoaderInstalled => "Loader installed, mods not switched on yet",
        SetupStage.PrefixReady => "Setup not finished",
        _ => "Waiting for the first launch",
    };
}

/// <summary>Home: the games this app manages.</summary>
public sealed partial class GamesViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly INavigator _nav;

    public GamesViewModel(AppServices services, INavigator nav)
    {
        _services = services;
        _nav = nav;
        Games = new ObservableCollection<GameItem>(services.Registry.Games.Select(g => new GameItem(g)));
        RefreshManagerEntry();
    }

    /// <summary>Offer "Add to Steam" when the library has no entry for this app yet.</summary>
    [ObservableProperty]
    private bool _canAddToSteam;

    [ObservableProperty]
    private string? _message;

    private void RefreshManagerEntry()
    {
        try
        {
            var steam = _services.Steam;
            CanAddToSteam = steam != null &&
                            !ManagerEntry.IsPresent(steam, steam.ChooseAccount().Id, _services.ManagerShortcut);
        }
        catch (Exception e) when (e is AccountChoiceException or IOException or FormatException)
        {
            CanAddToSteam = false; // decided on the Add game screen, where the account can be chosen
        }
    }

    /// <summary>Adds the "Reloaded-II Linux" entry to the Steam library, for opening this app in Game Mode.</summary>
    [RelayCommand]
    private async Task AddToSteam()
    {
        var steam = _services.Steam;
        if (steam == null)
            return;
        try
        {
            await ManagerEntry.AddAsync(steam, _services.SteamControl, steam.ChooseAccount().Id, _services.ManagerShortcut);
            Message = "Added \"Reloaded-II Linux\" to your Steam library. In Game Mode, find it under Non-Steam.";
            CanAddToSteam = false;
        }
        catch (Exception e) when (e is AccountChoiceException or IOException or FormatException or TimeoutException or AppIdTakenException)
        {
            Message = e.Message;
        }
    }

    public ObservableCollection<GameItem> Games { get; }

    public bool HasGames => Games.Count > 0;

    public bool SteamMissing => _services.Steam == null;

    public string SteamMessage => "Steam wasn't found in your home folder. Install Steam and sign in once, then reopen this app.";

    [RelayCommand(CanExecute = nameof(CanAddGame))]
    private void AddGame() => _nav.Navigate(new AddGameViewModel(_services, _nav));

    private bool CanAddGame() => !SteamMissing;

    [RelayCommand]
    private void Open(GameItem game)
    {
        if (game.Record.Stage == SetupStage.Enabled)
            _nav.Navigate(new GamePageViewModel(_services, _nav, game.Record));
        else
            _nav.Navigate(new SetupViewModel(_services, _nav, game.Record)); // resume
    }
}
