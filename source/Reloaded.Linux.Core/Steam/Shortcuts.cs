using System.IO.Hashing;
using System.Text;

namespace Reloaded.Linux.Core.Steam;

/// <summary>
/// A non-Steam shortcut, as stored in <c>userdata/&lt;id&gt;/config/shortcuts.vdf</c>.
/// </summary>
/// <param name="AppName">The name shown in the Steam library.</param>
/// <param name="Exe">Absolute path of the game exe, with its real on-disk spelling.</param>
/// <param name="StartDir">The working directory ("Start In"). Games such as Sonic Heroes open data relative to it.</param>
/// <param name="LaunchOptions">Steam launch options, e.g. <c>WINEDLLOVERRIDES="dsound=n,b" %command%</c>. Empty by default.</param>
public sealed record Shortcut(string AppName, string Exe, string StartDir, string LaunchOptions = "")
{
    /// <summary>The <c>Exe</c> field as Steam writes it: the path in double quotes.</summary>
    public string ExeField => $"\"{Exe}\"";

    /// <summary>The <c>StartDir</c> field as Steam writes it: quoted, ending in <c>/</c>.</summary>
    public string StartDirField => $"\"{(StartDir.EndsWith('/') ? StartDir : StartDir + "/")}\"";

    /// <summary>
    /// The stable app id, <c>crc32(Exe + AppName) | 0x80000000</c>.
    /// Steam assigns a random id to shortcuts added by hand, which orphans the old prefix; we never use that.
    /// </summary>
    public uint AppId => Shortcuts.ComputeAppId(ExeField, AppName);

    /// <summary>The <c>shortcuts.vdf</c> entry (without its <c>"N"</c> key). Matches sh-pc-installer's field set and order.</summary>
    public VdfMap ToEntry() => new()
    {
        { "appid", new VdfValue.Int(AppId) },
        { "AppName", new VdfValue.Str(AppName) },
        { "Exe", new VdfValue.Str(ExeField) },
        { "StartDir", new VdfValue.Str(StartDirField) },
        { "icon", new VdfValue.Str("") },
        { "ShortcutPath", new VdfValue.Str("") },
        { "LaunchOptions", new VdfValue.Str(LaunchOptions) },
        { "IsHidden", new VdfValue.Int(0) },
        { "AllowDesktopConfig", new VdfValue.Int(1) },
        { "AllowOverlay", new VdfValue.Int(1) },
        { "OpenVR", new VdfValue.Int(0) },
        { "Devkit", new VdfValue.Int(0) },
        { "DevkitGameID", new VdfValue.Str("") },
        { "DevkitOverrideAppID", new VdfValue.Int(0) },
        { "LastPlayTime", new VdfValue.Int(0) },
        { "FlatpakAppID", new VdfValue.Str("") },
        { "tags", new VdfValue.Map(new VdfMap()) },
    };
}

/// <summary>An existing shortcut entry, as read back from <c>shortcuts.vdf</c>.</summary>
public sealed record ShortcutInfo(uint AppId, string AppName, string ExeField, string StartDirField, string LaunchOptions);

/// <summary>Thrown when another program's shortcut already owns the app id we would use; sharing it would share a prefix.</summary>
public sealed class AppIdTakenException(uint appId, string otherName, string otherExe)
    : Exception($"App id {appId} is already used by the shortcut \"{otherName}\" ({otherExe}).")
{
    /// <summary>The contested app id.</summary>
    public uint AppId { get; } = appId;

    /// <summary>The other shortcut's <c>AppName</c>.</summary>
    public string OtherName { get; } = otherName;

    /// <summary>The other shortcut's <c>Exe</c> field.</summary>
    public string OtherExe { get; } = otherExe;
}

/// <summary>Reads and edits the <c>shortcuts</c> list of a parsed <c>shortcuts.vdf</c>.</summary>
public static class Shortcuts
{
    /// <summary>Lowest app id a non-Steam shortcut can have; Steam store ids are below it.</summary>
    public const uint ShortcutBit = 0x8000_0000;

