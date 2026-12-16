using Reloaded.Linux.Core.Games;

namespace Reloaded.Linux.Core.Install;

/// <summary>
/// Chooses the DLL name Ultimate ASI Loader is deployed as. The game must import it (so Windows loads it from
/// the game folder), and under Proton it must not be a DLL that DXVK/vkd3d supply, or we'd replace the renderer.
/// </summary>
public static class ProxySelector
{
    /// <summary>Proxy names Ultimate ASI Loader supports for 32-bit games (from <c>AsiLoaderDeployer</c>).</summary>
    public static readonly IReadOnlyList<string> Supported32 =
        ["version", "winmm", "wininet", "vorbisFile", "msvfw32", "msacm32", "xlive", "dsound", "dinput8", "dinput", "ddraw", "d3d11", "d3d9", "d3d8"];

    /// <summary>Proxy names Ultimate ASI Loader supports for 64-bit games.</summary>
    public static readonly IReadOnlyList<string> Supported64 = ["version", "winmm", "wininet", "dsound", "dinput8"];

    /// <summary>Supplied by DXVK or vkd3d-proton in Proton; never deploy over them.</summary>
    public static readonly IReadOnlySet<string> ProvidedByProton =
        new HashSet<string>(["d3d8", "d3d9", "d3d10", "d3d10_1", "d3d10core", "d3d11", "d3d12", "d3d12core", "dxgi"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Preferred order on Proton: audio/system DLLs that Wine builds in and that rarely ship with games.</summary>
    private static readonly string[] Preferred = ["dsound", "winmm", "version", "dinput8"];

    /// <summary>
    /// The proxy candidates for an exe, best first. <paramref name="pinned"/> (from a game profile) goes first when
    /// supported and imported. Empty when none fits: mod loading can't be set up for that exe this way.
    /// </summary>
    /// <param name="imports">DLL names the exe imports (any case, with or without <c>.dll</c>).</param>
    /// <param name="architecture">The exe's architecture.</param>
    /// <param name="pinned">Profile's <c>preferredProxy</c>, if any.</param>
    /// <param name="avoid">Profile's <c>avoidProxies</c>: names that break the game; listed last, as a last resort.</param>
    public static List<string> Candidates(IEnumerable<string> imports, PeArchitecture architecture, string? pinned = null,
        IEnumerable<string>? avoid = null)
    {
        var supported = architecture switch
        {
            PeArchitecture.X86 => Supported32,
            PeArchitecture.X64 => Supported64,
            _ => [],
        };
        var imported = new HashSet<string>(imports.Select(StripDll), StringComparer.OrdinalIgnoreCase);
        var usable = supported.Where(n => imported.Contains(n) && !ProvidedByProton.Contains(n)).ToList();

        var ordered = new List<string>();
        if (pinned != null && usable.Contains(StripDll(pinned), StringComparer.OrdinalIgnoreCase))
            ordered.Add(usable.First(n => n.Equals(StripDll(pinned), StringComparison.OrdinalIgnoreCase)));
        foreach (var name in Preferred.Concat(usable))
            if (usable.Contains(name) && !ordered.Contains(name))
                ordered.Add(name);
        var avoided = new HashSet<string>((avoid ?? []).Select(StripDll), StringComparer.OrdinalIgnoreCase);
        return ordered.OrderBy(avoided.Contains).ToList();
    }

    /// <summary>
    /// The <c>WINEDLLOVERRIDES</c> launch options that make Wine load our proxy (and any other game-folder DLLs in
    /// <paramref name="otherDlls"/>, e.g. a DirectSound wrapper) instead of its builtins.
    /// </summary>
    public static string LaunchOptions(string proxy, string? extra = null, IEnumerable<string>? otherDlls = null)
    {
        var names = new List<string> { StripDll(proxy).ToLowerInvariant() };
        foreach (var dll in otherDlls ?? [])
            if (!names.Contains(StripDll(dll).ToLowerInvariant()))
                names.Add(StripDll(dll).ToLowerInvariant());
        var options = $"WINEDLLOVERRIDES=\"{string.Join(';', names.Select(n => n + "=n,b"))}\"";
        if (!string.IsNullOrWhiteSpace(extra))
            options += " " + extra.Trim();
        return options + " %command%";
    }

    internal static string StripDll(string name) =>
        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
