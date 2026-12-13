using System.Text.Json;

namespace Reloaded.Linux.Core.Install;

/// <summary>
/// Host-side folders shared by every game's prefix (see the plan: everything but the minimum lives outside the prefix).
/// </summary>
/// <param name="DataRoot">E.g. <c>~/.local/share/ReloadedIILinux</c>.</param>
public sealed record HostLayout(string DataRoot)
{
    /// <summary>The extracted Reloaded release (the "launcher folder": <c>Reloaded-II.exe</c>, <c>Loader/</c>).</summary>
    public string ReloadedDir => Path.Combine(DataRoot, "Reloaded");
    /// <summary>Shared mods.</summary>
    public string ModsDir => Path.Combine(DataRoot, "Mods");
    /// <summary>Per-game <c>AppConfig.json</c> folders.</summary>
    public string AppsDir => Path.Combine(DataRoot, "Apps");
    /// <summary>Mod user configs.</summary>
    public string ModUserConfigDir => Path.Combine(DataRoot, "User", "Mods");
    /// <summary>Misc configs.</summary>
    public string MiscConfigDir => Path.Combine(DataRoot, "User", "Misc");
    /// <summary>Loader plugins.</summary>
    public string PluginsDir => Path.Combine(DataRoot, "Plugins");
    /// <summary>Add-ons applied to mods, kept so they survive a mod's reinstall (see <c>AddonStore</c>).</summary>
    public string AddonsDir => Path.Combine(DataRoot, "Addons");
    /// <summary>Save backups, per AppId and UTC date.</summary>
    public string SavesBackupDir => Path.Combine(DataRoot, "Saves");
    /// <summary>User/community game profiles that override the embedded ones.</summary>
    public string ProfilesDir => Path.Combine(DataRoot, "Profiles");

    /// <summary><c>~/.local/share/ReloadedIILinux</c> on the host. Uses <c>$HOME</c>, not <c>$XDG_DATA_HOME</c>,
    /// because inside Flatpak the latter points into the sandbox, which Proton can't see.</summary>
    public static HostLayout Default(string? home = null) =>
        new(Path.Combine(home ?? Environment.GetEnvironmentVariable("HOME") ?? "/", ".local", "share", "ReloadedIILinux"));
}

/// <summary>
/// Writes <c>%APPDATA%\Reloaded-Mod-Loader-II\ReloadedII.json</c> inside a prefix, pointing the loader at the host
/// folders through <c>Z:\</c>. We own this file and write it with a plain serializer: never round-trip it through
/// <c>LoaderConfig.SanitizeConfig</c> on Linux, which would reset every Windows path (they don't exist on the host).
/// </summary>
public static class LoaderConfigWriter
{
    /// <summary>Folder under <c>%APPDATA%</c>; the C++ bootstrapper hard-codes it.</summary>
    public const string ConfigFolderName = "Reloaded-Mod-Loader-II";

    /// <summary>File name; the C++ bootstrapper hard-codes it.</summary>
    public const string FileName = "ReloadedII.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Path of the config inside a prefix's <c>%APPDATA%</c>.</summary>
    public static string PathIn(string appDataDir) => Path.Combine(appDataDir, ConfigFolderName, FileName);

    /// <summary>
    /// Writes the config. Property names match <c>LoaderConfig</c>, including the ones the native bootstrapper reads
    /// (<c>LoaderPath32</c>, <c>LoaderPath64</c>, <c>LauncherPath</c>). Fields we don't set keep the loader's defaults.
    /// Existing values we don't own (e.g. NuGet feeds) are preserved.
    /// </summary>
    public static string Write(string appDataDir, HostLayout layout)
    {
        var path = PathIn(appDataDir);
        Dictionary<string, JsonElement> existing = [];
        if (File.Exists(path))
        {
            try { existing = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllBytes(path)) ?? []; }
            catch (JsonException) { } // a damaged file is replaced
        }

        var loader = Path.Combine(layout.ReloadedDir, "Loader");
        var ours = new Dictionary<string, object>
        {
            ["LoaderPath32"] = WinePath.FromHost(Path.Combine(loader, "x86", "Reloaded.Mod.Loader.dll")),
            ["LoaderPath64"] = WinePath.FromHost(Path.Combine(loader, "x64", "Reloaded.Mod.Loader.dll")),
            ["LauncherPath"] = WinePath.FromHost(Path.Combine(layout.ReloadedDir, "Reloaded-II.exe")),
            ["Bootstrapper32Path"] = WinePath.FromHost(Path.Combine(loader, "x86", "Bootstrapper", "Reloaded.Mod.Loader.Bootstrapper.dll")),
            ["Bootstrapper64Path"] = WinePath.FromHost(Path.Combine(loader, "x64", "Bootstrapper", "Reloaded.Mod.Loader.Bootstrapper.dll")),
            ["ApplicationConfigDirectory"] = WinePath.FromHost(layout.AppsDir),
            ["ModConfigDirectory"] = WinePath.FromHost(layout.ModsDir),
            ["ModUserConfigDirectory"] = WinePath.FromHost(layout.ModUserConfigDir),
            ["MiscConfigDirectory"] = WinePath.FromHost(layout.MiscConfigDir),
            ["PluginConfigDirectory"] = WinePath.FromHost(layout.PluginsDir),
            ["FirstLaunch"] = false,
            // A console window steals focus from the game under gamescope (Game Mode).
            ["ShowConsole"] = false,
            // We already run under Wine on purpose.
            ["SkipWineLaunchWarning"] = true,
        };

        var merged = new Dictionary<string, object>();
        foreach (var (key, value) in existing)
            merged[key] = value;
        foreach (var (key, value) in ours)
            merged[key] = value;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".partial";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(merged, Options));
        File.Move(temp, path, overwrite: true);
        return path;
    }
}