    /// <summary><c>crc32(exeField + appName) | 0x80000000</c>, identical to sh-pc-installer's <c>shortcut_appid</c>.</summary>
    public static uint ComputeAppId(string exeField, string appName) =>
        Crc32.HashToUInt32(Encoding.UTF8.GetBytes(exeField + appName)) | ShortcutBit;

    /// <summary>
    /// The 64-bit game id used by <c>steam://rungameid/&lt;id&gt;</c> for a shortcut.
    /// </summary>
    public static ulong RunGameId(uint appId) => ((ulong)appId << 32) | 0x02000000;

    /// <summary>All shortcut entries in file order.</summary>
    public static List<ShortcutInfo> List(VdfMap file)
    {
        var result = new List<ShortcutInfo>();
        if (file.Get("shortcuts") is not VdfValue.Map { Value: var list })
            return result;

        foreach (var (_, value) in list)
        {
            if (value is not VdfValue.Map { Value: var entry } || entry.GetInt("appid") is not { } appId)
                continue;
            result.Add(new ShortcutInfo(appId, entry.GetString("AppName") ?? "", entry.GetString("Exe") ?? "",
                entry.GetString("StartDir") ?? "", entry.GetString("LaunchOptions") ?? ""));
        }
        return result;
    }

    /// <summary>
    /// Adds <paramref name="shortcut"/>, replacing any entry with the same app id and the same exe.
    /// </summary>
    /// <exception cref="AppIdTakenException">A different exe already has that app id.</exception>
    public static void Upsert(VdfMap file, Shortcut shortcut)
    {
        var appId = shortcut.AppId;
        var other = List(file).FirstOrDefault(s => s.AppId == appId && s.ExeField != shortcut.ExeField);
        if (other != null)
            throw new AppIdTakenException(appId, other.AppName, other.ExeField);

        var list = GetOrCreateList(file);
        list.RemoveAll(e => EntryAppId(e.Value) == appId);
        list.Add("", new VdfValue.Map(shortcut.ToEntry()));
        Renumber(list);
    }

    /// <summary>Sets the <c>LaunchOptions</c> of the entry with <paramref name="appId"/>. Returns whether it was found.</summary>
    public static bool SetLaunchOptions(VdfMap file, uint appId, string launchOptions)
    {
        if (file.Get("shortcuts") is not VdfValue.Map { Value: var list })
            return false;
        foreach (var (_, value) in list)
        {
            if (value is not VdfValue.Map { Value: var entry } || entry.GetInt("appid") != appId)
                continue;
            entry.Set("LaunchOptions", new VdfValue.Str(launchOptions));
            return true;
        }
        return false;
    }

    /// <summary>Removes every entry with <paramref name="appId"/>. Returns whether one was there.</summary>
    public static bool Remove(VdfMap file, uint appId)
    {
        if (file.Get("shortcuts") is not VdfValue.Map { Value: var list })
            return false;
        var removed = list.RemoveAll(e => EntryAppId(e.Value) == appId) > 0;
        Renumber(list);
        return removed;
    }

    private static VdfMap GetOrCreateList(VdfMap file)
    {
        switch (file.Get("shortcuts"))
        {
            case VdfValue.Map { Value: var list }:
                return list;
            case null:
                var created = new VdfMap();
                file.Add("shortcuts", new VdfValue.Map(created));
                return created;
            default:
                throw new FormatException("\"shortcuts\" is not a list");
        }
    }

    private static uint? EntryAppId(VdfValue value) => value is VdfValue.Map { Value: var m } ? m.GetInt("appid") : null;

    /// <summary>Steam keys the entries "0", "1", … in order; keep it that way after a change.</summary>
    private static void Renumber(VdfMap list)
    {
        for (var x = 0; x < list.Count; x++)
            list[x] = (Encoding.UTF8.GetBytes(x.ToString()), list[x].Value);
    }
}
