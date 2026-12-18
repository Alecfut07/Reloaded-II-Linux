using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

/// <summary>A folder of an add-on archive: include it or not, and which mod it goes into.</summary>
public sealed partial class AddonPartItem : ObservableObject
{
    private readonly IReadOnlyList<ModItemChoice> _targets;
    private readonly Action<AddonPartItem>? _included;

    /// <param name="part">The folder.</param>
    /// <param name="targets">Installed mods it can go into.</param>
    /// <param name="suggested">Mod id to preselect.</param>
    /// <param name="include">Selected at first.</param>
    /// <param name="recipe">The profile's instructions for this folder, if the pack is known.</param>
    /// <param name="included">Called when the user turns it on (clears alternatives).</param>
    public AddonPartItem(AddonPart part, IReadOnlyList<ModItemChoice> targets, string? suggested, bool include,
        AddonPackPart? recipe = null, Action<AddonPartItem>? included = null)
    {
        Part = part;
        Recipe = recipe;
        _targets = targets;
        _included = included;
        var index = targets.ToList().FindIndex(t => t.Id.Equals(suggested, StringComparison.OrdinalIgnoreCase));
        // A known pack's folder whose mod isn't installed can't be copied anywhere sensible.
        IsAvailable = targets.Count > 0 && (recipe == null || index >= 0);
        TargetIndex = Math.Max(0, index);
        Include = include && IsAvailable;
        Readme = part.Files.FirstOrDefault(f => !f.Contains('/') && f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) is { } txt
            ? Path.GetFileNameWithoutExtension(txt).Trim('_', ' ')
            : null;
    }

    public AddonPart Part { get; }
    public AddonPackPart? Recipe { get; }
    public string Name => Recipe?.Label ?? Part.Name;
    public string Details => Recipe?.Label != null ? $"{Part.Name} · {Part.Files.Count} file(s)" : $"{Part.Files.Count} file(s)";

    /// <summary>False when the mod it belongs to isn't installed.</summary>
    public bool IsAvailable { get; }

    /// <summary>A readme's file name, which some packs use as the instruction ("Use this mod if you want to undo …").</summary>
    public string? Readme { get; }
    public bool HasReadme => Readme != null || !IsAvailable;
    public string? Hint => !IsAvailable && Recipe != null
        ? $"Install {Recipe.TargetName ?? Recipe.TargetModId} first to use this."
        : Readme;

    [ObservableProperty]
    private bool _include;

