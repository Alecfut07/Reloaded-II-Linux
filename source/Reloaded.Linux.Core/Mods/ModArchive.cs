using Reloaded.Linux.Core.Games;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.IO.Structs;

namespace Reloaded.Linux.Core.Mods;

/// <summary>What a downloaded archive turned out to hold.</summary>
public enum ArchiveKind
{
    /// <summary>One or more Reloaded mods (folders with a <c>ModConfig.json</c>).</summary>
    Mods,

    /// <summary>
    /// Files that go next to the game's exe, e.g. a DirectSound wrapper (<c>dsound.dll</c> + <c>dsound.ini</c>).
    /// No <c>ModConfig.json</c>; only DLLs, ASIs and their small config files.
    /// </summary>
    GameFiles,

    /// <summary>
    /// Folders of files meant to be copied into an installed mod (e.g. a texture pack for Widescreen Revamp).
    /// No <c>ModConfig.json</c>; each top-level folder is a <see cref="AddonPart"/>.
    /// </summary>
    AddonFiles,
}

/// <summary>A top-level folder of an add-on archive, merged into an installed mod as a unit.</summary>
/// <param name="Name">Folder name in the archive (e.g. <c>00a_widescreen_revamp_main</c>).</param>
/// <param name="Path">Extracted folder.</param>
/// <param name="Files">Files under it, relative, with <c>/</c> separators.</param>
public sealed record AddonPart(string Name, string Path, IReadOnlyList<string> Files);

/// <summary>
/// One set of files for the game folder. Archives like DSOAL ship several (<c>DSOAL/Win32</c>, <c>DSOAL/Win64</c>,
/// <c>DSOAL+HRTF/Win32</c>, …); exactly one is installed.
/// </summary>
/// <param name="Name">Its folder in the archive (relative, <c>/</c>-separated); empty for the archive's root.</param>
/// <param name="Root">Extracted folder <paramref name="Files"/> are relative to.</param>
/// <param name="Files">Files to copy, relative, <c>/</c>-separated.</param>
/// <param name="Architecture">Of its DLLs; <see cref="PeArchitecture.Other"/> when unknown or mixed.</param>
public sealed record GameFileVariant(string Name, string Root, IReadOnlyList<string> Files, PeArchitecture Architecture)
{
    /// <summary>Whether it fits a game of <paramref name="game"/>'s architecture (unknown fits any).</summary>
    public bool Fits(PeArchitecture game) => Architecture == PeArchitecture.Other || Architecture == game;
}

