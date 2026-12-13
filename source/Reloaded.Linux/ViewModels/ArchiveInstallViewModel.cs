using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A folder of an add-on archive: include it or not, and which mod it goes into.</summary>
public sealed partial class AddonPartItem : ObservableObject
{
    private readonly IReadOnlyList<ModItemChoice> _targets;

    public AddonPartItem(AddonPart part, IReadOnlyList<ModItemChoice> targets, string? suggested, bool include)
    {
        Part = part;
        _targets = targets;
        Include = include;
        TargetIndex = Math.Max(0, targets.ToList().FindIndex(t => t.Id.Equals(suggested, StringComparison.OrdinalIgnoreCase)));
        Readme = part.Files.FirstOrDefault(f => !f.Contains('/') && f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) is { } txt
            ? Path.GetFileNameWithoutExtension(txt).Trim('_', ' ')
            : null;
    }

    public AddonPart Part { get; }
    public string Name => Part.Name;
    public string Details => $"{Part.Files.Count} file(s)";

    /// <summary>A readme's file name, which some packs use as the instruction ("Use this mod if you want to undo …").</summary>
    public string? Readme { get; }
    public bool HasReadme => Readme != null;

    [ObservableProperty]
    private bool _include;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetName))]
    private int _targetIndex;

    public string TargetName => _targets.Count == 0 ? "No mod installed" : _targets[TargetIndex].Name;
    public string? TargetId => _targets.Count == 0 ? null : _targets[TargetIndex].Id;

    [RelayCommand]
    private void PreviousTarget()
    {
        if (_targets.Count > 0)
            TargetIndex = TargetIndex == 0 ? _targets.Count - 1 : TargetIndex - 1;
    }

    [RelayCommand]
    private void NextTarget()
    {
        if (_targets.Count > 0)
            TargetIndex = (TargetIndex + 1) % _targets.Count;
    }
}

/// <summary>An installed mod as a choice.</summary>
public sealed record ModItemChoice(string Id, string Name);

/// <summary>
/// Installs an archive that isn't a Reloaded mod: files for the game folder (e.g. IndirectSound's dsound.dll), or
/// folders to copy into an installed mod (e.g. a texture pack for Widescreen Revamp). Owns the extracted archive.
/// </summary>
public sealed partial class ArchiveInstallViewModel : ViewModelBase, IBackHandler, IDisposable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly GameRecord _record;
    private readonly ModArchive _archive;

    public ArchiveInstallViewModel(AppServices services, INavigator nav, GameRecord record, ModArchive archive)
    {
        _services = services;
        _nav = nav;
        _record = record;
        _archive = archive;

        if (archive.Kind == ArchiveKind.AddonFiles)
        {
            var mods = services.Mods.ForGame(record.AppId);
            var targets = mods.Select(m => new ModItemChoice(m.Config.ModId, m.Config.ModName)).ToList();
            for (var x = 0; x < archive.Parts.Count; x++)
            {
                var part = archive.Parts[x];
                // The first folder is usually the main pack; the rest are optional add-ons.
                Parts.Add(new AddonPartItem(part, targets, services.Mods.SuggestAddonTarget(part, mods), include: x == 0));
            }
            if (targets.Count == 0)
                Error = "No mods are installed for this game yet. Install the mod these files belong to first.";
        }
    }

    public string Title => _archive.FileName;
    public bool IsGameFiles => _archive.Kind == ArchiveKind.GameFiles;
    public bool IsAddon => _archive.Kind == ArchiveKind.AddonFiles;

    public string Explanation => IsGameFiles
        ? $"This isn't a Reloaded mod. It holds files that go next to {Path.GetFileName(_record.ExePath)} in the game folder:"
        : "This isn't a Reloaded mod. It holds folders of files to copy into a mod you have installed (later folders replace " +
          "earlier ones' files). Pick the folders and the mod each goes into. Reinstall that mod to undo.";

    public string GameFilesText => string.Join("\n", _archive.GameFiles);

    public string GameFilesNote =>
        _archive.GameFiles.Any(f => Path.GetFileNameWithoutExtension(f).Equals(_record.Proxy, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            ? $"{_record.Proxy}.dll is also the name Reloaded's loader uses for this game, so the loader will move to another DLL name the game loads. " +
              "Steam restarts to update the launch options."
            : "Steam restarts to update the launch options, so Proton loads these DLLs.";

    public ObservableCollection<AddonPartItem> Parts { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _busy;

    [ObservableProperty]
    private string? _error;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Install()
    {
        Error = null;
        Busy = true;
        try
        {
            string status;
            if (IsGameFiles)
            {
                var setup = _services.Setup ?? throw new InvalidOperationException("Steam wasn't found.");
                var updated = await setup.InstallGameFilesAsync(_record, _archive);
                status = updated.Proxy != _record.Proxy
                    ? $"Copied {_archive.GameFiles.Count} file(s) into the game folder. Reloaded's loader now uses {updated.Proxy}.dll."
                    : $"Copied {_archive.GameFiles.Count} file(s) into the game folder.";
            }
            else
            {
                var chosen = Parts.Where(p => p.Include && p.TargetId != null).Select(p => (p.Part, p.TargetId!)).ToList();
                if (chosen.Count == 0)
                {
                    Error = "Choose at least one folder.";
                    return;
                }
                var count = _services.Mods.InstallAddon(chosen);
                status = $"Copied {count} file(s) from {string.Join(", ", chosen.Select(c => c.Part.Name))}.";
            }

            Dispose();
            var page = new GamePageViewModel(_services, _nav, _record);
            page.Status = status;
            _nav.Navigate(page);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException
                                     or Core.Setup.SetupBlockedException or Core.Install.ForeignProxyException)
        {
            Error = e.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private void Back()
    {
        Dispose();
        _nav.Navigate(new GamePageViewModel(_services, _nav, _record));
    }

    public bool GoBack()
    {
        Back();
        return true;
    }

    public void Dispose() => _archive.Dispose();

    private bool NotBusy() => !Busy;
}
