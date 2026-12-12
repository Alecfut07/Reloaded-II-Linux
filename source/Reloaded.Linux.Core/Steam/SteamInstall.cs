namespace Reloaded.Linux.Core.Steam;

/// <summary>A Steam account that has signed in on this computer.</summary>
/// <param name="Id">The 32-bit id that names <c>userdata/&lt;id&gt;</c>.</param>
/// <param name="Name">Persona or account name, may be empty.</param>
/// <param name="MostRecent">Whether <c>loginusers.vdf</c> marks it <c>MostRecent</c>.</param>
public sealed record SteamAccount(uint Id, string Name, bool MostRecent);

/// <summary>Why an account could not be chosen automatically.</summary>
public sealed class AccountChoiceException(string message, IReadOnlyList<SteamAccount> accounts) : Exception(message)
{
    /// <summary>The accounts to offer the user, if several.</summary>
    public IReadOnlyList<SteamAccount> Accounts { get; } = accounts;
}

/// <summary>Thrown when a Steam file would be written while Steam is running (it would overwrite our change on exit).</summary>
public sealed class SteamRunningException() : Exception("Steam is running. Close Steam before changing its library.");

/// <summary>
/// A Steam installation on disk: paths, accounts, compatibility tools, and the
/// shortcut + <c>CompatToolMapping</c> writes. Mirrors sh-pc-installer's <c>shdeck::steam::Steam</c>.
/// </summary>
public sealed class SteamInstall
{
    /// <summary>Offset between a 64-bit Steam id and the 32-bit account id used in <c>userdata/</c>.</summary>
    private const ulong SteamId64Base = 76_561_197_960_265_728;

    /// <summary>The priority Steam writes for a tool the user chose per game.</summary>
    private const string UserPriority = "250";

    private static readonly string[] CompatPath = ["InstallConfigStore", "Software", "Valve", "Steam", "CompatToolMapping"];

    /// <summary>Suffix of the copy made before a Steam file is replaced.</summary>
    public const string BackupSuffix = ".reloadedlinux-bak";

    private readonly Func<bool> _isSteamRunning;

    /// <summary>The folder holding <c>steamapps/</c>.</summary>
    public string Root { get; }

    /// <param name="root">The folder holding <c>steamapps/</c>.</param>
    /// <param name="isSteamRunning">Guard checked before every write. Defaults to <see cref="SteamProcess.IsRunning"/>.</param>
    public SteamInstall(string root, Func<bool>? isSteamRunning = null)
    {
        Root = root;
        _isSteamRunning = isSteamRunning ?? SteamProcess.IsRunning;
    }

    /// <summary>
    /// Finds the user's Steam: <c>~/.local/share/Steam</c> (SteamOS), <c>~/.steam/steam</c>, <c>~/.steam/root</c>,
    /// or the Flatpak's <c>~/.var/app/com.valvesoftware.Steam/.local/share/Steam</c>.
    /// </summary>
    public static SteamInstall? Find(string? home = null)
    {
        home ??= Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrEmpty(home))
            return null;

