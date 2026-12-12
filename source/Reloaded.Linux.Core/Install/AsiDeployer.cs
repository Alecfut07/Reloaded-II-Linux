using SharpCompress.Archives;
using Reloaded.Linux.Core.Games;

namespace Reloaded.Linux.Core.Install;

/// <summary>Result of <see cref="AsiDeployer.Deploy"/>.</summary>
/// <param name="ProxyPath">Where Ultimate ASI Loader was written (e.g. <c>&lt;game&gt;/dsound.dll</c>).</param>
/// <param name="BootstrapperPath">Where the Reloaded bootstrapper was written as an <c>.asi</c> plugin.</param>
public sealed record AsiDeployment(string ProxyPath, string BootstrapperPath);

/// <summary>Thrown when a DLL with our proxy's name is already in the game folder and isn't ours.</summary>
public sealed class ForeignProxyException(string path)
    : Exception($"\"{System.IO.Path.GetFileName(path)}\" in the game folder isn't Reloaded's ASI loader. Back it up or choose another loader DLL.")
{
    /// <summary>The conflicting file.</summary>
    public string Path { get; } = path;
}

/// <summary>
/// Puts Ultimate ASI Loader (as a proxy DLL) and the Reloaded bootstrapper (as an <c>.asi</c>) next to the game exe,
/// so Steam can launch the exe directly with mods. Unlike the Windows launcher's <c>AsiLoaderDeployer</c>, an existing
/// <c>.asi</c> in the game folder (e.g. Sonic Heroes' WidescreenFix) is NOT taken to mean the loader is installed.
/// </summary>
public static class AsiDeployer
{
    /// <summary>Bootstrapper file name in the game folder.</summary>
    public const string BootstrapperAsiName = "Reloaded.Mod.Loader.Bootstrapper.asi";

    /// <summary>The release's Ultimate ASI Loader archive, relative to the Reloaded folder.</summary>
    public static string AsiLoaderArchive(HostLayout layout) => Path.Combine(layout.ReloadedDir, "Loader", "Asi", "UltimateAsiLoader.7z");

    /// <summary>The bootstrapper DLL for an architecture, inside the Reloaded folder.</summary>
    public static string BootstrapperDll(HostLayout layout, PeArchitecture arch) => Path.Combine(layout.ReloadedDir, "Loader",
        arch == PeArchitecture.X64 ? "x64" : "x86", "Bootstrapper", "Reloaded.Mod.Loader.Bootstrapper.dll");

    /// <summary>
    /// Deploys for the exe at <paramref name="exePath"/>. Overwrites our own earlier deployment; refuses to overwrite
    /// a foreign DLL of the same name.
    /// </summary>
    /// <exception cref="ForeignProxyException">The proxy name is taken by a file that isn't our ASI loader.</exception>
    public static AsiDeployment Deploy(string exePath, PeArchitecture arch, string proxy, HostLayout layout)
    {
        if (arch is not (PeArchitecture.X86 or PeArchitecture.X64))
            throw new NotSupportedException("Only x86 and x64 games are supported.");

        var gameDir = Path.GetDirectoryName(exePath)!;
        var loaderBytes = ReadAsiLoader(layout, arch);
        var proxyPath = FindCaseInsensitive(gameDir, proxy + ".dll") ?? Path.Combine(gameDir, proxy + ".dll");
        if (File.Exists(proxyPath) && !File.ReadAllBytes(proxyPath).AsSpan().SequenceEqual(loaderBytes))
            throw new ForeignProxyException(proxyPath);

        var bootstrapperPath = Path.Combine(gameDir, BootstrapperAsiName);
        File.Copy(BootstrapperDll(layout, arch), bootstrapperPath, overwrite: true);
        File.WriteAllBytes(proxyPath, loaderBytes);
        return new AsiDeployment(proxyPath, bootstrapperPath);
    }

    /// <summary>
    /// Removes our proxy and bootstrapper from the game folder. A same-named DLL that isn't ours is left alone.
    /// Returns the files removed.
    /// </summary>
    public static List<string> Remove(string exePath, PeArchitecture arch, string proxy, HostLayout layout)
    {
        var removed = new List<string>();
        var gameDir = Path.GetDirectoryName(exePath)!;
        var proxyPath = FindCaseInsensitive(gameDir, proxy + ".dll");
        if (proxyPath != null && File.Exists(AsiLoaderArchive(layout)) &&
            File.ReadAllBytes(proxyPath).AsSpan().SequenceEqual(ReadAsiLoader(layout, arch)))
        {
            File.Delete(proxyPath);
            removed.Add(proxyPath);
        }

        var bootstrapperPath = Path.Combine(gameDir, BootstrapperAsiName);
        if (File.Exists(bootstrapperPath))
        {
            File.Delete(bootstrapperPath);
            removed.Add(bootstrapperPath);
        }
        return removed;
    }

    private static byte[] ReadAsiLoader(HostLayout layout, PeArchitecture arch)
    {
        var name = arch == PeArchitecture.X64 ? "ASILoader64.dll" : "ASILoader32.dll";
        using var archive = ArchiveFactory.OpenArchive(AsiLoaderArchive(layout));
        var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory &&
            string.Equals(Path.GetFileName(e.Key?.Replace('\\', '/')), name, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"{name} not found in {AsiLoaderArchive(layout)}.");
        using var stream = entry.OpenEntryStream();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>SteamOS is case-sensitive but Windows games aren't: find <paramref name="name"/> in any case.</summary>
    internal static string? FindCaseInsensitive(string dir, string name) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase))
            : null;
}
