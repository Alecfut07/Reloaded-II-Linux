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
            // Some releases zip a zip (DSOAL.zip holds DSOAL_r697.zip): open the inner one instead.
            for (var depth = 0; depth < 3 && Directory.GetDirectories(temp).Length == 0 &&
                                Directory.GetFiles(temp) is [var inner] && IsArchive(inner); depth++)
            {
                var unwrapped = temp + "-" + depth;
                await new SharpCompressExtractor().ExtractPackageAsync(inner, unwrapped, null, token);
                Directory.Delete(temp, recursive: true);
                Directory.Move(unwrapped, temp);
            }
            return new ModArchive(Path.GetFileName(archivePath), temp);
        }
        catch
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
            throw;
        }
    }

    private static bool IsArchive(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" or ".rar";

    /// <summary>Moves the mods of a <see cref="ArchiveKind.Mods"/> archive into the Mods folder. Returns their ids.</summary>
    public async Task<List<string>> InstallMods(ModArchive archive, CancellationToken token = default)
    {
        if (archive.Kind != ArchiveKind.Mods)
            throw new InvalidOperationException($"{archive.FileName} holds no Reloaded mods.");
        var ids = archive.ModConfigs.Select(c => c.Config.ModId).ToList();
        Directory.CreateDirectory(layout.ModsDir);
        await WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(layout.ModsDir, archive.Root, token);
        ReapplyAddons(ids);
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

    /// <summary>Add-ons applied to installed mods.</summary>
    public AddonStore Addons { get; } = new(layout.AddonsDir);

    /// <summary>
    /// Copies add-on parts into installed mods' folders, in the order given, overwriting files (so later parts win),
    /// and remembers them so they come back after the mod is reinstalled or updated (<see cref="AddonStore"/>).
    /// A part named like one of the mod's own top folders (e.g. <c>Redirector</c>) goes into that folder; any other
    /// part's contents go into the mod's root. Text files at a part's root (readmes) are skipped. Returns the number
    /// of files copied.
    /// </summary>
    /// <param name="parts">Parts and the mod each goes into.</param>
    /// <param name="source">The archive's file name, remembered with the parts.</param>
    /// <param name="label">Display name for a part (a known pack's label); its folder name when null.</param>
    /// <exception cref="InvalidOperationException">A target mod isn't installed.</exception>
    public int InstallAddon(IEnumerable<(AddonPart Part, string TargetModId)> parts, string source = "", Func<AddonPart, string?>? label = null)
    {
        var mods = All();
        var copied = 0;
        foreach (var (part, targetId) in parts)
        {
            var target = mods.FirstOrDefault(m => m.Config.ModId.Equals(targetId, StringComparison.OrdinalIgnoreCase));
            if (target.Folder == null)
                throw new InvalidOperationException($"Mod {targetId} isn't installed.");
            copied += Addons.Apply(target.Config.ModId, target.Folder, part, label?.Invoke(part), source);
        }
        return copied;
    }

    /// <summary>Takes a mod's add-ons out again, restoring the files they replaced.</summary>
    public void RemoveAddons(string modId)
    {
        var mod = All().FirstOrDefault(m => m.Config.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod.Folder != null)
            Addons.Remove(mod.Config.ModId, mod.Folder);
        else
            Addons.Forget(modId);
    }

    /// <summary>
    /// Puts remembered add-ons back into mods whose folders were just replaced (reinstall, update, download).
    /// Returns the ids of mods that got add-ons back.
    /// </summary>
    public List<string> ReapplyAddons(IEnumerable<string> modIds)
    {
        var folders = All().ToDictionary(m => m.Config.ModId, m => m.Folder, StringComparer.OrdinalIgnoreCase);
        var done = new List<string>();
        foreach (var id in modIds)
            if (folders.TryGetValue(id, out var folder) && Addons.Reapply(id, folder) > 0)
                done.Add(id);
        return done;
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
        app.EnabledMods = WithoutUnusedLibraries(appId, app.EnabledMods);
        AppConfigWriter.Save(layout, app);
        return true;
    }

    /// <summary>
    /// Disables libraries that were only enabled as some mod's dependency (they aren't in the game's list, so they
    /// have no switch) once no enabled mod needs them any more; otherwise turning every mod off would still load
    /// them (e.g. the File Redirector, which hooks the game's file access). Returns the ids disabled.
    /// </summary>
    public List<string> DisableUnusedLibraries(string appId)
    {
        var app = AppConfigWriter.Read(layout, appId);
        if (app?.EnabledMods is not { Length: > 0 } enabled)
            return [];
        var kept = WithoutUnusedLibraries(appId, enabled);
        if (kept.Length == enabled.Length)
            return [];
        app.EnabledMods = kept;
        AppConfigWriter.Save(layout, app);
        return enabled.Where(id => !kept.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    private string[] WithoutUnusedLibraries(string appId, string[] enabled)
    {
        var all = All().ToDictionary(m => m.Config.ModId, m => m.Config, StringComparer.OrdinalIgnoreCase);
        var listed = new HashSet<string>(ForGame(appId).Select(m => m.Config.ModId), StringComparer.OrdinalIgnoreCase);
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Need(string id)
        {
            if (!needed.Add(id) || !all.TryGetValue(id, out var config))
                return;
            foreach (var dependency in config.ModDependencies)
                Need(dependency);
        }
        // Mods with a switch (and ids not installed any more, which aren't ours to judge) stay as they are.
        foreach (var id in enabled.Where(id => listed.Contains(id) || !all.ContainsKey(id)))
            Need(id);
        return enabled.Where(needed.Contains).ToArray();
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
        Addons.Forget(mod.Config.ModId);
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