        string[] candidates =
        [
            ".local/share/Steam",
            ".steam/steam",
            ".steam/root",
            ".var/app/com.valvesoftware.Steam/.local/share/Steam",
        ];
        foreach (var relative in candidates)
        {
            var path = Path.Combine(home, relative);
            if (!Directory.Exists(Path.Combine(path, "steamapps")) && !File.Exists(Path.Combine(path, "config", "config.vdf")))
                continue;
            return new SteamInstall(ResolveLinks(path));
        }
        return null;
    }

    /// <summary>Whether this is the Flatpak build of Steam (supported later; see the plan).</summary>
    public bool IsFlatpak => Root.Contains("/.var/app/com.valvesoftware.Steam/", StringComparison.Ordinal);

    /// <summary><c>config/config.vdf</c>.</summary>
    public string ConfigPath => Path.Combine(Root, "config", "config.vdf");

    /// <summary><c>userdata/&lt;account&gt;/config/shortcuts.vdf</c>.</summary>
    public string ShortcutsPath(uint account) => Path.Combine(Root, "userdata", account.ToString(), "config", "shortcuts.vdf");

    /// <summary><c>steamapps/compatdata/&lt;appid&gt;</c>. Proton builds the prefix inside on the first launch.</summary>
    public string PrefixDir(uint appId) => Path.Combine(Root, "steamapps", "compatdata", appId.ToString());

    /// <summary><c>%APPDATA%</c> inside the prefix of <paramref name="appId"/>.</summary>
    public string AppDataDir(uint appId) => Path.Combine(PrefixDir(appId), "pfx", "drive_c", "users", "steamuser", "AppData", "Roaming");

    /// <summary>Whether Proton has built the prefix of <paramref name="appId"/> (its registry exists).</summary>
    public bool PrefixReady(uint appId) => File.Exists(Path.Combine(PrefixDir(appId), "pfx", "system.reg"));

    /// <summary>Accounts that signed in here, from <c>loginusers.vdf</c>; without it, the numeric folders in <c>userdata/</c>.</summary>
    public List<SteamAccount> Accounts()
    {
        var accounts = new List<SteamAccount>();
        var login = ReadText(Path.Combine(Root, "config", "loginusers.vdf"));
        if (login != null)
        {
            foreach (var (id64, node) in login.GetPath("users") ?? [])
            {
                if (node is not VdfNode.Map { Value: var user } || !ulong.TryParse(id64, out var v) || v < SteamId64Base)
                    continue;
                var id = v - SteamId64Base;
                if (id > uint.MaxValue)
                    continue;
                var name = user.GetString("PersonaName") ?? user.GetString("AccountName") ?? "";
                accounts.Add(new SteamAccount((uint)id, name, user.GetString("MostRecent") == "1"));
            }
            return accounts;
        }

        var userdata = Path.Combine(Root, "userdata");
        if (Directory.Exists(userdata))
        {
            foreach (var dir in Directory.EnumerateDirectories(userdata))
                if (uint.TryParse(Path.GetFileName(dir), out var id) && id != 0)
                    accounts.Add(new SteamAccount(id, "", false));
            accounts.Sort((a, b) => a.Id.CompareTo(b.Id));
        }
        return accounts;
    }

    /// <summary>
    /// The account to use: <paramref name="wanted"/> if given, else the most recent one, else the only one.
    /// </summary>
    /// <exception cref="AccountChoiceException">None, or several with none most recent: ask the user.</exception>
    public SteamAccount ChooseAccount(uint? wanted = null)
    {
        var accounts = Accounts();
        if (wanted != null)
            return accounts.FirstOrDefault(a => a.Id == wanted)
                ?? throw new AccountChoiceException($"Steam account {wanted} has not signed in on this computer.", accounts);
        return accounts.FirstOrDefault(a => a.MostRecent)
            ?? (accounts.Count == 1 ? accounts[0] : throw new AccountChoiceException(
                accounts.Count == 0 ? "No Steam account has signed in on this computer." : "Several Steam accounts found; choose one.",
                accounts));
    }

    /// <summary>The compatibility tools this Steam knows about.</summary>
    public CompatTools CompatTools()
    {
        string? defaultTool = null;
        var counts = new List<(string Name, int Count)>();
        foreach (var (appId, node) in ReadText(ConfigPath)?.GetPath(CompatPath) ?? [])
        {
            if (node is not VdfNode.Map { Value: var entry } || entry.GetString("name") is not { Length: > 0 } name)
                continue;
            if (appId == "0")
            {
                defaultTool = name;
                continue;
            }
            var index = counts.FindIndex(c => c.Name == name);
            if (index >= 0)
                counts[index] = (name, counts[index].Count + 1);
            else
                counts.Add((name, 1));
        }

        var custom = new List<string>();
        var customRoot = Path.Combine(Root, "compatibilitytools.d");
        if (Directory.Exists(customRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(customRoot))
            {
                try
                {
                    // A broken third-party tool file shouldn't stop setup.
                    var tools = ReadText(Path.Combine(dir, "compatibilitytool.vdf"))?.GetPath("compatibilitytools", "compat_tools");
                    custom.AddRange(tools?.Select(t => t.Key) ?? []);
                }
                catch (FormatException) { }
            }
            custom.Sort(StringComparer.Ordinal);
        }

        var valve = new List<string>();
        var common = Path.Combine(Root, "steamapps", "common");
        if (Directory.Exists(common))
        {
            valve.AddRange(Directory.EnumerateDirectories(common).Select(Path.GetFileName).OfType<string>().Where(n => n.StartsWith("Proton", StringComparison.Ordinal)));
            valve.Sort(StringComparer.Ordinal);
        }

        return new CompatTools(defaultTool, counts.OrderByDescending(c => c.Count).Select(c => c.Name).ToList(), custom, valve);
    }

    /// <summary>
    /// Adds or updates <paramref name="shortcut"/> in <paramref name="account"/>'s library and maps it to the
    /// compatibility tool <paramref name="tool"/>. Steam must be closed. Both files are changed in memory
    /// first and only then written, each after a <see cref="BackupSuffix"/> copy.
    /// </summary>
    /// <exception cref="SteamRunningException">Steam is running.</exception>
    /// <exception cref="AppIdTakenException">Another exe owns the app id.</exception>
    public uint AddShortcut(uint account, Shortcut shortcut, string tool)
    {
        EnsureClosed();
        var (shortcutsPath, file) = LoadShortcuts(account);
        Shortcuts.Upsert(file, shortcut);

        var config = ReadText(ConfigPath) ?? new VdfTextMap();
        var mapping = config.EnsurePath(CompatPath);
        mapping.Set(shortcut.AppId.ToString(), new VdfNode.Map(new VdfTextMap
        {
            { "name", tool },
            { "config", "" },
            { "priority", UserPriority },
        }));

        ReplaceWithBackup(shortcutsPath, VdfBinary.Serialize(file));
        ReplaceWithBackup(ConfigPath, System.Text.Encoding.UTF8.GetBytes(VdfText.Serialize(config)));
        return shortcut.AppId;
    }

    /// <summary>
    /// Adds or updates a shortcut for a <b>native Linux</b> program: no <c>CompatToolMapping</c> entry, so Steam runs it
    /// directly rather than through Proton. Steam must be closed.
    /// </summary>
    public uint AddNativeShortcut(uint account, Shortcut shortcut)
    {
        EnsureClosed();
        var (path, file) = LoadShortcuts(account);
        Shortcuts.Upsert(file, shortcut);
        ReplaceWithBackup(path, VdfBinary.Serialize(file));
        return shortcut.AppId;
    }

    /// <summary>Changes the launch options of an existing shortcut. Steam must be closed. Returns whether it was found.</summary>
    public bool SetLaunchOptions(uint account, uint appId, string launchOptions)
    {
        EnsureClosed();
        var (path, file) = LoadShortcuts(account);
        if (!Shortcuts.SetLaunchOptions(file, appId, launchOptions))
            return false;
        ReplaceWithBackup(path, VdfBinary.Serialize(file));
        return true;
    }

    /// <summary>
    /// Removes the shortcut <paramref name="appId"/> and its tool mapping. Steam must be closed. The prefix is not
    /// touched (back up saves, then <see cref="RemovePrefix"/>). Returns whether a shortcut was there.
    /// </summary>
    public bool RemoveShortcut(uint account, uint appId)
    {
        EnsureClosed();
        var (path, file) = LoadShortcuts(account);
        var removed = Shortcuts.Remove(file, appId);

        var config = ReadText(ConfigPath);
        var mapped = config?.GetPath(CompatPath)?.Remove(appId.ToString()) ?? false;

        if (removed)
            ReplaceWithBackup(path, VdfBinary.Serialize(file));
        if (mapped)
            ReplaceWithBackup(ConfigPath, System.Text.Encoding.UTF8.GetBytes(VdfText.Serialize(config!)));
        return removed;
    }

    /// <summary>
    /// Deletes the prefix folder of a non-Steam shortcut, saves included (as Steam does when the shortcut is removed
    /// in Steam). Refuses Steam store app ids so a purchased game's prefix is never touched. A symlink is removed,
    /// not followed. Steam must be closed. Returns whether there was a prefix.
    /// </summary>
    public bool RemovePrefix(uint appId)
    {
        if ((appId & Shortcuts.ShortcutBit) == 0)
            throw new ArgumentException($"{appId} is not a non-Steam shortcut id.", nameof(appId));
        EnsureClosed();
        var dir = new DirectoryInfo(PrefixDir(appId));
        if (dir.LinkTarget != null)
        {
            dir.Delete();
            return true;
        }
        if (!dir.Exists)
            return false;
        dir.Delete(recursive: true);
        return true;
    }

    /// <summary>The shortcuts in <paramref name="account"/>'s library.</summary>
    public List<ShortcutInfo> ListShortcuts(uint account)
    {
        var path = ShortcutsPath(account);
        return File.Exists(path) ? Shortcuts.List(VdfBinary.Parse(File.ReadAllBytes(path))) : [];
    }

    private void EnsureClosed()
    {
        if (_isSteamRunning())
            throw new SteamRunningException();
    }

    private (string Path, VdfMap File) LoadShortcuts(uint account)
    {
        var path = ShortcutsPath(account);
        if (File.Exists(path))
            return (path, VdfBinary.Parse(File.ReadAllBytes(path)));

        var userDir = Path.Combine(Root, "userdata", account.ToString());
        if (!Directory.Exists(userDir))
            throw new DirectoryNotFoundException($"Steam has no user folder for account {account}: {userDir}");
        return (path, new VdfMap());
    }

    private static VdfTextMap? ReadText(string path) => File.Exists(path) ? VdfText.Parse(File.ReadAllText(path)) : null;

    /// <summary>Copies <paramref name="path"/> to <c>&lt;path&gt;.reloadedlinux-bak</c> (if it exists), then replaces it atomically.</summary>
    internal static void ReplaceWithBackup(string path, byte[] bytes)
    {
        if (File.Exists(path))
            File.Copy(path, path + BackupSuffix, overwrite: true);
        else
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temp = path + ".partial";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static string ResolveLinks(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
        }
        catch (IOException)
        {
            return path;
        }
    }
}

