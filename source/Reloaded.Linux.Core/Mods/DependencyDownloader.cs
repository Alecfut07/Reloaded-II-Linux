using Reloaded.Mod.Loader.IO.Config;
using Reloaded.Mod.Loader.Update;
using Reloaded.Mod.Loader.Update.Interfaces;
using Reloaded.Mod.Loader.Update.Providers.Index;
using Reloaded.Mod.Loader.Update.Utilities.Nuget;

namespace Reloaded.Linux.Core.Mods;

/// <summary>Outcome of <see cref="DependencyDownloader.DownloadMissingAsync"/>.</summary>
/// <param name="Installed">Mod ids downloaded and installed.</param>
/// <param name="NotFound">Missing ids no source had, with the mods that need them.</param>
/// <param name="Errors">Download or lookup failures (e.g. offline), one line each.</param>
public sealed record DependencyDownloadResult(
    IReadOnlyList<string> Installed,
    IReadOnlyDictionary<string, IReadOnlyList<string>> NotFound,
    IReadOnlyList<string> Errors)
{
    /// <summary>Nothing left missing.</summary>
    public bool Complete => NotFound.Count == 0 && Errors.Count == 0;
}

/// <summary>
/// Downloads mods that installed mods depend on but that aren't installed, the way the Windows launcher does on
/// start (<c>Update.ResolveMissingPackagesAsync</c>): each missing id is looked up with the dependent mod's
/// <c>PluginData</c> on GitHub, the Reloaded NuGet feed and GameBanana, then the community index as a fallback. It
/// repeats until nothing new turns up, since a downloaded dependency can have dependencies of its own.
/// </summary>
public sealed class DependencyDownloader
{
    private readonly ModManager _mods;
    private readonly string _modsDir;
    private readonly IDependencyResolver _resolver;
    private readonly IDependencyResolver? _fallback;

    /// <summary>Uses the launcher's resolvers and the default Reloaded NuGet feed.</summary>
    public DependencyDownloader(ModManager mods, string modsDir)
        : this(mods, modsDir, DependencyResolverFactory.GetInstance(new AggregateNugetRepository(new LoaderConfig().NuGetFeeds)),
            new IndexDependencyResolver()) { }

    /// <summary>With specific resolvers (tests).</summary>
    public DependencyDownloader(ModManager mods, string modsDir, IDependencyResolver resolver, IDependencyResolver? fallback)
    {
        _mods = mods;
        _modsDir = modsDir;
        _resolver = resolver;
        _fallback = fallback;
    }

    /// <summary>
    /// Missing dependency id → ids of the installed mods that need it. Only mods in <paramref name="forMods"/>
    /// (and, transitively, installed dependencies of theirs) count; all installed mods when null.
    /// </summary>
    public Dictionary<string, List<ModConfig>> FindMissing(IEnumerable<string>? forMods = null)
    {
        var installed = _mods.All().ToDictionary(m => m.Config.ModId, m => m.Config, StringComparer.OrdinalIgnoreCase);
        IEnumerable<ModConfig> roots = forMods == null
            ? installed.Values
            : forMods.Select(id => installed.GetValueOrDefault(id)).OfType<ModConfig>();

        var missing = new Dictionary<string, List<ModConfig>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<ModConfig>(roots);
        while (queue.TryDequeue(out var mod))
        {
            if (!seen.Add(mod.ModId))
                continue;
            foreach (var dependency in mod.ModDependencies)
            {
                if (installed.TryGetValue(dependency, out var present))
                    queue.Enqueue(present);
                else
                    (missing.TryGetValue(dependency, out var list) ? list : missing[dependency] = []).Add(mod);
            }
        }
        return missing;
    }

    /// <summary>Finds and installs every missing dependency of <paramref name="forMods"/> (all mods when null).</summary>
    /// <param name="forMods">Mod ids whose dependencies to complete.</param>
    /// <param name="progress">Reports the id being downloaded and overall progress (0..1).</param>
    /// <param name="token">Cancels.</param>
    public async Task<DependencyDownloadResult> DownloadMissingAsync(IEnumerable<string>? forMods = null,
        IProgress<(string Item, double Progress)>? progress = null, CancellationToken token = default)
    {
        var roots = forMods?.ToList();
        var installedIds = new List<string>();
        var errors = new List<string>();
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<ModConfig>> missing;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            // Newly installed dependencies join the roots, so their own dependencies are found next round.
            missing = FindMissing(roots == null ? null : roots.Concat(installedIds));
            var toResolve = missing.Keys.Where(tried.Add).ToList();
            if (toResolve.Count == 0)
                break;

            var found = new List<IDownloadablePackage>();
            foreach (var id in toResolve)
            {
                progress?.Report(($"Looking for {id}", 0));
                var result = await ResolveAsync(id, missing[id], errors, token);
                found.AddRange(result);
            }

            for (var x = 0; x < found.Count; x++)
            {
                var package = found[x];
                var name = package.Name ?? package.Id ?? "a dependency";
                var slice = new Progress<double>(p => progress?.Report((name, (x + p) / found.Count)));
                try
                {
                    await package.DownloadAsync(_modsDir, slice, token);
                    if (package.Id != null)
                    {
                        installedIds.Add(package.Id);
                        _mods.ReapplyAddons([package.Id]);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    errors.Add($"Couldn't download {name}: {e.Message}");
                }
            }
        }

        var notFound = missing.ToDictionary(
            p => p.Key,
            p => (IReadOnlyList<string>)p.Value.Select(m => m.ModName).Distinct().ToList(),
            StringComparer.OrdinalIgnoreCase);
        return new DependencyDownloadResult(installedIds, notFound, errors);
    }

    private async Task<List<IDownloadablePackage>> ResolveAsync(string id, List<ModConfig> neededBy, List<string> errors, CancellationToken token)
    {
        // Each dependent mod's PluginData may say where its dependencies live (GitHub repo, GameBanana id, feed).
        var results = new List<ModDependencyResolveResult>();
        foreach (var mod in neededBy)
        {
            try
            {
                results.Add(await _resolver.ResolveAsync(id, mod.PluginData, token));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                results.Add(ModDependencyResolveResult.FromError(id, e, "Aggregate"));
            }
        }

        var combined = ModDependencyResolveResult.Combine(results);
        if (combined.FoundDependencies.Count == 0 && _fallback != null)
        {
            try
            {
                combined = ModDependencyResolveResult.Combine([combined, await _fallback.ResolveAsync(id, null, token)]);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                combined = ModDependencyResolveResult.Combine([combined, ModDependencyResolveResult.FromError(id, e, "Index")]);
            }
        }

        // Lookup errors only matter when nothing was found (one source failing while another has it is normal).
        if (combined.FoundDependencies.Count == 0)
            errors.AddRange(combined.Errors.Select(e => $"Looking up {e.PackageId} ({e.Resolver}): {e.Exception.Message}").Distinct());
        return combined.FoundDependencies.Where(p => p.Id == null || p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
    }
}
