using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Core.Setup;

/// <summary>
/// The Steam library entry that opens this app, so it can be used in Steam Deck Game Mode. It is a native shortcut
/// (no Proton). Installed as a Flatpak it runs <c>/usr/bin/flatpak run &lt;app id&gt;</c>; otherwise it runs this
/// executable directly (development builds).
/// </summary>
public static class ManagerEntry
{
    /// <summary>The Flatpak application id.</summary>
    public const string FlatpakAppId = "io.github.Alecfut07.ReloadedIILinux";

    /// <summary>Name in the Steam library.</summary>
    public const string Name = "Reloaded-II Linux";

    /// <summary>The shortcut for how this app is installed.</summary>
    /// <param name="inFlatpak">Running inside the Flatpak sandbox.</param>
    /// <param name="processPath">This executable, used outside Flatpak.</param>
    /// <param name="home">Start-in folder.</param>
    public static Shortcut For(bool inFlatpak, string processPath, string home) => inFlatpak
        ? new Shortcut(Name, "/usr/bin/flatpak", home, $"run {FlatpakAppId}")
        : new Shortcut(Name, processPath, Path.GetDirectoryName(processPath)!);

    /// <summary>Whether <paramref name="account"/>'s library already has an entry that opens this app.</summary>
    public static bool IsPresent(SteamInstall steam, uint account, Shortcut expected) =>
        steam.ListShortcuts(account).Any(s =>
            s.AppId == expected.AppId ||
            s.LaunchOptions.Contains(FlatpakAppId, StringComparison.Ordinal) ||
            s.ExeField == expected.ExeField && s.LaunchOptions == expected.LaunchOptions);

    /// <summary>Adds the entry, closing Steam around the write and restarting it if it was running.</summary>
    public static async Task<uint> AddAsync(SteamInstall steam, ISteamControl control, uint account, Shortcut entry, CancellationToken token = default)
    {
        var wasRunning = await control.CloseAsync(token);
        try
        {
            return steam.AddNativeShortcut(account, entry);
        }
        finally
        {
            if (wasRunning)
                control.Start();
        }
    }
}
