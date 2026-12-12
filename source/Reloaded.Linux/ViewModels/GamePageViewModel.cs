using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A mod row with an on/off switch.</summary>
public sealed partial class ModItem : ObservableObject
{
    private readonly GamePageViewModel _owner;
    private bool _loading = true;

    public ModItem(GamePageViewModel owner, InstalledMod mod)
    {
        _owner = owner;
        Id = mod.Config.ModId;
        Name = mod.Config.ModName;
        Details = $"{mod.Config.ModVersion} · {mod.Config.ModAuthor}";
        Description = mod.Config.ModDescription;
        Enabled = mod.Enabled;
        _loading = false;
    }

    public string Id { get; }
    public string Name { get; }
    public string Details { get; }
    public string Description { get; }

    [ObservableProperty]
    private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading)
            _owner.Toggle(this, value);
    }

    /// <summary>Shows a state change made elsewhere (e.g. a dependency switched on) without acting on it.</summary>
    internal void ShowEnabled(bool value)
    {
        _loading = true;
        Enabled = value;
        _loading = false;
    }

    [RelayCommand]
    private void Uninstall() => _owner.Uninstall(this);
}

/// <summary>One game: its mods, Play, Repair and removal.</summary>
public sealed partial class GamePageViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private GameRecord _record;

    public GamePageViewModel(AppServices services, INavigator nav, GameRecord record)
    {
        _services = services;
        _nav = nav;
        _record = record;
        Reload();
    }

    public string Name => _record.Name;
    public ObservableCollection<ModItem> Mods { get; } = [];
    public bool HasMods => Mods.Count > 0;

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveLabel))]
    private bool _confirmRemove;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallFromFileCommand), nameof(RepairCommand), nameof(RemoveCommand), nameof(PlayCommand))]
    private bool _busy;

    public string RemoveLabel => ConfirmRemove ? "Press again to remove" : "Remove game";

    private void Reload()
    {
        Mods.Clear();
        foreach (var mod in _services.Mods.ForGame(_record.AppId))
            Mods.Add(new ModItem(this, mod));
        OnPropertyChanged(nameof(HasMods));
    }

    internal void Toggle(ModItem mod, bool enabled)
    {
        Error = null;
        try
        {
            if (!enabled)
            {
                _services.Mods.Disable(_record.AppId, mod.Id);
                Status = $"{mod.Name} switched off.";
                return;
            }
            var result = _services.Mods.Enable(_record.AppId, mod.Id);
            Status = result.Enabled.Count > 1 ? $"{mod.Name} switched on, with {result.Enabled.Count - 1} mod(s) it needs." : $"{mod.Name} switched on.";
            if (result.MissingDependencies.Count > 0)
                Error = $"{mod.Name} also needs: {string.Join(", ", result.MissingDependencies)}. Install them, or it may not load.";
            // Update rows in place: rebuilding the list would destroy the focused switch under the controller.
            foreach (var item in Mods.Where(m => result.Enabled.Contains(m.Id, StringComparer.OrdinalIgnoreCase)))
                item.ShowEnabled(true);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Error = e.Message;
        }
    }

    internal void Uninstall(ModItem mod)
    {
        var dependents = _services.Mods.Dependents(mod.Id);
        if (dependents.Count > 0)
        {
            Error = $"{mod.Name} is needed by: {string.Join(", ", dependents)}. Uninstall those first.";
            return;
        }
        _services.Mods.Uninstall(mod.Id);
        Status = $"{mod.Name} uninstalled.";
        Reload();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void Play() => _services.Play(_record);

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task InstallFromFile()
    {
        var path = await _services.FilePicker.PickAsync("Choose a mod archive", [("Mod archives", ["*.zip", "*.7z", "*.rar"])]);
        if (path == null)
            return;
        Error = null;
        Busy = true;
        try
        {
            var ids = await _services.Mods.InstallFromArchiveAsync(path);
            Status = $"Installed {string.Join(", ", ids)}. Switch it on below.";
            Reload();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or SharpCompress.Common.ArchiveException)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Re-runs the loader install and launch options (fixes a deleted DLL, a changed shortcut, …).</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Repair()
    {
        var setup = _services.Setup;
        if (setup == null)
            return;
        Error = null;
        Busy = true;
        try
        {
            _record = await setup.InstallLoaderAsync(_record, _services.Http, _services.LoaderRelease);
            _record = await setup.EnableAsync(_record);
            Status = "Repaired.";
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Two presses, no dialog (dialogs are awkward with a controller and under gamescope).</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Remove()
    {
        if (!ConfirmRemove)
        {
            ConfirmRemove = true;
            Status = _record.Adopted
                ? "Removing turns mod loading off. The Steam shortcut, its Proton folder and your saves stay."
                : "Removing backs up your saves, then deletes the Steam shortcut and its Proton folder. Your mods stay installed.";
            return;
        }

        var setup = _services.Setup;
        if (setup == null)
            return;
        Busy = true;
        try
        {
            await setup.RemoveGameAsync(_record);
            _nav.GoHome();
        }
        catch (Exception e)
        {
            Error = e.Message;
            ConfirmRemove = false;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private void Back() => _nav.GoHome();

    public bool GoBack()
    {
        if (ConfirmRemove)
        {
            ConfirmRemove = false; // B cancels a pending remove first
            Status = null;
            return true;
        }
        Back();
        return true;
    }

    private bool NotBusy() => !Busy;
}
