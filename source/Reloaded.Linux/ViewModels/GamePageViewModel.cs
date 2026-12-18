using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A mod row: on/off switch, place in the load order, settings.</summary>
public sealed partial class ModItem : ObservableObject
{
    private readonly GamePageViewModel _owner;
    private bool _loading = true;

    public ModItem(GamePageViewModel owner, InstalledMod mod, bool hasSettings, IReadOnlyList<string> addons)
    {
        Addons = addons.Count > 0 ? "Add-ons: " + string.Join(", ", addons) : null;
        _owner = owner;
        Mod = mod;
        Id = mod.Config.ModId;
        Name = mod.Config.ModName;
        Details = $"{mod.Config.ModVersion} · {mod.Config.ModAuthor}";
        Description = mod.Config.ModDescription;
        HasSettings = hasSettings;
        Enabled = mod.Enabled;
        _loading = false;
    }

    public InstalledMod Mod { get; }
    public string Id { get; }
    public string Name { get; }
    public string Details { get; }
    public string Description { get; }
    public bool HasSettings { get; }

    /// <summary>Add-ons copied into this mod (e.g. "Add-ons: 4x GUI textures (main)"), or null.</summary>
    public string? Addons { get; }
    public bool HasAddons => Addons != null;

    [ObservableProperty]
    private bool _enabled;

    /// <summary>1-based place in the load order.</summary>
    [ObservableProperty]
    private int _position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string? _note;

    public bool HasNote => Note != null;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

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
    private void MoveUp() => _owner.Move(this, -1);

    [RelayCommand]
    private void MoveDown() => _owner.Move(this, +1);

    [RelayCommand]
    private void Settings() => _owner.OpenSettings(this);

    [RelayCommand]
    private void RemoveAddons() => _owner.RemoveAddons(this);

    [RelayCommand]
    private void Uninstall() => _owner.Uninstall(this);
}

/// <summary>
/// An installed mod that isn't in this game's list: a library (switched on automatically when a mod needs it) or a
/// mod made for other games.
/// </summary>
public sealed partial class LibraryItem(GamePageViewModel owner, string id, string name, string reason)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Reason { get; } = reason;

    [RelayCommand]
    private void Uninstall() => owner.Uninstall(Id, Name);
}

/// <summary>Game files installed with several variants (DSOAL for speakers or headphones), one button per variant.</summary>
public sealed class GameFileSwitchItem(string title, IReadOnlyList<GameFileVariantOption> options)
{
    public string Title { get; } = title;
    public IReadOnlyList<GameFileVariantOption> Options { get; } = options;
}

/// <summary>One variant's button; the installed one is marked.</summary>
public sealed partial class GameFileVariantOption(GamePageViewModel owner, string setId, string variant, string label, bool isCurrent)
    : ObservableObject
{
    public string SetId { get; } = setId;
    public string Variant { get; } = variant;
    public string Label { get; } = label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    private bool _isCurrent = isCurrent;

    public string Text => IsCurrent ? "✓ " + Label : Label;

    [RelayCommand]
    private Task Select() => owner.SwitchVariantAsync(this);
}

