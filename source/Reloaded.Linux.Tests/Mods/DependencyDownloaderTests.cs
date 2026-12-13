using System.ComponentModel;
using NuGet.Versioning;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Mod.Loader.Update.Interfaces;
using Reloaded.Mod.Loader.Update.Structures;

namespace Reloaded.Linux.Tests.Mods;

/// <summary>A package that "downloads" by writing a ModConfig.json, like a real one extracting into the Mods folder.</summary>
internal sealed class FakePackage(string id, params string[] dependencies) : IDownloadablePackage
{
    public string Name => id + " (name)";
    public string Source => "Fake";
    public string? Id => id;
    public string? Authors => null;
    public Submitter? Submitter => null;
    public string? Description => null;
    public NuGetVersion? Version => new(1, 0, 0);
    public long? FileSize => null;
    public string? MarkdownReadme => null;
    public DownloadableImage[]? Images => null;
    public Uri? ProjectUri => null;
    public long? LikeCount => null;
    public long? ViewCount => null;
    public long? DownloadCount => null;
    public DateTime? Published => null;
    public string? Changelog => null;
    public string[]? Tags { get; set; }
#pragma warning disable CS0067
    public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067

    public Task<string> DownloadAsync(string packageFolder, IProgress<double>? progress, CancellationToken token = default)
    {
        var folder = Path.Combine(packageFolder, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ModConfig.json"),
            $$"""{ "ModId": "{{id}}", "ModName": "{{id}}", "ModDependencies": [{{string.Join(",", dependencies.Select(d => $"\"{d}\""))}}] }""");
        progress?.Report(1);
        return Task.FromResult(folder);
    }
}

/// <summary>Resolves from a fixed catalogue; records the PluginData it was given.</summary>
internal sealed class FakeResolver(Dictionary<string, FakePackage> catalogue, bool fail = false) : IDependencyResolver
{
    public List<(string Id, Dictionary<string, object>? PluginData)> Calls { get; } = [];

    public Task<ModDependencyResolveResult> ResolveAsync(string packageId, Dictionary<string, object>? pluginData = null, CancellationToken token = default)
    {
        Calls.Add((packageId, pluginData));
        if (fail)
            throw new HttpRequestException("offline");
        var result = new ModDependencyResolveResult();
        if (catalogue.TryGetValue(packageId, out var package))
            result.FoundDependencies.Add(package);
        else
            result.NotFoundDependencies.Add(packageId);
        return Task.FromResult(result);
    }
}

public sealed class DependencyDownloaderTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-deps-").FullName;
    private readonly HostLayout _layout;
    private readonly ModManager _mods;

    public DependencyDownloaderTests()
    {
        _layout = new HostLayout(Path.Combine(_tmp, "data"));
        _mods = new ModManager(_layout);
    }

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private void Installed(string id, params string[] deps) => new FakePackage(id, deps).DownloadAsync(_layout.ModsDir, null);

    [Fact]
    public async Task DownloadsMissingDependenciesAndTheirsUntilComplete()
    {
        // Arrange: SH:FE needs hooks and the Heroes ONE emulator, which itself needs the FEF base mod
        Installed("sonicheroes.utils.fixededition", "reloaded.sharedlib.hooks", "reloaded.universal.fileemulationframework.heroes.one");
        Installed("unrelated.mod", "never.found");
        var resolver = new FakeResolver(new()
        {
            ["reloaded.sharedlib.hooks"] = new("reloaded.sharedlib.hooks"),
            ["reloaded.universal.fileemulationframework.heroes.one"] = new("reloaded.universal.fileemulationframework.heroes.one", "reloaded.universal.fileemulationframework"),
            ["reloaded.universal.fileemulationframework"] = new("reloaded.universal.fileemulationframework"),
        });
        var downloader = new DependencyDownloader(_mods, _layout.ModsDir, resolver, fallback: null);

        // Act: only for SH:FE
        var result = await downloader.DownloadMissingAsync(["sonicheroes.utils.fixededition"]);

        // Assert
        Assert.True(result.Complete);
        Assert.Equal(["reloaded.sharedlib.hooks", "reloaded.universal.fileemulationframework.heroes.one", "reloaded.universal.fileemulationframework"], result.Installed);
        Assert.Empty(downloader.FindMissing(["sonicheroes.utils.fixededition"]));
        Assert.DoesNotContain(resolver.Calls, c => c.Id == "never.found"); // not asked for
        Assert.Equal(["never.found"], downloader.FindMissing().Keys);
    }

    [Fact]
    public async Task ReportsWhatNoSourceHasAndFallsBackToTheIndex()
    {
        // Arrange
        Installed("heroes.graphics", "reloaded.sharedlib.hooks", "made.up.dependency");
        var resolver = new FakeResolver([]);
        var index = new FakeResolver(new() { ["reloaded.sharedlib.hooks"] = new("reloaded.sharedlib.hooks") });
        var downloader = new DependencyDownloader(_mods, _layout.ModsDir, resolver, index);

        // Act
        var result = await downloader.DownloadMissingAsync();

        // Assert
        Assert.Equal(["reloaded.sharedlib.hooks"], result.Installed);
        Assert.Equal(["heroes.graphics"], result.NotFound["made.up.dependency"]);
        Assert.False(result.Complete);
    }

    [Fact]
    public async Task OfflineIsAnErrorNotACrash()
    {
        // Arrange
        Installed("heroes.graphics", "reloaded.sharedlib.hooks");
        var downloader = new DependencyDownloader(_mods, _layout.ModsDir, new FakeResolver([], fail: true), fallback: null);

        // Act
        var result = await downloader.DownloadMissingAsync();

        // Assert
        Assert.Empty(result.Installed);
        Assert.Contains("offline", Assert.Single(result.Errors));
        Assert.Contains("reloaded.sharedlib.hooks", result.NotFound.Keys);
    }
}
