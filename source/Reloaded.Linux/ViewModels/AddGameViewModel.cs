using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A conflicting file with a fix button.</summary>
public sealed partial class ConflictItem(FoundConflict conflict, GameSetup setup) : ObservableObject
{
    public string Text => $"{Path.GetFileName(conflict.FullPath)}: {conflict.Conflict.Warning}";

    [ObservableProperty]
    private bool _fixed;

    public string FixLabel => conflict.Conflict.Action == Reloaded.Linux.Core.Profiles.ConflictAction.Disable ? "Disable it" : "Move it aside";

    [RelayCommand(CanExecute = nameof(CanFix))]
    private void Fix()
    {
        setup.FixConflict(conflict);
        Fixed = true;
        FixCommand.NotifyCanExecuteChanged();
    }

    private bool CanFix() => !Fixed;
}

/// <summary>Pick a game exe, check it, and confirm setup.</summary>
public sealed partial class AddGameViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _services;
    private readonly INavigator _nav;

    public AddGameViewModel(AppServices services, INavigator nav)
    {
        _services = services;
        _nav = nav;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private string _exePath = "";

    [ObservableProperty]
    private string _gameName = "";

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
    [NotifyCanExecuteChangedFor(nameof(SetUpCommand))]
    private SetupPlan? _plan;

    [ObservableProperty]
    private string? _selectedTool;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(SetUpCommand))]
    private bool _busy;

    public bool HasPlan => Plan != null;

    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<ConflictItem> Conflicts { get; } = [];
    public ObservableCollection<string> Tools { get; } = [];

    public string Summary => Plan == null ? "" : string.Join("\n", new[]
    {
        $"{(Plan.Identity.Pe.Architecture == PeArchitecture.X64 ? "64-bit" : "32-bit")} game, mods load through {Plan.ProxyCandidates[0]}.dll.",
        Plan.AdoptAppId != null
            ? "Uses the Steam shortcut that's already there (its Proton choice and saves are kept)."
            : "Adds a non-Steam shortcut to your Steam library.",
        $"Steam account: {(Plan.Account.Name.Length > 0 ? Plan.Account.Name : Plan.Account.Id.ToString())}.",
        "Steam will close and restart while its library is changed.",
    });

    [RelayCommand]
    private async Task Browse()
    {
        var path = await _services.FilePicker.PickAsync("Choose the game's .exe", [("Windows programs", ["*.exe", "*.EXE"])]);
        if (path == null)
            return;
        ExePath = path;
        await Check();
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task Check()
    {
        Error = null;
        Plan = null;
        Warnings.Clear();
        Conflicts.Clear();
        Tools.Clear();
        var setup = _services.Setup;
        if (setup == null)
        {
            Error = "Steam wasn't found.";
            return;
        }

        Busy = true;
        try
        {
            if (!File.Exists(ExePath))
                throw new SetupBlockedException("That file doesn't exist.");
            var identity = await ExeIdentifier.IdentifyAsync(ExePath, await _services.GetIndexAsync());
            if (string.IsNullOrWhiteSpace(GameName))
                GameName = identity.IndexMatches.FirstOrDefault()?.AppName ?? Path.GetFileNameWithoutExtension(ExePath);

            var plan = setup.Prepare(identity, GameName.Trim());
            foreach (var warning in plan.Warnings)
                Warnings.Add(warning);
            foreach (var conflict in plan.Conflicts)
                Conflicts.Add(new ConflictItem(conflict, setup));
            foreach (var tool in plan.CompatToolChoices)
                Tools.Add(tool);
            SelectedTool = Tools.FirstOrDefault();
            Plan = plan;
            OnPropertyChanged(nameof(Summary));
        }
        catch (InvalidDataException)
        {
            Error = "That file isn't a Windows program. Choose the game's .exe file.";
        }
        catch (Exception e) when (e is SetupBlockedException or AccountChoiceException or IOException)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private bool CanCheck() => !Busy && ExePath.Length > 0;

    [RelayCommand(CanExecute = nameof(CanSetUp))]
    private void SetUp() => _nav.Navigate(new SetupViewModel(_services, _nav, Plan!, SelectedTool ?? Tools.First()));

    private bool CanSetUp() => !Busy && Plan != null;

    [RelayCommand]
    private void Cancel() => _nav.GoHome();

    public bool GoBack()
    {
        Cancel();
        return true;
    }
}