/// <summary>One game: its mods in load order, Play, Repair and removal.</summary>
public sealed partial class GamePageViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly GameProfile? _profile;
    private GameRecord _record;

    public GamePageViewModel(AppServices services, INavigator nav, GameRecord record)
    {
        _services = services;
        _nav = nav;
        _record = services.Registry.Find(record.SteamAppId) ?? record;
        _profile = services.Profiles.Find(record.AppId);
        Reload();
        if (_modDefaultsNote != null)
            Status = TakeModDefaultsNote();
        if (ModSettings.RuntimeDirectory == null)
            Error = "Mod settings can't be shown in this build of the app (its .NET files aren't on disk). Please report this.";
    }

    public string Name => _record.Name;
    public GameRecord Record => _record;
    public ObservableCollection<ModItem> Mods { get; } = [];
    public bool HasMods => Mods.Count > 0;

    /// <summary>Installed mods not listed for this game (libraries, other games' mods).</summary>
    public ObservableCollection<LibraryItem> Libraries { get; } = [];
    public bool HasLibraries => Libraries.Count > 0;

    /// <summary>Some mod needs one that isn't installed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadMissing))]
    private bool _hasMissing;

    /// <summary>Show the "Download missing mods" button.</summary>
    public bool CanDownloadMissing => HasMissing && _services.Dependencies != null;

    /// <summary>Files we put in the game folder (e.g. dsound.dll), for display.</summary>
    public string GameFilesText => string.Join(", ", _record.GameFiles);
    public bool HasGameFiles => _record.GameFiles.Count > 0;

    /// <summary>Installed game files that come in several variants, switchable here.</summary>
    public ObservableCollection<GameFileSwitchItem> VariantSwitches { get; } = [];
    public bool HasVariantSwitches => VariantSwitches.Count > 0;

    /// <summary>Set when the loader uses a DLL name the game's profile avoids, and Repair can move it.</summary>
    public string? ProxyWarning => _services.Setup?.BetterProxy(_record) is { } better
        ? $"Reloaded's loader is installed as {_record.Proxy}.dll. {_services.Profiles.Find(_record.AppId)?.AvoidProxiesReason} " +
          $"Press Repair to move it to {better}.dll (Steam restarts)."
        : null;
    public bool HasProxyWarning => ProxyWarning != null;

    /// <summary>Raised after a row moved, so the view can keep the controller's focus on the button that moved it.</summary>
    public event Action<ModItem, int>? Moved;

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveLabel))]
    private bool _confirmRemove;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallFromFileCommand), nameof(RepairCommand), nameof(RemoveCommand), nameof(PlayCommand),
        nameof(RemoveGameFilesCommand), nameof(DownloadMissingCommand))]
    private bool _busy;

    public string RemoveLabel => ConfirmRemove ? "Press again to remove" : "Remove game";

    internal void Reload()
    {
        // Libraries left on by earlier versions, which never turned them off with the mod that needed them.
        try
        {
            _services.Mods.DisableUnusedLibraries(_record.AppId);
        }
        catch (IOException)
        {
        }
        var all = _services.Mods.All();
        WriteModDefaults(all.Select(m => m.Config.ModId));

        Mods.Clear();
        foreach (var mod in _services.Mods.ForGame(_record.AppId))
        {
            var settings = ModSettings.Read(_services.Layout, mod.Folder, mod.Config);
            if (settings != null)
                MoveMisplacedSettings(settings, mod.Config.ModName);
            Mods.Add(new ModItem(this, mod, settings != null,
                _services.Mods.Addons.List(mod.Config.ModId).Select(a => a.Label).ToList()));
        }

        Libraries.Clear();
        var listed = new HashSet<string>(Mods.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var (config, _) in all.Where(m => !listed.Contains(m.Config.ModId)).OrderBy(m => m.Config.ModName, StringComparer.CurrentCultureIgnoreCase))
            Libraries.Add(new LibraryItem(this, config.ModId, config.ModName, LibraryReason(config, all.Select(m => m.Config).ToList())));
        OnPropertyChanged(nameof(HasLibraries));
        OnPropertyChanged(nameof(HasMods));
        OnPropertyChanged(nameof(GameFilesText));
        OnPropertyChanged(nameof(HasGameFiles));
        LoadVariantSwitches();
        RefreshRows();
    }

    private void LoadVariantSwitches()
    {
        VariantSwitches.Clear();
        foreach (var set in _record.GameFileSets.Where(s => s.Id.Length > 0 && s.Variants.Count > 1))
        {
            var names = _profile?.VariantNamesFor(set.Files);
            VariantSwitches.Add(new GameFileSwitchItem(names?.Title ?? set.Archive,
                set.Variants.Select(v => new GameFileVariantOption(this, set.Id, v, names?.LabelFor(v) ?? v, v == set.Variant)).ToList()));
        }
        OnPropertyChanged(nameof(HasVariantSwitches));
    }

    /// <summary>Puts another variant of installed game files in place (e.g. DSOAL for headphones).</summary>
    internal async Task SwitchVariantAsync(GameFileVariantOption option)
    {
        var setup = _services.Setup;
        if (setup == null || Busy || option.IsCurrent)
            return;
        Error = null;
        Busy = true;
        try
        {
            _record = await setup.SwitchGameFileVariantAsync(_record, option.SetId, option.Variant);
            // Marked in place: rebuilding the buttons would lose the controller's focus.
            foreach (var other in VariantSwitches.SelectMany(s => s.Options).Where(o => o.SetId == option.SetId))
                other.IsCurrent = other.Variant == option.Variant;
            OnPropertyChanged(nameof(GameFilesText));
            Status = $"Switched to {option.Label}. It takes effect the next time the game starts.";
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException
                                     or SetupBlockedException)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Why an installed mod isn't in this game's list.</summary>
    private string LibraryReason(Reloaded.Mod.Loader.IO.Config.ModConfig config, List<Reloaded.Mod.Loader.IO.Config.ModConfig> all)
    {
        var listed = new HashSet<string>(Mods.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        // Who needs it, directly or through another library.
        var neededBy = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>([config.ModId]);
        while (queue.TryDequeue(out var id))
        {
            foreach (var dependent in all.Where(m => m.ModDependencies.Contains(id, StringComparer.OrdinalIgnoreCase) && seen.Add(m.ModId)))
            {
                if (listed.Contains(dependent.ModId))
                    neededBy.Add(dependent.ModName);
                else
                    queue.Enqueue(dependent.ModId);
            }
        }
        if (neededBy.Count > 0)
            return $"Loads automatically when these are on: {string.Join(", ", neededBy.Distinct())}.";
        if (config.SupportedAppId.Length > 0)
            return $"Made for other games ({string.Join(", ", config.SupportedAppId.Take(4))}{(config.SupportedAppId.Length > 4 ? ", …" : "")}), not this one. Not needed here.";
        return config.IsLibrary
            ? "A library none of this game's mods uses. Not needed here."
            : "Not marked for any game. Not needed here.";
    }

    /// <summary>Files mods need that only their Windows settings programs would create (e.g. a controller mapping).</summary>
    private void WriteModDefaults(IEnumerable<string> installed)
    {
        if (_profile == null)
            return;
        try
        {
            var written = DefaultFiles.WriteModFilesIfMissing(_profile, _services.Profiles, _services.Layout.ModUserConfigDir, installed);
            var described = written.Where(w => w.Description != null).ToList();
            if (described.Count > 0)
                _modDefaultsNote = $"Added a default {string.Join(", ", described.Select(d => d.Description))} ({string.Join(", ", described.Select(d => d.ModId))}).";
        }
        catch (IOException e)
        {
            Error = e.Message;
        }
    }

    private string? _modDefaultsNote;

    /// <summary>Settings saved by an older version of this app under the wrong file name go where the mod reads them.</summary>
    private void MoveMisplacedSettings(ModSettingsSchema settings, string modName)
    {
        try
        {
            if (ModSettings.MoveMisplacedValues(settings))
                _modDefaultsNote = (_modDefaultsNote == null ? "" : _modDefaultsNote + " ") +
                                   $"Moved your {modName} settings to {Path.GetFileName(settings.ConfigPath)}, the file the mod reads.";
        }
        catch (IOException e)
        {
            Error = e.Message;
        }
    }

    private string? TakeModDefaultsNote()
    {
        var note = _modDefaultsNote;
        _modDefaultsNote = null;
        return note;
    }

    /// <summary>Positions, move buttons and notes (missing dependencies, mods made redundant by another).</summary>
    private void RefreshRows()
    {
        var installed = _services.Mods.All().Select(m => m.Config.ModId).ToList();
        var enabled = Mods.Where(m => m.Enabled).ToList();
        var anyMissing = false;
        for (var x = 0; x < Mods.Count; x++)
        {
            var item = Mods[x];
            item.Position = x + 1;
            item.CanMoveUp = x > 0;
            item.CanMoveDown = x < Mods.Count - 1;

            var notes = new List<string>();
            var missing = _services.Mods.MissingDependencies(item.Mod.Config, installed);
            if (missing.Count > 0)
            {
                anyMissing = true;
                notes.Add($"Needs mods that aren't installed: {string.Join(", ", missing)}");
            }
            foreach (var rule in _profile?.ModRules ?? [])
            {
                if (item.Enabled && rule.Obsoletes.Contains(item.Name, StringComparer.OrdinalIgnoreCase)
                    && enabled.Any(m => m.Id.Equals(rule.ModId, StringComparison.OrdinalIgnoreCase)))
                    notes.Add(rule.ObsoleteNote ?? "Not needed with another mod you have on.");
                if (rule.LoadFirst && item.Enabled && item.Id.Equals(rule.ModId, StringComparison.OrdinalIgnoreCase)
                    && enabled.FirstOrDefault() != item)
                    notes.Add("This mod's author asks for it to be at the top of the list.");
            }
            item.Note = notes.Count > 0 ? string.Join("\n", notes) : null;
        }
        HasMissing = anyMissing;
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
                Error = $"{mod.Name} also needs: {string.Join(", ", result.MissingDependencies)}. Install them, or it won't load.";
            // Update rows in place: rebuilding the list would destroy the focused switch under the controller.
            foreach (var item in Mods.Where(m => result.Enabled.Contains(m.Id, StringComparer.OrdinalIgnoreCase)))
                item.ShowEnabled(true);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Error = e.Message;
        }
        finally
        {
            RefreshRows();
        }
    }

    /// <summary>Moves a mod one place up (-1) or down (+1). The top of the list loads first.</summary>
    internal void Move(ModItem mod, int delta)
    {
        var from = Mods.IndexOf(mod);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= Mods.Count)
            return;
        Error = null;
        try
        {
            _services.Mods.Move(_record.AppId, mod.Id, to);
            Mods.Move(from, to);
            RefreshRows();
            Status = $"{mod.Name} now loads {Ordinal(to + 1)}.";
            Moved?.Invoke(mod, delta);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Error = e.Message;
        }
    }

    private static string Ordinal(int n) => n switch
    {
        1 => "first",
        _ when n % 100 is 11 or 12 or 13 => $"{n}th",
        _ => (n % 10) switch { 1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th" },
    };

    internal void OpenSettings(ModItem mod)
    {
        var schema = ModSettings.Read(_services.Layout, mod.Mod.Folder, mod.Mod.Config);
        if (schema == null)
        {
            Error = $"{mod.Name} has no settings this app can show.";
            return;
        }
        _nav.Navigate(new ModSettingsViewModel(mod.Name, schema, () => _nav.Navigate(new GamePageViewModel(_services, _nav, _record))));
    }

    internal void RemoveAddons(ModItem mod)
    {
        Error = null;
        try
        {
            _services.Mods.RemoveAddons(mod.Id);
            Status = $"Removed the add-ons from {mod.Name}; its own files are back.";
            Reload();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }
    }

    internal void Uninstall(ModItem mod) => Uninstall(mod.Id, mod.Name);

    internal void Uninstall(string id, string name)
    {
        Error = null;
        var dependents = _services.Mods.Dependents(id);
        if (dependents.Count > 0)
        {
            Error = $"{name} is needed by: {string.Join(", ", dependents)}. Uninstall those first.";
            return;
        }
        _services.Mods.Uninstall(id);
        Status = $"{name} uninstalled.";
        Reload();
    }

    /// <summary>Applies the profile's "load first" rules to newly installed mods.</summary>
    private void ApplyLoadRules(IEnumerable<string> installedIds)
    {
        foreach (var rule in _profile?.ModRules ?? [])
            if (rule.LoadFirst && installedIds.Contains(rule.ModId, StringComparer.OrdinalIgnoreCase))
                _services.Mods.Move(_record.AppId, rule.ModId, 0);
    }

    /// <summary>
    /// Starts the game through Steam. Play then rests for a while: Steam takes seconds to start the game, and a second
    /// press (or the controller's A reaching this window late) would only queue another launch.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private async Task Play()
    {
        _services.Play(_record);
        Launching = true;
        Status = $"Starting {_record.Name} through Steam…";
        try
        {
            await Task.Delay(PlayCooldown);
        }
        finally
        {
            Launching = false;
        }
    }

    /// <summary>How long Play stays disabled after a press.</summary>
    public static TimeSpan PlayCooldown { get; set; } = TimeSpan.FromSeconds(20);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    private bool _launching;

    public string PlayLabel => Launching ? "Starting…" : "Play";

    private bool CanPlay() => !Busy && !Launching;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task InstallFromFile()
    {
        var path = await _services.FilePicker.PickAsync("Choose a mod archive", [("Mod archives", ["*.zip", "*.7z", "*.rar"])]);
        if (path == null)
            return;
        await InstallArchiveAsync(path);
    }

    /// <summary>Opens an archive and installs it the way its contents need. Public for tests.</summary>
    public async Task InstallArchiveAsync(string path)
    {
        Error = null;
        Status = $"Opening {Path.GetFileName(path)}…";
        Busy = true;
        ModArchive? archive = null;
        try
        {
            archive = await _services.Mods.OpenArchiveAsync(path);
            switch (archive.Kind)
            {
                case ArchiveKind.Mods:
                    var ids = await _services.Mods.InstallMods(archive);
                    ApplyLoadRules(ids);
                    Reload();
                    var names = Mods.Where(m => ids.Contains(m.Id, StringComparer.OrdinalIgnoreCase)).Select(m => m.Name).ToList();
                    var others = Libraries.Where(l => ids.Contains(l.Id, StringComparer.OrdinalIgnoreCase)).ToList();
                    var parts = new List<string>();
                    if (names.Count > 0)
                        parts.Add($"Installed {string.Join(", ", names)}. Switch it on below.");
                    parts.AddRange(others.Select(o => $"Installed {o.Name}: it's under Libraries and other mods, not in the list. {o.Reason}"));
                    var installedText = string.Join(" ", parts);
                    var withAddons = ids.Where(id => _services.Mods.Addons.List(id).Count > 0).ToList();
                    if (withAddons.Count > 0)
                        installedText += $" Its add-ons were put back ({string.Join(", ", withAddons.SelectMany(id => _services.Mods.Addons.List(id)).Select(a => a.Label))}).";
                    var dependencies = await DownloadDependenciesAsync(ids);
                    Status = $"{installedText}{dependencies} {TakeModDefaultsNote()}".Trim();
                    break;

                case ArchiveKind.GameFiles or ArchiveKind.AddonFiles:
                    Status = null;
                    _nav.Navigate(new ArchiveInstallViewModel(_services, _nav, _record, archive));
                    archive = null; // the next page owns it now
                    break;

                default:
                    Status = null;
                    Error = $"{archive.FileName} isn't a Reloaded mod (no ModConfig.json), and it doesn't look like files for the game folder or for another mod. Check the mod's page for how to install it.";
                    break;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or SharpCompress.Common.SharpCompressException or InvalidOperationException)
        {
            Status = null;
            Error = e.Message;
        }
        finally
        {
            archive?.Dispose();
            Busy = false;
        }
    }

    /// <summary>
    /// Downloads what <paramref name="forMods"/> (all of this game's mods when null) need, like the Windows launcher
    /// does. Returns a sentence for the status line (empty when nothing was missing); failures go to <see cref="Error"/>.
    /// </summary>
    private async Task<string> DownloadDependenciesAsync(IEnumerable<string>? forMods)
    {
        var downloader = _services.Dependencies;
        if (downloader == null)
            return "";
        var roots = (forMods ?? Mods.Select(m => m.Id)).ToList();
        if (downloader.FindMissing(roots).Count == 0)
            return "";

        // Progress<T> posts to the UI thread, so reports can arrive after the download ends: ignore those, or they'd
        // overwrite the final status.
        var active = true;
        var progress = new Progress<(string Item, double Progress)>(p =>
        {
            if (active)
                Status = p.Item.StartsWith("Looking for", StringComparison.Ordinal) ? $"{p.Item}…" : $"Downloading {p.Item} ({p.Progress:P0})…";
        });
        DependencyDownloadResult result;
        try
        {
            result = await downloader.DownloadMissingAsync(roots, progress);
        }
        finally
        {
            active = false;
        }
        Reload();

        if (result.NotFound.Count > 0 || result.Errors.Count > 0)
        {
            var lines = result.NotFound.Select(p => $"{p.Key} (needed by {string.Join(", ", p.Value)}) wasn't found online.")
                .Concat(result.Errors.Take(3));
            Error = string.Join("\n", lines) + (result.Errors.Count > 0 ? "\nCheck the internet connection, then choose Download missing mods." : "");
        }
        return result.Installed.Count > 0 ? $" Also downloaded {result.Installed.Count} mod(s) it needs." : "";
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task DownloadMissing()
    {
        Error = null;
        Busy = true;
        try
        {
            var text = await DownloadDependenciesAsync(null);
            Status = text.Length > 0 ? text.Trim() : Error == null ? "Nothing was missing." : null;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task RemoveGameFiles()
    {
        var setup = _services.Setup;
        if (setup == null)
            return;
        Error = null;
        Busy = true;
        try
        {
            _record = await setup.RemoveGameFilesAsync(_record);
            Status = "Removed the files from the game folder.";
            Reload();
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
            if (setup.BetterProxy(_record) is { } proxy)
                _record = setup.MoveLoader(_record, proxy);
            _record = await setup.InstallLoaderAsync(_record, _services.Http, _services.LoaderRelease);
            _record = await setup.EnableAsync(_record);
            Status = "Repaired.";
            OnPropertyChanged(nameof(ProxyWarning));
            OnPropertyChanged(nameof(HasProxyWarning));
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
