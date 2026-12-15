namespace Reloaded.Linux.Core.Profiles;

/// <summary>Writes a profile's <see cref="GameProfile.DefaultFiles"/> and recognises them untouched.</summary>
public static class DefaultFiles
{
    /// <summary>
    /// Writes each default file under <paramref name="appDataDir"/> unless a file already exists there.
    /// Safe to call before Proton has created the prefix: it builds the rest around these files.
    /// </summary>
    /// <returns>Each file's full path and whether it was written.</returns>
    public static List<(string Path, bool Written)> WriteIfMissing(GameProfile profile, ProfileStore store, string appDataDir)
    {
        var results = new List<(string, bool)>();
        foreach (var file in profile.DefaultFiles)
        {
            var path = Path.Combine(appDataDir, file.Path);
            if (File.Exists(path))
            {
                results.Add((path, false));
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, store.ReadResource(file.Resource));
            File.Move(temp, path, overwrite: false);
            results.Add((path, true));
        }
        return results;
    }

    /// <summary>
    /// True when <paramref name="saveDir"/> (a <see cref="GameProfile.SaveDirs"/> entry under
    /// <paramref name="appDataDir"/>) holds nothing but untouched default files, so it needs no backup.
    /// Mirrors sh-pc-installer's <c>only_default_ini</c>. A missing folder is not "only defaults".
    /// </summary>
    public static bool IsOnlyDefaults(GameProfile profile, ProfileStore store, string appDataDir, string saveDir)
    {
        var dir = Path.Combine(appDataDir, saveDir);
        if (!Directory.Exists(dir))
            return false;

        var entries = Directory.EnumerateFileSystemEntries(dir).ToList();
        if (entries.Count == 0)
            return false;

        foreach (var entry in entries)
        {
            if (!File.Exists(entry))
                return false; // A subfolder: the game wrote something.

            var match = profile.DefaultFiles.FirstOrDefault(f =>
                Path.GetFullPath(Path.Combine(appDataDir, f.Path)) == Path.GetFullPath(entry));
            if (match == null || !File.ReadAllBytes(entry).AsSpan().SequenceEqual(store.ReadResource(match.Resource)))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Writes the profile's <see cref="GameProfile.ModDefaultFiles"/> for installed mods into their user config
    /// folders, never over an existing file. Returns the entries written.
    /// </summary>
    public static List<ModDefaultFile> WriteModFilesIfMissing(GameProfile profile, ProfileStore store, string modUserConfigDir,
        IEnumerable<string> installedModIds)
    {
        var installed = new HashSet<string>(installedModIds, StringComparer.OrdinalIgnoreCase);
        var written = new List<ModDefaultFile>();
        foreach (var file in profile.ModDefaultFiles.Where(f => installed.Contains(f.ModId)))
        {
            var path = Path.Combine(modUserConfigDir, Reloaded.Mod.Loader.IO.Utility.IOEx.ForceValidFilePath(file.ModId), file.Path);
            if (File.Exists(path))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, store.ReadResource(file.Resource));
            File.Move(temp, path, overwrite: false);
            written.Add(file);
        }
        return written;
    }
}
