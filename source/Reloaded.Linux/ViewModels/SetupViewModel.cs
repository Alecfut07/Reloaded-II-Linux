using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

public enum StepState { Pending, Running, Waiting, Done, Failed }

public sealed partial class StepItem(string title) : ObservableObject
{
    public string Title { get; } = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon))]
    private StepState _state;

    [ObservableProperty]
    private string? _detail;

    public string Icon => State switch
    {
        StepState.Done => "✔",
        StepState.Running => "…",
        StepState.Waiting => "▶",
        StepState.Failed => "✖",
        _ => "○",
    };
}

/// <summary>Runs (or resumes) setup with a visible step list. Starts as soon as it's shown.</summary>
public sealed partial class SetupViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly SetupPlan? _plan;
    private readonly string? _tool;
    private GameRecord? _record;
    private CancellationTokenSource? _cts;

    public SetupViewModel(AppServices services, INavigator nav, SetupPlan plan, string tool)
        : this(services, nav, null, plan, tool) { }

    public SetupViewModel(AppServices services, INavigator nav, GameRecord resume)
        : this(services, nav, resume, null, null) { }

    private SetupViewModel(AppServices services, INavigator nav, GameRecord? record, SetupPlan? plan, string? tool)
    {
        _services = services;
        _nav = nav;
        _record = record;
        _plan = plan;
        _tool = tool;
        Title = $"Setting up {record?.Name ?? plan!.Name}";
        AddToSteam = new StepItem("Add to Steam");
        FirstLaunch = new StepItem("First launch (creates the game's Proton folder)");
        Install = new StepItem("Install .NET and the Reloaded loader");
        Enable = new StepItem("Switch on mod loading");
        Steps = [AddToSteam, FirstLaunch, Install, Enable];
    }

    public string Title { get; }
    public ObservableCollection<StepItem> Steps { get; }
    public StepItem AddToSteam { get; }
    public StepItem FirstLaunch { get; }
    public StepItem Install { get; }
    public StepItem Enable { get; }

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayOnceCommand))]
    private bool _waitingForFirstLaunch;

    [ObservableProperty]
    private bool _finished;

    /// <summary>Runs the remaining stages. Called by the view when shown; safe to call again to retry.</summary>
    [RelayCommand]
    public async Task RunAsync()
    {
        var setup = _services.Setup;
        if (setup == null)
        {
            Error = "Steam wasn't found.";
            return;
        }

        Error = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        StepItem current = AddToSteam;
        try
        {
            MarkDone(_record?.Stage);

            if (_record == null)
            {
                current = AddToSteam;
                AddToSteam.State = StepState.Running;
                _record = await setup.AddToSteamAsync(_plan!, _tool!, token);
                AddToSteam.State = StepState.Done;
            }

            current = FirstLaunch;
            if (_record.Stage < SetupStage.PrefixReady)
            {
                FirstLaunch.State = StepState.Waiting;
                FirstLaunch.Detail = "Press \"Play once\", wait for the game's title screen, then quit the game.";
                WaitingForFirstLaunch = true;
                _record = await setup.WaitForPrefixAsync(_record, TimeSpan.FromSeconds(2), token);
                WaitingForFirstLaunch = false;
            }
            FirstLaunch.State = StepState.Done;
            FirstLaunch.Detail = null;

            current = Install;
            if (_record.Stage < SetupStage.LoaderInstalled)
            {
                Install.State = StepState.Running;
                var progress = new Progress<(string Step, double Progress)>(p => Install.Detail = $"{p.Step}: {p.Progress:P0}");
                _record = await setup.InstallLoaderAsync(_record, _services.Http, _services.LoaderRelease, progress: progress, token: token);
                Install.Detail = null;
            }
            Install.State = StepState.Done;

            current = Enable;
            if (_record.Stage < SetupStage.Enabled)
            {
                Enable.State = StepState.Running;
                _record = await setup.EnableAsync(_record, token);
            }
            Enable.State = StepState.Done;
            Finished = true;
        }
        catch (OperationCanceledException)
        {
            current.State = StepState.Pending;
            WaitingForFirstLaunch = false;
        }
        catch (Exception e)
        {
            current.State = StepState.Failed;
            WaitingForFirstLaunch = false;
            Error = e.Message;
        }
    }

    private void MarkDone(SetupStage? stage)
    {
        if (stage == null)
            return;
        AddToSteam.State = StepState.Done;
        if (stage >= SetupStage.PrefixReady) FirstLaunch.State = StepState.Done;
        if (stage >= SetupStage.LoaderInstalled) Install.State = StepState.Done;
        if (stage >= SetupStage.Enabled) Enable.State = StepState.Done;
    }

    [RelayCommand(CanExecute = nameof(WaitingForFirstLaunch))]
    private void PlayOnce()
    {
        if (_record != null)
            _services.Play(_record);
    }

    [RelayCommand]
    private void OpenGame()
    {
        if (_record != null)
            _nav.Navigate(new GamePageViewModel(_services, _nav, _record));
    }

    /// <summary>Leaves setup; progress is saved and resumes from the home screen.</summary>
    [RelayCommand]
    private void Leave()
    {
        _cts?.Cancel();
        _nav.GoHome();
    }

    public bool GoBack()
    {
        Leave();
        return true;
    }
}