/// <summary>Compatibility tools a Steam installation knows about.</summary>
/// <param name="Default">The Steam Play default (<c>CompatToolMapping/"0"</c>), if set.</param>
/// <param name="InUse">Tool names already assigned to some app id, most used first.</param>
/// <param name="Custom">Custom tools in <c>compatibilitytools.d/</c> (e.g. GE-Proton), by internal name.</param>
/// <param name="ValveDirs">Folder names of Valve's Proton builds in <c>steamapps/common/</c>.</param>
public sealed record CompatTools(string? Default, List<string> InUse, List<string> Custom, List<string> ValveDirs)
{
    /// <summary>Used when nothing better is known.</summary>
    public const string ProtonExperimental = "proton_experimental";

    /// <summary>
    /// The tool to use when the user didn't pick one: the Steam Play default; else Valve's Proton Experimental
    /// when installed (what was tested on a Deck); else the tool used most; else <see cref="ProtonExperimental"/>.
    /// Same order as sh-pc-installer, so both tools pick the same Proton.
    /// </summary>
    public string Suggested =>
        Default
        ?? (ValveDirs.Contains("Proton - Experimental") ? ProtonExperimental : null)
        ?? InUse.FirstOrDefault()
        ?? ProtonExperimental;

    /// <summary>Tools to offer: <see cref="Suggested"/> first, then Valve builds, custom tools and tools in use. No duplicates.</summary>
    public List<string> Choices()
    {
        var result = new List<string> { Suggested };
        foreach (var name in ValveDirs.Select(ValveToolName).OfType<string>().Concat(Custom).Concat(InUse))
            if (!result.Contains(name))
                result.Add(name);
        return result;
    }

    /// <summary>
    /// The internal name of a Valve Proton folder: <c>Proton - Experimental</c> → <c>proton_experimental</c>,
    /// <c>Proton Hotfix</c> → <c>proton_hotfix</c>, <c>Proton 9.0 (Beta)</c> → <c>proton_9</c>. Builds before 7.0 aren't offered.
    /// </summary>
    public static string? ValveToolName(string dir)
    {
        switch (dir)
        {
            case "Proton - Experimental": return ProtonExperimental;
            case "Proton Hotfix": return "proton_hotfix";
        }
        if (!dir.StartsWith("Proton ", StringComparison.Ordinal))
            return null;
        var major = dir["Proton ".Length..].Split('.', ' ')[0];
        return int.TryParse(major, out var m) && m >= 7 ? $"proton_{m}" : null;
    }
}