/// <summary>
/// An archive extracted to a temporary folder and classified. Dispose it to delete the folder. Built by
/// <see cref="ModManager.OpenArchiveAsync"/>; installed with <see cref="ModManager.InstallMods"/>,
/// <see cref="ModManager.InstallAddon"/> or <c>GameSetup.InstallGameFilesAsync</c>.
/// </summary>
public sealed class ModArchive : IDisposable
{
    /// <summary>File types copied from a variant folder; helpers like DSOAL's <c>log.cmd</c> and readmes stay behind.</summary>
    private static readonly HashSet<string> VariantFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".dll", ".asi", ".ini", ".cfg", ".toml", ".json" };

    /// <summary>File types that may go into a game folder. Anything else makes an archive "unknown".</summary>
    private static readonly HashSet<string> GameFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".dll", ".asi", ".ini", ".txt", ".cfg", ".toml", ".json", ".md", ".log" };

    internal ModArchive(string fileName, string root)
    {
        FileName = fileName;
        Root = root;
        NormaliseModConfigNames(root);
        ModConfigs = ConfigReader<ModConfig>.ReadConfigurations(root, ModConfig.ConfigFileName, default, int.MaxValue, 0);
        Kind = Classify(out var parts, out var variants);
        Parts = parts;
        Variants = variants;
    }

    /// <summary>The archive's file name, for messages.</summary>
    public string FileName { get; }

    /// <summary>Extraction folder.</summary>
    public string Root { get; }

    /// <summary>What it holds. Null when it's none of the known shapes.</summary>
    public ArchiveKind? Kind { get; }

    /// <summary>Mods found (for <see cref="ArchiveKind.Mods"/>).</summary>
    public IReadOnlyList<PathTuple<ModConfig>> ModConfigs { get; }

    /// <summary>Folders to merge into a mod (for <see cref="ArchiveKind.AddonFiles"/>), in name order.</summary>
    public IReadOnlyList<AddonPart> Parts { get; }

    /// <summary>The sets of game-folder files it offers (for <see cref="ArchiveKind.GameFiles"/>), parent folders first.</summary>
    public IReadOnlyList<GameFileVariant> Variants { get; }

    /// <summary>The variant <see cref="GameFiles"/> come from; the first by default.</summary>
    public GameFileVariant? Variant { get; set; }

    /// <summary>
    /// Files for the game folder (for <see cref="ArchiveKind.GameFiles"/>) from <see cref="Variant"/>: relative to
    /// <see cref="GameFilesRoot"/>, with <c>/</c> separators.
    /// </summary>
    public IReadOnlyList<string> GameFiles => Variant?.Files ?? [];

    /// <summary>Where <see cref="GameFiles"/> are relative to.</summary>
    public string GameFilesRoot => Variant?.Root ?? "";

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { /* best effort; the folder is under the app's data root */ }
    }

    /// <summary>
    /// Renames <c>modconfig.json</c> (any case) to <c>ModConfig.json</c>. Windows doesn't care, so some mods ship it
    /// lowercase (SH:FE does); Linux file names are case-sensitive and the reader looks for the exact name.
    /// </summary>
    private static void NormaliseModConfigNames(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var name = System.IO.Path.GetFileName(file);
            if (name != ModConfig.ConfigFileName && name.Equals(ModConfig.ConfigFileName, StringComparison.OrdinalIgnoreCase))
                File.Move(file, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, ModConfig.ConfigFileName));
        }
    }

    private ArchiveKind? Classify(out IReadOnlyList<AddonPart> parts, out IReadOnlyList<GameFileVariant> variants)
    {
        parts = [];
        variants = [];
        if (ModConfigs.Count > 0)
            return ArchiveKind.Mods;

        // A wrapper zipped inside one folder is the same as one zipped at the root.
        var filesRoot = Root;
        var topDirs = Directory.GetDirectories(Root);
        if (topDirs.Length == 1 && Directory.GetFiles(Root).Length == 0)
            filesRoot = topDirs[0];

        var all = Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories).ToList();
        // The same DLL in several folders (Win32/dsound.dll, Win64/dsound.dll) means alternatives, not one set.
        var repeated = all.Where(IsLoadable).GroupBy(f => System.IO.Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
        if (all.Count > 0 && !repeated && all.All(f => GameFileExtensions.Contains(System.IO.Path.GetExtension(f)))
                          && all.Any(f => System.IO.Path.GetExtension(f) is var e && (e.Equals(".dll", StringComparison.OrdinalIgnoreCase) || e.Equals(".asi", StringComparison.OrdinalIgnoreCase))))
        {
            var files = all.Select(f => Relative(filesRoot, f)).Order(StringComparer.Ordinal).ToList();
            variants = [new GameFileVariant(Relative(Root, filesRoot) is "." ? "" : Relative(Root, filesRoot), filesRoot, files,
                ArchitectureOf(filesRoot, files))];
            Variant = variants[0];
            return ArchiveKind.GameFiles;
        }

        // Several sets (DSOAL: DSOAL/Win32, DSOAL/Win64, DSOAL+HRTF/Win32, …, beside Documentation/): every folder
        // without subfolders that holds a DLL or ASI is one.
        variants = Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories)
            .Where(d => Directory.GetDirectories(d).Length == 0)
            .Select(d => (Dir: d, Files: Directory.GetFiles(d)
                .Where(f => VariantFileExtensions.Contains(System.IO.Path.GetExtension(f)))
                .Select(System.IO.Path.GetFileName).Order(StringComparer.Ordinal).ToList()))
            .Where(v => v.Files.Any(f => IsLoadable(f!)))
            .Select(v => new GameFileVariant(Relative(Root, v.Dir), v.Dir, v.Files!, ArchitectureOf(v.Dir, v.Files!)))
            // "DSOAL/Win32" before "DSOAL+HRTF/Win32": a folder's own variants before its siblings'.
            .OrderBy(v => v.Name.Replace('/', '\0'), StringComparer.Ordinal)
            .ToList();
        if (variants.Count > 0)
        {
            Variant = variants[0];
            return ArchiveKind.GameFiles;
        }

        // Add-on: every top-level folder holds data files. Loose files at the root (a readme) are ignored.
        if (topDirs.Length > 0)
        {
            parts = topDirs
                .Order(StringComparer.Ordinal)
                .Select(d => new AddonPart(System.IO.Path.GetFileName(d), d,
                    Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(f => Relative(d, f)).Order(StringComparer.Ordinal).ToList()))
                .Where(p => p.Files.Count > 0)
                .ToList();
            if (parts.Count > 0)
                return ArchiveKind.AddonFiles;
        }
        return null;
    }

    private static bool IsLoadable(string file) =>
        System.IO.Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
        System.IO.Path.GetExtension(file).Equals(".asi", StringComparison.OrdinalIgnoreCase);

    /// <summary>The architecture all its DLLs/ASIs share, else <see cref="PeArchitecture.Other"/>.</summary>
    private static PeArchitecture ArchitectureOf(string root, IEnumerable<string> files)
    {
        var found = new HashSet<PeArchitecture>();
        foreach (var file in files.Where(IsLoadable))
        {
            try
            {
                found.Add(PeInfo.Read(System.IO.Path.Combine(root, file)).Architecture);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or BadImageFormatException or ArgumentException)
            {
                found.Add(PeArchitecture.Other);
            }
        }
        return found.Count == 1 ? found.First() : PeArchitecture.Other;
    }

    internal static string Relative(string root, string path) => System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
}
