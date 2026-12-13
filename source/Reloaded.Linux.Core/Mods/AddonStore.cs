using System.Text.Json;
using Reloaded.Mod.Loader.IO.Utility;

namespace Reloaded.Linux.Core.Mods;

/// <summary>An add-on folder applied to a mod, as remembered by <see cref="AddonStore"/>.</summary>
/// <param name="Name">The folder's name in its archive, e.g. <c>00a_widescreen_revamp_main</c>.</param>
/// <param name="Label">What to show (a known pack's label, else <paramref name="Name"/>).</param>
/// <param name="Source">The archive it came from.</param>
/// <param name="Prefix">Folder inside the mod it's copied into (relative, <c>/</c>-separated); empty for the mod's root.</param>
/// <param name="Folder">Its copy inside the store.</param>
public sealed record AppliedAddon(string Name, string Label, string Source, string Prefix, string Folder);

/// <summary>
/// Remembers add-on folders copied into mods (e.g. 4x GUI over Widescreen Revamp), so they can be put back after
/// the mod is reinstalled or updated (which replaces its whole folder) and removed again cleanly.
/// <para>
/// Per mod, under <c>&lt;DataRoot&gt;/Addons/&lt;ModId&gt;/</c>: <c>addons.json</c> (the parts in the order applied),
/// <c>parts/</c> (a copy of each part's files) and <c>originals/</c> (the mod's own files that the parts replaced, as
/// they were before the first part). Removing restores <c>originals/</c> and deletes files the parts added.
/// </para>
/// </summary>
public sealed class AddonStore(string root)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed class Manifest
    {
        public List<AppliedAddon> Parts { get; set; } = [];

        /// <summary>Mod files (relative) that existed before the add-ons, backed up in <c>originals/</c>.</summary>
        public List<string> Originals { get; set; } = [];

        /// <summary>Mod files (relative) that only the add-ons created.</summary>
        public List<string> Added { get; set; } = [];
    }

    private string Dir(string modId) => Path.Combine(root, IOEx.ForceValidFilePath(modId));
    private string ManifestPath(string modId) => Path.Combine(Dir(modId), "addons.json");

    /// <summary>Add-ons applied to a mod, in order.</summary>
    public IReadOnlyList<AppliedAddon> List(string modId) => Load(modId).Parts;

    /// <summary>
    /// Copies <paramref name="part"/> into <paramref name="modFolder"/> (later parts win) and remembers it. Applying a
    /// folder with the same name again replaces the earlier copy and moves it to the end. Returns the files copied.
    /// </summary>
    /// <param name="modId">The target mod.</param>
    /// <param name="modFolder">Its folder.</param>
    /// <param name="part">The extracted add-on folder.</param>
    /// <param name="label">Display name; <see cref="AddonPart.Name"/> when null.</param>
    /// <param name="source">The archive's file name.</param>
    public int Apply(string modId, string modFolder, AddonPart part, string? label, string source)
    {
        var manifest = Load(modId);
        foreach (var old in manifest.Parts.Where(p => p.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            DeleteDirectory(Path.Combine(Dir(modId), old.Folder));
            manifest.Parts.Remove(old);
        }

        // A part named like one of the mod's own top folders (e.g. "Redirector") goes into it; any other into the root.
        var prefix = Directory.EnumerateDirectories(modFolder)
            .Select(Path.GetFileName)
            .FirstOrDefault(d => d!.Equals(part.Name, StringComparison.OrdinalIgnoreCase)) ?? "";

        var folder = Path.Combine("parts", $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{IOEx.ForceValidFilePath(part.Name)}");
        var stored = Path.Combine(Dir(modId), folder);
        foreach (var file in Files(part))
        {
            var to = Path.Combine(stored, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(part.Path, file), to, overwrite: true);
        }

        var applied = new AppliedAddon(part.Name, label ?? part.Name, source, prefix, folder.Replace('\\', '/'));
        manifest.Parts.Add(applied);
        var count = CopyInto(modId, modFolder, applied, manifest);
        Save(modId, manifest);
        return count;
    }

    /// <summary>
    /// Copies every remembered part into the mod again, in order: call after the mod's folder was replaced (reinstall,
    /// update). The replaced files of the new version become the originals. Returns the files copied (0 when none).
    /// </summary>
    public int Reapply(string modId, string modFolder)
    {
        var manifest = Load(modId);
        if (manifest.Parts.Count == 0)
            return 0;
        DeleteDirectory(Path.Combine(Dir(modId), "originals"));
        manifest.Originals.Clear();
        manifest.Added.Clear();
        var count = manifest.Parts.Sum(part => CopyInto(modId, modFolder, part, manifest));
        Save(modId, manifest);
        return count;
    }

    /// <summary>Takes every add-on out of the mod: its replaced files come back, files the add-ons added go, and the store forgets them.</summary>
    public void Remove(string modId, string modFolder)
    {
        var manifest = Load(modId);
        foreach (var relative in manifest.Added)
        {
            var path = Path.Combine(modFolder, relative);
            if (File.Exists(path))
                File.Delete(path);
        }
        foreach (var relative in manifest.Originals)
        {
            var backup = Path.Combine(Dir(modId), "originals", relative);
            if (File.Exists(backup))
                File.Copy(backup, Path.Combine(modFolder, relative), overwrite: true);
        }
        Forget(modId);
    }

    /// <summary>Drops a mod's add-ons without touching its folder (the mod is being uninstalled).</summary>
    public void Forget(string modId) => DeleteDirectory(Dir(modId));

    private int CopyInto(string modId, string modFolder, AppliedAddon part, Manifest manifest)
    {
        var source = Path.Combine(Dir(modId), part.Folder);
        var destination = Path.Combine(modFolder, part.Prefix);
        var modRoot = Path.GetFullPath(modFolder) + Path.DirectorySeparatorChar;
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = ModArchive.Relative(source, file);
            var to = Path.GetFullPath(Path.Combine(destination, relative));
            if (!to.StartsWith(modRoot, StringComparison.Ordinal))
                throw new InvalidDataException($"\"{relative}\" would be copied outside the mod's folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            to = ExistingSpelling(to);

            var inMod = ModArchive.Relative(modFolder, to);
            if (!manifest.Originals.Contains(inMod) && !manifest.Added.Contains(inMod))
            {
                if (File.Exists(to))
                {
                    var backup = Path.Combine(Dir(modId), "originals", inMod);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(to, backup, overwrite: true);
                    manifest.Originals.Add(inMod);
                }
                else
                {
                    manifest.Added.Add(inMod);
                }
            }
            File.Copy(file, to, overwrite: true);
            count++;
        }
        return count;
    }

    /// <summary>The part's files without readmes at its root.</summary>
    private static IEnumerable<string> Files(AddonPart part) => part.Files.Where(f =>
        f.Contains('/') || !Path.GetExtension(f).Equals(".txt", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The path with the real on-disk spelling of its file name when one differs only by case, so an add-on's
    /// <c>ADV_SAVE.ONE</c> replaces the mod's <c>adv_save.one</c> instead of sitting next to it (the game, under
    /// Wine, would see two files with one name).
    /// </summary>
    private static string ExistingSpelling(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        return Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    private Manifest Load(string modId)
    {
        var path = ManifestPath(modId);
        if (!File.Exists(path))
            return new Manifest();
        try
        {
            return JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(path)) ?? new Manifest();
        }
        catch (JsonException)
        {
            return new Manifest();
        }
    }

    private void Save(string modId, Manifest manifest)
    {
        var path = ManifestPath(modId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".partial";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(manifest, Options));
        File.Move(temp, path, overwrite: true);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
