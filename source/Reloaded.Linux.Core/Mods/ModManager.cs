using Reloaded.Linux.Core.Install;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.Update.Providers.Web;

namespace Reloaded.Linux.Core.Mods;

/// <summary>An installed mod as seen for one game.</summary>
/// <param name="Config">The mod's <c>ModConfig.json</c>.</param>
/// <param name="Folder">The mod's folder in the shared Mods directory.</param>
/// <param name="Enabled">Whether the game's <c>EnabledMods</c> lists it.</param>
public sealed record InstalledMod(ModConfig Config, string Folder, bool Enabled);

/// <summary>Result of enabling a mod.</summary>
/// <param name="Enabled">Mod ids newly enabled: the mod and any installed dependencies it needed.</param>
/// <param name="MissingDependencies">Dependency ids that aren't installed; the mod may not load until they are.</param>
public sealed record EnableResult(IReadOnlyList<string> Enabled, IReadOnlyList<string> MissingDependencies);

/// <summary>
/// Installs, lists, enables/disables and removes mods in the shared host <c>Mods/</c> folder, and records each game's
/// choice in its <c>AppConfig.json</c>. Mods are shared between games and filtered by <c>SupportedAppId</c>, as in
/// Reloaded itself.
/// </summary>
public sealed class ModManager(HostLayout layout)
{
    /// <summary>All installed mods.</summary>
    public List<(ModConfig Config, string Folder)> All(CancellationToken token = default)
    {
        if (!Directory.Exists(layout.ModsDir))
            return [];
        return ConfigReader<ModConfig>.ReadConfigurations(layout.ModsDir, ModConfig.ConfigFileName, token, 2)
            .Select(t => (t.Config, Path.GetDirectoryName(t.Path)!))
            .ToList();
    }

