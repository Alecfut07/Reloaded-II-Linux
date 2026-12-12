using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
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
