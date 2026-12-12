using Reloaded.Linux.Core.Profiles;

namespace Reloaded.Linux.Core.Saves;

/// <summary>
/// Copies a game's save folders out of its Proton prefix before anything deletes or rebuilds the prefix.
/// Removing a non-Steam shortcut in Steam deletes the whole prefix, saves included (verified twice on a Deck by
/// sh-pc-installer), so this must run first.
/// </summary>
public static class SaveBackup
{
    /// <summary>
    /// Copies each of <paramref name="profile"/>'s <c>saveDirs</c> under <paramref name="appDataDir"/> to
    /// <c>&lt;backupRoot&gt;/&lt;AppId&gt;/&lt;UTC time&gt;/</c>. Skips folders that are missing or hold only untouched
    /// default files (e.g. a never-launched game's default <c>sonic_h.ini</c>). Returns the backup folder, or null
    /// when there was nothing to keep.
    /// </summary>
    public static string? Backup(GameProfile profile, ProfileStore store, string appDataDir, string backupRoot, DateTime utcNow)
    {
        var toCopy = profile.SaveDirs
            .Where(d => Directory.Exists(Path.Combine(appDataDir, d)) && !DefaultFiles.IsOnlyDefaults(profile, store, appDataDir, d))
            .ToList();
        if (toCopy.Count == 0)
            return null;

        var target = Path.Combine(backupRoot, profile.AppId, utcNow.ToString("yyyy-MM-dd'T'HHmmss'Z'"));
        foreach (var dir in toCopy)
            CopyTree(Path.Combine(appDataDir, dir), Path.Combine(target, dir));
        return target;
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            // Don't follow links out of the prefix.
            if (new DirectoryInfo(dir).LinkTarget != null)
                continue;
            CopyTree(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
    }
}