    /// <summary>
    /// Mods for <paramref name="appId"/> (ones that list it in <c>SupportedAppId</c>, plus universal mods) in load
    /// order: the game's <c>SortedMods</c> first, then mods it doesn't list yet, by name. The top loads first.
    /// </summary>
    public List<InstalledMod> ForGame(string appId, CancellationToken token = default)
    {
        var app = AppConfigWriter.Read(layout, appId);
        var enabled = new HashSet<string>(app?.EnabledMods ?? [], StringComparer.OrdinalIgnoreCase);
        var sorted = app?.SortedMods ?? [];
        int Position(ModConfig config)
        {
            var index = Array.FindIndex(sorted, id => id.Equals(config.ModId, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? int.MaxValue : index;
        }

        return All(token)
            .Where(m => m.Config.IsUniversalMod || m.Config.SupportedAppId.Contains(appId, StringComparer.OrdinalIgnoreCase))
            .Select(m => new InstalledMod(m.Config, m.Folder, enabled.Contains(m.Config.ModId)))
            .OrderBy(m => Position(m.Config))
            .ThenBy(m => m.Config.ModName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Moves a mod in a game's load order to <paramref name="newIndex"/> (0 = top, loads first; clamped).
    /// Writes the whole list to <c>SortedMods</c> and re-orders <c>EnabledMods</c> to match, which is the order the
    /// loader uses (it still loads a mod's dependencies before the mod). Returns the new index, or -1 if the mod
    /// isn't in this game's list.
    /// </summary>
    public int Move(string appId, string modId, int newIndex)
    {
        var app = AppConfigWriter.Read(layout, appId) ?? throw new InvalidOperationException($"{appId} isn't set up yet.");
        var order = ForGame(appId).Select(m => m.Config.ModId).ToList();
        var from = order.FindIndex(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (from < 0)
            return -1;

        newIndex = Math.Clamp(newIndex, 0, order.Count - 1);
        var id = order[from];
        order.RemoveAt(from);
        order.Insert(newIndex, id);
        WriteOrder(app, order);
        return newIndex;
    }

    /// <summary>Writes <paramref name="order"/> as <c>SortedMods</c> (keeping ids of other games' mods after it) and sorts <c>EnabledMods</c> by it.</summary>
    private void WriteOrder(ApplicationConfig app, List<string> order)
    {
        var rest = (app.SortedMods ?? []).Where(id => !order.Contains(id, StringComparer.OrdinalIgnoreCase));
        app.SortedMods = order.Concat(rest).ToArray();
        app.EnabledMods = SortByOrder(app.EnabledMods ?? [], app.SortedMods);
        AppConfigWriter.Save(layout, app);
    }

    private static string[] SortByOrder(IEnumerable<string> ids, string[] order) => ids
        .Select(id => (id, index: Array.FindIndex(order, o => o.Equals(id, StringComparison.OrdinalIgnoreCase))))
        .OrderBy(t => t.index < 0 ? int.MaxValue : t.index)
        .Select(t => t.id)
        .ToArray();

    /// <summary>
    /// Installs every mod found in an archive (7z, zip, rar) into the shared Mods folder, replacing older copies with
    /// the same id. Returns the installed mod ids.
    /// </summary>
    /// <exception cref="InvalidDataException">The archive holds no <c>ModConfig.json</c>.</exception>
    public async Task<List<string>> InstallFromArchiveAsync(string archivePath, IProgress<double>? progress = null, CancellationToken token = default)
    {
        using var archive = await OpenArchiveAsync(archivePath, progress, token);
        if (archive.Kind != ArchiveKind.Mods)
            throw new InvalidDataException($"{archive.FileName} doesn't contain a Reloaded mod (no ModConfig.json).");
        return await InstallMods(archive, token);
    }

    /// <summary>
    /// Extracts an archive (7z, zip, rar) to a temporary folder under the data root and works out what it holds.
    /// Dispose the result to delete the folder.
    /// </summary>
    public async Task<ModArchive> OpenArchiveAsync(string archivePath, IProgress<double>? progress = null, CancellationToken token = default)
    {
        var temp = Path.Combine(layout.DataRoot, ".extract-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await new SharpCompressExtractor().ExtractPackageAsync(archivePath, temp, progress, token);
            return new ModArchive(Path.GetFileName(archivePath), temp);
        }
        catch
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
            throw;
        }
    }

    /// <summary>Moves the mods of a <see cref="ArchiveKind.Mods"/> archive into the Mods folder. Returns their ids.</summary>
    public async Task<List<string>> InstallMods(ModArchive archive, CancellationToken token = default)
    {
        if (archive.Kind != ArchiveKind.Mods)
            throw new InvalidOperationException($"{archive.FileName} holds no Reloaded mods.");
        var ids = archive.ModConfigs.Select(c => c.Config.ModId).ToList();
        Directory.CreateDirectory(layout.ModsDir);
        await WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(layout.ModsDir, archive.Root, token);
        return ids;
    }

    /// <summary>
    /// Suggests the installed mod each add-on part belongs to: the one sharing the most file paths with it (by
    /// relative path, ignoring case), or null when none share any.
    /// </summary>
    public string? SuggestAddonTarget(AddonPart part, IEnumerable<InstalledMod> candidates)
    {
        string? best = null;
        var bestScore = 0;
        var partFiles = new HashSet<string>(part.Files, StringComparer.OrdinalIgnoreCase);
        foreach (var mod in candidates)
        {
            var score = 0;
            foreach (var file in Directory.EnumerateFiles(mod.Folder, "*", SearchOption.AllDirectories))
            {
                var relative = ModArchive.Relative(mod.Folder, file);
                if (partFiles.Contains(relative) || partFiles.Contains(StripTopFolder(relative)))
                    score++;
            }
            if (score > bestScore)
                (best, bestScore) = (mod.Config.ModId, score);
        }
        return best;
    }

    private static string StripTopFolder(string relative)
    {
        var slash = relative.IndexOf('/');
        return slash < 0 ? relative : relative[(slash + 1)..];
    }

    /// <summary>
    /// Copies add-on parts into installed mods' folders, in the order given, overwriting files (so later parts win).
    /// A part named like one of the mod's own top folders (e.g. <c>Redirector</c>) goes into that folder; any other
    /// part's contents go into the mod's root. Text files at a part's root (readmes) are skipped. Reinstall the mod
    /// to undo. Returns the number of files copied.
    /// </summary>
    /// <exception cref="InvalidOperationException">A target mod isn't installed.</exception>
    public int InstallAddon(IEnumerable<(AddonPart Part, string TargetModId)> parts)
    {
        var mods = All();
        var copied = 0;
        foreach (var (part, targetId) in parts)
        {
            var target = mods.FirstOrDefault(m => m.Config.ModId.Equals(targetId, StringComparison.OrdinalIgnoreCase)).Folder
                         ?? throw new InvalidOperationException($"Mod {targetId} isn't installed.");
            var ownFolder = Directory.EnumerateDirectories(target)
                .FirstOrDefault(d => Path.GetFileName(d).Equals(part.Name, StringComparison.OrdinalIgnoreCase));
            var destination = ownFolder ?? target;

            foreach (var file in part.Files)
            {
                if (!file.Contains('/') && Path.GetExtension(file).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    continue;
                var to = Path.GetFullPath(Path.Combine(destination, file));
                if (!to.StartsWith(Path.GetFullPath(target) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidDataException($"\"{file}\" would be copied outside the mod's folder.");
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(part.Path, file), ExistingSpelling(to), overwrite: true);
                copied++;
            }
        }
        return copied;
    }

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

    /// <summary>
    /// Enables <paramref name="modId"/> for a game, and its installed dependencies (recursively), as the Windows
    /// launcher does. Every mod keeps its place in the load order; the loader itself starts a mod's dependencies
    /// before the mod, wherever they sit in the list.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game isn't set up (no AppConfig) or the mod isn't installed.</exception>
    public EnableResult Enable(string appId, string modId)
    {
        var app = AppConfigWriter.Read(layout, appId) ?? throw new InvalidOperationException($"{appId} isn't set up yet.");
        var installed = All().ToDictionary(m => m.Config.ModId, m => m.Config, StringComparer.OrdinalIgnoreCase);
        if (!installed.ContainsKey(modId))
            throw new InvalidOperationException($"Mod {modId} isn't installed.");

        var enabled = new List<string>(app.EnabledMods ?? []);
        // Start from the order the user sees, so a newly enabled mod keeps its place instead of jumping to the end.
        var sorted = ForGame(appId).Select(m => m.Config.ModId).ToList();
        foreach (var id in app.SortedMods ?? [])
            if (!sorted.Contains(id, StringComparer.OrdinalIgnoreCase))
                sorted.Add(id);
        var newlyEnabled = new List<string>();
        var missing = new List<string>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string id)
        {
            if (!visiting.Add(id))
                return;
            if (!installed.TryGetValue(id, out var config))
            {
                missing.Add(id);
                return;
            }
            foreach (var dependency in config.ModDependencies)
                Visit(dependency);

            if (!enabled.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                enabled.Add(id);
                newlyEnabled.Add(id);
            }
            if (!sorted.Contains(id, StringComparer.OrdinalIgnoreCase))
                sorted.Add(id);
        }

        Visit(modId);
        app.SortedMods = sorted.ToArray();
        app.EnabledMods = SortByOrder(enabled, app.SortedMods);
        AppConfigWriter.Save(layout, app);
        return new EnableResult(newlyEnabled, missing);
    }

    /// <summary>Disables a mod for a game. Its place in the load order is kept. Returns whether it was enabled.</summary>
    public bool Disable(string appId, string modId)
    {
        var app = AppConfigWriter.Read(layout, appId) ?? throw new InvalidOperationException($"{appId} isn't set up yet.");
        var before = app.EnabledMods?.Length ?? 0;
        app.EnabledMods = (app.EnabledMods ?? []).Where(m => !m.Equals(modId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (app.EnabledMods.Length == before)
            return false;
        AppConfigWriter.Save(layout, app);
        return true;
    }

    /// <summary>
    /// Deletes a mod's folder and removes it from every game's config. Returns whether it was installed.
    /// Other enabled mods that depend on it are reported by <see cref="Dependents"/>; check before calling.
    /// </summary>
    public bool Uninstall(string modId)
    {
        var mod = All().FirstOrDefault(m => m.Config.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod.Folder == null)
            return false;

        if (Directory.Exists(layout.AppsDir))
        {
            foreach (var appDir in Directory.EnumerateDirectories(layout.AppsDir))
            {
                var app = AppConfigWriter.Read(layout, Path.GetFileName(appDir));
                if (app == null)
                    continue;
                bool Keep(string m) => !m.Equals(modId, StringComparison.OrdinalIgnoreCase);
                app.EnabledMods = (app.EnabledMods ?? []).Where(Keep).ToArray();
                app.SortedMods = (app.SortedMods ?? []).Where(Keep).ToArray();
                AppConfigWriter.Save(layout, app);
            }
        }

        Directory.Delete(mod.Folder, recursive: true);
        return true;
    }

    /// <summary>Dependencies of <paramref name="config"/> that aren't installed.</summary>
    public List<string> MissingDependencies(ModConfig config, IEnumerable<string>? installedIds = null)
    {
        var installed = new HashSet<string>(installedIds ?? All().Select(m => m.Config.ModId), StringComparer.OrdinalIgnoreCase);
        return config.ModDependencies.Where(d => !installed.Contains(d)).ToList();
    }

    /// <summary>Installed mods that list <paramref name="modId"/> as a dependency.</summary>
    public List<string> Dependents(string modId) => All()
        .Where(m => m.Config.ModDependencies.Contains(modId, StringComparer.OrdinalIgnoreCase))
        .Select(m => m.Config.ModId)
        .ToList();
}