    partial void OnIncludeChanged(bool value)
    {
        if (value)
            _included?.Invoke(this);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetName))]
    private int _targetIndex;

    public string TargetName => !IsAvailable
        ? Recipe?.TargetName ?? "No mod installed"
        : _targets[TargetIndex].Name;
    public string? TargetId => IsAvailable ? _targets[TargetIndex].Id : null;

    [RelayCommand]
    private void PreviousTarget()
    {
        if (IsAvailable)
            TargetIndex = TargetIndex == 0 ? _targets.Count - 1 : TargetIndex - 1;
    }

    [RelayCommand]
    private void NextTarget()
    {
        if (IsAvailable)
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

        if (archive.Kind == ArchiveKind.GameFiles)
        {
            // Only the variants this game can load (DSOAL ships Win32 and Win64).
            Variants = archive.Variants.Where(v => v.Fits(record.Architecture)).ToList();
            archive.Variant = Variants.FirstOrDefault();
            if (archive.Variant == null)
                Error = $"None of the DLLs in {archive.FileName} are for this game ({record.Architecture}).";
        }

        if (archive.Kind == ArchiveKind.AddonFiles)
        {
            var mods = services.Mods.ForGame(record.AppId);
            var targets = mods.Select(m => new ModItemChoice(m.Config.ModId, m.Config.ModName)).ToList();
            Pack = FindPack(services.Profiles.Find(record.AppId), archive);
            foreach (var part in archive.Parts)
            {
                var recipe = Pack?.Parts.First(p => p.Folder.Equals(part.Name, StringComparison.OrdinalIgnoreCase));
                Parts.Add(recipe != null
                    ? new AddonPartItem(part, targets, recipe.TargetModId, recipe.Include, recipe, OnPartIncluded)
                    // Unknown pack: the first folder is usually the main one; the rest optional add-ons.
                    : new AddonPartItem(part, targets, services.Mods.SuggestAddonTarget(part, mods), include: Parts.Count == 0));
            }
            if (targets.Count == 0)
                Error = "No mods are installed for this game yet. Install the mod these files belong to first.";
        }
    }

    /// <summary>The profile's recipe for this archive, when it's a known pack.</summary>
    public AddonPack? Pack { get; }

    public string Title => Pack?.Name ?? _archive.FileName;

    /// <summary>A known pack: every folder in the archive is one of its parts.</summary>
    private static AddonPack? FindPack(Core.Profiles.GameProfile? profile, ModArchive archive) =>
        profile?.AddonPacks.FirstOrDefault(pack => archive.Parts.Count > 0 && archive.Parts.All(part =>
            pack.Parts.Any(p => p.Folder.Equals(part.Name, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Alternatives (same group) exclude each other.</summary>
    private void OnPartIncluded(AddonPartItem item)
    {
        if (item.Recipe?.Group is not { } group)
            return;
        foreach (var other in Parts.Where(p => p != item && p.Recipe?.Group == group))
            other.Include = false;
    }
    public bool IsGameFiles => _archive.Kind == ArchiveKind.GameFiles;
    public bool IsAddon => _archive.Kind == ArchiveKind.AddonFiles;

    public string Explanation => IsGameFiles
        ? $"This isn't a Reloaded mod. It holds files that go next to {Path.GetFileName(_record.ExePath)} in the game folder:"
        : Pack != null
            ? $"{_archive.FileName} is an add-on for mods you install separately: its folders are copied over those mods' files, " +
              "as its author describes. Choose the parts you want. They're put back if you update those mods, and " +
              "Remove add-ons on the mod undoes them."
            : "This isn't a Reloaded mod. It holds folders of files to copy into a mod you have installed (later folders replace " +
              "earlier ones' files). Pick the folders and the mod each goes into. Remove add-ons on that mod undoes it.";

    /// <summary>The archive's sets of game files this game can load; one is installed.</summary>
    public IReadOnlyList<GameFileVariant> Variants { get; } = [];
    public bool HasVariantChoice => Variants.Count > 1;
    public string VariantName => _archive.Variant?.Name is not { Length: > 0 } name
        ? _archive.FileName
        : _services.Profiles.Find(_record.AppId)?.VariantNamesFor(_archive.GameFiles)?.LabelFor(name) is { } label
            ? $"{label}  ({name})"
            : name;

    [RelayCommand]
    private void PreviousVariant() => StepVariant(-1);

    [RelayCommand]
    private void NextVariant() => StepVariant(1);

    private void StepVariant(int step)
    {
        if (Variants.Count < 2)
            return;
        var index = Variants.ToList().IndexOf(_archive.Variant!);
        _archive.Variant = Variants[(index + step + Variants.Count) % Variants.Count];
        OnPropertyChanged(nameof(VariantName));
        OnPropertyChanged(nameof(GameFilesText));
        OnPropertyChanged(nameof(GameFilesWarning));
        OnPropertyChanged(nameof(HasGameFilesWarning));
        OnPropertyChanged(nameof(GameFilesNote));
        OnPropertyChanged(nameof(ReplacesNote));
        OnPropertyChanged(nameof(HasReplacesNote));
    }

    public string GameFilesText => string.Join("\n", _archive.GameFiles.Select(f =>
        Replacements.FirstOrDefault(r => r.Path.Equals(f, StringComparison.OrdinalIgnoreCase)) is { } r
            ? $"{f}  (replaced: {r.Description ?? "this game's version"})"
            : f).Concat(Replacements
        .Where(r => !_archive.GameFiles.Contains(r.Path, StringComparer.OrdinalIgnoreCase))
        .Select(r => $"{r.Path}  (added: {r.Description ?? "this game's version"})")));

    private List<GameFileReplacement> Replacements =>
        Core.Setup.GameSetup.ReplacementsFor(_services.Profiles.Find(_record.AppId), _archive);

    /// <summary>The game profile's warnings about these files (e.g. one that breaks the game under Proton).</summary>
    public string? GameFilesWarning => IsGameFiles && _services.Profiles.Find(_record.AppId) is { } profile
        ? string.Join("\n", profile.GameFileWarnings
            .Where(w => _archive.GameFiles.Any(f => f.Equals(w.File, StringComparison.OrdinalIgnoreCase)))
            .Select(w => w.Warning)) is { Length: > 0 } text ? text : null
        : null;
    public bool HasGameFilesWarning => GameFilesWarning != null;

    public string GameFilesNote =>
        _archive.GameFiles.Any(f => Path.GetFileNameWithoutExtension(f).Equals(_record.Proxy, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            ? $"{_record.Proxy}.dll is also the name Reloaded's loader uses for this game, so the loader will move to another DLL name the game loads. " +
              "Steam restarts to update the launch options."
            : OverridesUnchanged
                ? "Proton already loads these DLLs from the game folder, so the launch options stay as they are."
                : "Steam restarts to update the launch options, so Proton loads these DLLs.";

    /// <summary>The DLLs Wine loads from the game folder would be the same after installing.</summary>
    private bool OverridesUnchanged
    {
        get
        {
            var replaced = Core.Setup.GameSetup.ReplacedBy(_record, _archive.GameFiles.Concat(Replacements.Select(r => r.Path)));
            var after = Core.Setup.GameSetup.GameFileSetsOf(_record)
                .Where(s => !replaced.Any(r => r.Files.SequenceEqual(s.Files))).SelectMany(s => s.Dlls)
                .Concat(_archive.GameFiles
                    .Where(f => !f.Contains('/') && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFileNameWithoutExtension(f)));
            return new HashSet<string>(after, StringComparer.OrdinalIgnoreCase).SetEquals(_record.DllOverrides);
        }
    }

    /// <summary>Earlier game files these replace (another variant, or another wrapper with the same DLL), or null.</summary>
    public string? ReplacesNote => IsGameFiles && Core.Setup.GameSetup.ReplacedBy(_record,
            _archive.GameFiles.Concat(Replacements.Select(r => r.Path))) is { Count: > 0 } replaced
        ? $"Replaces what's in the game folder from {string.Join(", ", replaced.Select(r => r.Archive is { Length: > 0 } a ? a : "an earlier install"))} " +
          $"({string.Join(", ", replaced.SelectMany(r => r.Files).Distinct(StringComparer.OrdinalIgnoreCase))}); files these don't have are removed."
        : null;
    public bool HasReplacesNote => ReplacesNote != null;

    /// <summary>Shown when the game page can switch variants after installing.</summary>
    public string? SwitchNote => HasVariantChoice
        ? "All of these are kept, so you can switch between them on the game page later."
        : null;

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
                if (_archive.Variant == null)
                    return;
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
                var labels = Parts.ToDictionary(p => p.Part, p => p.Recipe?.Label);
                var count = _services.Mods.InstallAddon(chosen, _archive.FileName, part => labels.GetValueOrDefault(part));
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
