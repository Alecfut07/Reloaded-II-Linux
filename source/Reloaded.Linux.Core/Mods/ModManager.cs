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

    /// <summary>Mods for <paramref name="appId"/>: ones that list it in <c>SupportedAppId</c>, plus universal mods.</summary>
    public List<InstalledMod> ForGame(string appId, CancellationToken token = default)
    {
        var app = AppConfigWriter.Read(layout, appId);
        var enabled = new HashSet<string>(app?.EnabledMods ?? [], StringComparer.OrdinalIgnoreCase);
        return All(token)
            .Where(m => m.Config.IsUniversalMod || m.Config.SupportedAppId.Contains(appId, StringComparer.OrdinalIgnoreCase))
            .Select(m => new InstalledMod(m.Config, m.Folder, enabled.Contains(m.Config.ModId)))
            .OrderBy(m => m.Config.ModName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Installs every mod found in an archive (7z, zip, rar) into the shared Mods folder, replacing older copies with
    /// the same id. Returns the installed mod ids.
    /// </summary>
    /// <exception cref="InvalidDataException">The archive holds no <c>ModConfig.json</c>.</exception>
    public async Task<List<string>> InstallFromArchiveAsync(string archivePath, IProgress<double>? progress = null, CancellationToken token = default)
    {
        var temp = Path.Combine(layout.DataRoot, ".extract-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await new SharpCompressExtractor().ExtractPackageAsync(archivePath, temp, progress, token);
            var ids = ConfigReader<ModConfig>.ReadConfigurations(temp, ModConfig.ConfigFileName, token, int.MaxValue, 0)
                .Select(c => c.Config.ModId)
                .ToList();
            if (ids.Count == 0)
                throw new InvalidDataException($"{Path.GetFileName(archivePath)} doesn't contain a Reloaded mod (no ModConfig.json).");

            Directory.CreateDirectory(layout.ModsDir);
            await WebDownloadablePackage.CopyPackagesFromExtractFolderToTargetDir(layout.ModsDir, temp, token);
            return ids;
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>
    /// Enables <paramref name="modId"/> for a game, and its installed dependencies (recursively), as the Windows
    /// launcher does. Dependencies go before the mod in <c>SortedMods</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game isn't set up (no AppConfig) or the mod isn't installed.</exception>
    public EnableResult Enable(string appId, string modId)
    {
        var app = AppConfigWriter.Read(layout, appId) ?? throw new InvalidOperationException($"{appId} isn't set up yet.");
        var installed = All().ToDictionary(m => m.Config.ModId, m => m.Config, StringComparer.OrdinalIgnoreCase);
        if (!installed.ContainsKey(modId))
            throw new InvalidOperationException($"Mod {modId} isn't installed.");

        var enabled = new List<string>(app.EnabledMods ?? []);
        var sorted = new List<string>(app.SortedMods ?? []);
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
        app.EnabledMods = enabled.ToArray();
        app.SortedMods = sorted.ToArray();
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

    /// <summary>Installed mods that list <paramref name="modId"/> as a dependency.</summary>
    public List<string> Dependents(string modId) => All()
        .Where(m => m.Config.ModDependencies.Contains(modId, StringComparer.OrdinalIgnoreCase))
        .Select(m => m.Config.ModId)
        .ToList();
}
