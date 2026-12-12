using System.Text.Json;
using Reloaded.Mod.Loader.IO.Config;

namespace Reloaded.Linux.Core.Install;

/// <summary>
/// Writes <c>Apps/&lt;AppId&gt;/AppConfig.json</c> on the host. The loader inside Proton finds it through
/// <c>ReloadedII.json</c>'s <c>ApplicationConfigDirectory</c> and matches the running game by <c>AppLocation</c>
/// (a <c>Z:\</c> path), falling back to <c>AppId</c>. Mod choices (<c>EnabledMods</c>, <c>SortedMods</c>) already in
/// the file are kept.
/// </summary>
public static class AppConfigWriter
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Path of a game's config.</summary>
    public static string PathFor(HostLayout layout, string appId) =>
        Path.Combine(layout.AppsDir, appId, ApplicationConfig.ConfigFileName);

    /// <summary>Reads a game's config, or null when there is none.</summary>
    public static ApplicationConfig? Read(HostLayout layout, string appId)
    {
        var path = PathFor(layout, appId);
        return File.Exists(path) ? JsonSerializer.Deserialize<ApplicationConfig>(File.ReadAllBytes(path)) : null;
    }

    /// <summary>Creates or updates the game's config. Returns its path.</summary>
    public static string Write(HostLayout layout, string appId, string appName, string exePath, string? appArguments)
    {
        var config = Read(layout, appId) ?? new ApplicationConfig { EnabledMods = [], SortedMods = [] };
        config.AppId = appId;
        config.AppName = appName;
        config.AppLocation = WinePath.FromHost(exePath);
        config.WorkingDirectory = WinePath.FromHost(Path.GetDirectoryName(exePath)!);
        config.AppArguments = appArguments ?? "";
        config.EnabledMods ??= [];
        config.SortedMods ??= [];
        return Save(layout, config);
    }

    /// <summary>Writes <paramref name="config"/> atomically.</summary>
    public static string Save(HostLayout layout, ApplicationConfig config)
    {
        var path = PathFor(layout, config.AppId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".partial";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(config, Options));
        File.Move(temp, path, overwrite: true);
        return path;
    }
}
