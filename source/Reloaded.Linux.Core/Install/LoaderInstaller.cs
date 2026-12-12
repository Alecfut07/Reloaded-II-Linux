using Reloaded.Linux.Core.Mods;

namespace Reloaded.Linux.Core.Install;

/// <summary>A pinned Reloaded-II release: the loader, bootstrapper and ASI loader that run inside the prefix.</summary>
/// <param name="Version">Release tag.</param>
/// <param name="Url">Download URL of <c>Release.zip</c>.</param>
/// <param name="Sha256">Expected SHA-256 of <c>Release.zip</c> (hex).</param>
public sealed record LoaderRelease(string Version, string Url, string Sha256)
{
    /// <summary>
    /// Upstream Reloaded-II 1.31.0. This fork's loader code is identical to it (the fork's later commits are the
    /// changelog and workflows only) and the fork has no releases yet. Switch to the fork's own release when it has one.
    /// Digest from the GitHub release asset, re-checked on download.
    /// </summary>
    public static LoaderRelease Default { get; } = new(
        "1.31.0",
        "https://github.com/Reloaded-Project/Reloaded-II/releases/download/1.31.0/Release.zip",
        "c893da3ba8596d9266826bd5ca8aacd25fe3b53d09314324ab65c7b618a05f8c");
}

/// <summary>
/// Installs a <see cref="LoaderRelease"/> into <see cref="HostLayout.ReloadedDir"/> on the host. Every prefix points at
/// this one copy through <c>ReloadedII.json</c>, so it is installed once, not per game.
/// </summary>
public static class LoaderInstaller
{
    /// <summary>Marker recording which release is installed.</summary>
    public const string MarkerFileName = ".reloadedlinux-release";

    /// <summary>Whether <paramref name="release"/> is installed and complete.</summary>
    public static bool IsInstalled(HostLayout layout, LoaderRelease release)
    {
        var marker = Path.Combine(layout.ReloadedDir, MarkerFileName);
        return File.Exists(marker)
               && File.ReadAllText(marker).Trim() == $"{release.Version} {release.Sha256}"
               && MissingFiles(layout).Count == 0;
    }

    /// <summary>Files the loader, bootstrapper and our deployer need, relative to the Reloaded folder, that are missing.</summary>
    public static List<string> MissingFiles(HostLayout layout)
    {
        string[] required =
        [
            "Reloaded-II.exe",
            "Loader/x86/Reloaded.Mod.Loader.dll",
            "Loader/x86/Reloaded.Mod.Loader.runtimeconfig.json",
            "Loader/x86/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll",
            "Loader/x64/Reloaded.Mod.Loader.dll",
            "Loader/x64/Reloaded.Mod.Loader.runtimeconfig.json",
            "Loader/x64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll",
            "Loader/Asi/UltimateAsiLoader.7z",
        ];
        return required.Where(r => !File.Exists(Path.Combine(layout.ReloadedDir, r))).ToList();
    }

    /// <summary>
    /// Downloads, verifies and extracts <paramref name="release"/>, then swaps it in place of any older copy.
    /// A failed install leaves the previous copy untouched.
    /// </summary>
    public static async Task InstallAsync(HttpClient http, HostLayout layout, LoaderRelease release,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        Directory.CreateDirectory(layout.DataRoot);
        var work = Path.Combine(layout.DataRoot, ".download-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var zip = Path.Combine(work, "Release.zip");
            var staged = Path.Combine(work, "Reloaded");
            await VerifiedDownload.DownloadAsync(http, release.Url, zip, release.Sha256,
                progress == null ? null : new Progress<double>(p => progress.Report(p * 0.8)), token);
            await new SharpCompressExtractor().ExtractPackageAsync(zip, staged,
                progress == null ? null : new Progress<double>(p => progress.Report(0.8 + p * 0.2)), token);

            NormaliseLoaderFolders(staged);
            var missing = MissingFiles(new HostLayout(work));
            if (missing.Count > 0)
                throw new InvalidDataException($"Reloaded {release.Version} is missing: {string.Join(", ", missing)}");
            await File.WriteAllTextAsync(Path.Combine(staged, MarkerFileName), $"{release.Version} {release.Sha256}\n", token);

            var old = layout.ReloadedDir + ".old";
            if (Directory.Exists(old))
                Directory.Delete(old, recursive: true);
            if (Directory.Exists(layout.ReloadedDir))
                Directory.Move(layout.ReloadedDir, old);
            Directory.Move(staged, layout.ReloadedDir);
            if (Directory.Exists(old))
                Directory.Delete(old, recursive: true);
            progress?.Report(1);
        }
        finally
        {
            if (Directory.Exists(work))
                Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// Release.zip spells the folders <c>Loader/X86</c> and <c>Loader/X64</c>; Reloaded's own <c>Paths</c> use
    /// <c>x86</c>/<c>x64</c>. Wine doesn't care, but the host is case-sensitive, so rename to Reloaded's spelling.
    /// </summary>
    internal static void NormaliseLoaderFolders(string reloadedDir)
    {
        var loader = Path.Combine(reloadedDir, "Loader");
        if (!Directory.Exists(loader))
            return;
        foreach (var dir in Directory.EnumerateDirectories(loader))
        {
            var name = Path.GetFileName(dir);
            var lower = name.ToLowerInvariant();
            if (name == lower || lower is not ("x86" or "x64"))
                continue;
            var target = Path.Combine(loader, lower);
            var temp = Path.Combine(loader, lower + ".tmp-rename"); // two steps: case-only renames fail on case-insensitive filesystems
            Directory.Move(dir, temp);
            Directory.Move(temp, target);
        }
    }
}
