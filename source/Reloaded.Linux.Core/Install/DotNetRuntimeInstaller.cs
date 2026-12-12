using System.Text.Json;
using Reloaded.Linux.Core.Games;
using Reloaded.Linux.Core.Mods;

namespace Reloaded.Linux.Core.Install;

/// <summary>A downloadable runtime archive from Microsoft's release metadata.</summary>
/// <param name="Name">File name, e.g. <c>dotnet-runtime-9.0.23-win-x86.zip</c>.</param>
/// <param name="Url">Download URL.</param>
/// <param name="Sha512">Expected SHA-512 (hex), from the metadata.</param>
public sealed record RuntimeArchive(string Name, string Url, string Sha512);

/// <summary>
/// Installs the Windows .NET runtime the Reloaded loader needs into a Proton prefix, by extracting Microsoft's
/// <b>zip</b> packages (no installer runs). The loader needs both <c>Microsoft.NETCore.App</c> (with
/// <c>dotnet.exe</c> and <c>host/fxr</c>, from the <c>dotnet-runtime</c> zip) and <c>Microsoft.WindowsDesktop.App</c>
/// (from the <c>windowsdesktop-runtime</c> zip, which contains only that framework).
/// </summary>
public static class DotNetRuntimeInstaller
{
    /// <summary>The release channel the loader targets (<c>net9.0</c>, <c>rollForward: Minor</c>).</summary>
    public const string Channel = "9.0";

    /// <summary>Lowest patch the 1.31.0 loader's runtimeconfig accepts.</summary>
    public static readonly Version MinimumVersion = new(9, 0, 8);

    /// <summary>Release metadata for <see cref="Channel"/>.</summary>
    public static string MetadataUrl(string channel = Channel) =>
        $"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json";

    /// <summary>
    /// The dotnet root nethost looks in by default: <c>C:\Program Files (x86)\dotnet</c> for a 32-bit process in a
    /// 64-bit prefix, <c>C:\Program Files\dotnet</c> for a 64-bit one.
    /// </summary>
    public static string DotNetRoot(string prefixPfxDir, PeArchitecture arch) => Path.Combine(prefixPfxDir, "drive_c",
        arch == PeArchitecture.X64 ? "Program Files" : "Program Files (x86)", "dotnet");

    /// <summary>The <c>dotnet-runtime</c> and <c>windowsdesktop-runtime</c> zips of the newest release in the metadata.</summary>
    public static (string Version, List<RuntimeArchive> Archives) SelectArchives(string releasesJson, PeArchitecture arch)
    {
        var rid = arch switch
        {
            PeArchitecture.X86 => "win-x86",
            PeArchitecture.X64 => "win-x64",
            _ => throw new NotSupportedException("Only x86 and x64 games are supported."),
        };
        using var doc = JsonDocument.Parse(releasesJson);
        var release = doc.RootElement.GetProperty("releases")[0];
        var version = release.GetProperty("release-version").GetString()!;

        var archives = new List<RuntimeArchive>();
        foreach (var component in new[] { "runtime", "windowsdesktop" })
        {
            var file = release.GetProperty(component).GetProperty("files").EnumerateArray().FirstOrDefault(f =>
                f.GetProperty("rid").GetString() == rid && f.GetProperty("name").GetString()!.EndsWith(".zip", StringComparison.Ordinal));
            if (file.ValueKind == JsonValueKind.Undefined)
                throw new InvalidDataException($".NET {version} has no {component} zip for {rid}.");
            var url = file.GetProperty("url").GetString()!;
            archives.Add(new RuntimeArchive(Path.GetFileName(new Uri(url).AbsolutePath), url, file.GetProperty("hash").GetString()!));
        }
        return (version, archives);
    }

    /// <summary>Whether a usable runtime (both frameworks, at least <see cref="MinimumVersion"/> in 9.x, plus hostfxr) is installed.</summary>
    public static bool IsInstalled(string prefixPfxDir, PeArchitecture arch)
    {
        var root = DotNetRoot(prefixPfxDir, arch);
        bool HasFramework(string name) =>
            Directory.Exists(Path.Combine(root, "shared", name)) &&
            Directory.EnumerateDirectories(Path.Combine(root, "shared", name))
                .Select(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : null)
                .Any(v => v != null && v.Major == MinimumVersion.Major && v >= MinimumVersion);
        var hasFxr = Directory.Exists(Path.Combine(root, "host", "fxr")) &&
                     Directory.EnumerateFiles(Path.Combine(root, "host", "fxr"), "hostfxr.dll", SearchOption.AllDirectories).Any();
        return hasFxr && HasFramework("Microsoft.NETCore.App") && HasFramework("Microsoft.WindowsDesktop.App");
    }

    /// <summary>Downloads (verified) and extracts both runtime zips into the prefix. Returns the installed version.</summary>
    public static async Task<string> InstallAsync(HttpClient http, string prefixPfxDir, PeArchitecture arch, string workDir,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        var json = await http.GetStringAsync(MetadataUrl(), token);
        var (version, archives) = SelectArchives(json, arch);
        var root = DotNetRoot(prefixPfxDir, arch);

        Directory.CreateDirectory(workDir);
        for (var x = 0; x < archives.Count; x++)
        {
            var archive = archives[x];
            var slice = 1.0 / archives.Count;
            var offset = x * slice;
            var zip = Path.Combine(workDir, archive.Name);
            try
            {
                await VerifiedDownload.DownloadAsync(http, archive.Url, zip, archive.Sha512,
                    progress == null ? null : new Progress<double>(p => progress.Report(offset + p * slice * 0.8)), token);
                await new SharpCompressExtractor().ExtractPackageAsync(zip, root,
                    progress == null ? null : new Progress<double>(p => progress.Report(offset + slice * (0.8 + p * 0.2))), token);
            }
            finally
            {
                File.Delete(zip);
            }
        }

        if (!IsInstalled(prefixPfxDir, arch))
            throw new InvalidDataException($".NET {version} was extracted but is incomplete in {root}.");
        progress?.Report(1);
        return version;
    }
}
