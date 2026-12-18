using System.Text.Json;
using System.Text.Json.Serialization;
using Reloaded.Linux.Core.Games;

namespace Reloaded.Linux.Core.State;

/// <summary>How far setup has got for a game. Each stage is only recorded once its work is on disk.</summary>
public enum SetupStage
{
    /// <summary>The shortcut exists (added or adopted) and default files are in the prefix folder.</summary>
    ShortcutAdded,

    /// <summary>Proton has built the prefix.</summary>
    PrefixReady,

    /// <summary>.NET, the loader, the ASI loader and the configs are in place.</summary>
    LoaderInstalled,

    /// <summary>The launch options load our proxy: Steam starts the game with mods.</summary>
    Enabled,
}

/// <summary>One game the app manages.</summary>
public sealed record GameRecord
{
    /// <summary>Reloaded AppId, e.g. <c>tsonic_win.exe</c>.</summary>
    public required string AppId { get; init; }

    /// <summary>Display name (Steam library name).</summary>
    public required string Name { get; init; }

    /// <summary>The exe, with its real on-disk spelling.</summary>
    public required string ExePath { get; init; }

    /// <summary>Steam shortcut app id; also names the prefix.</summary>
    public required uint SteamAppId { get; init; }

    /// <summary>Steam account whose library holds the shortcut.</summary>
    public required uint Account { get; init; }

    /// <summary>Exe architecture.</summary>
    public required PeArchitecture Architecture { get; init; }

    /// <summary>ASI loader proxy name, e.g. <c>dsound</c>.</summary>
    public required string Proxy { get; init; }

    /// <summary>Compatibility tool the shortcut is mapped to (ours) or null when adopted and left as is.</summary>
    public string? CompatTool { get; init; }

    /// <summary>The shortcut came from sh-pc-installer (or another existing entry) and we must not remove it.</summary>
    public bool Adopted { get; init; }

    /// <summary>Arguments passed after <c>%command%</c> (the index's <c>AppArguments</c>).</summary>
    public string? AppArguments { get; init; }

    /// <summary>Extra launch options before <c>%command%</c> (profile's <c>launchOptionsExtra</c>).</summary>
    public string? LaunchOptionsExtra { get; init; }

    /// <summary>Progress.</summary>
    public required SetupStage Stage { get; init; }

    /// <summary>
    /// Files we copied into the game folder (e.g. a DirectSound wrapper), relative to the exe's folder. Removed (and
    /// any file they replaced restored) by <c>GameSetup.RemoveGameFilesAsync</c>.
    /// </summary>
    public List<string> GameFiles { get; init; } = [];

    /// <summary>DLLs among <see cref="GameFiles"/> that Wine must load from the game folder (<c>name=n,b</c>).</summary>
    public List<string> DllOverrides { get; init; } = [];

    /// <summary>
    /// What each install of game files put there; <see cref="GameFiles"/> and <see cref="DllOverrides"/> are their
    /// union. Empty in records written before sets were kept (then <see cref="GameFiles"/> is one unnamed set).
    /// </summary>
    public List<GameFileSet> GameFileSets { get; init; } = [];
}

/// <summary>
/// The files one archive put into the game folder. Installing another archive that shares a file with it (DSOAL after
/// IndirectSound, or another DSOAL variant) replaces the whole set, so none of its other files stay behind.
/// </summary>
public sealed record GameFileSet
{
    /// <summary>Names its folder of kept variants; empty for a set from before sets were kept.</summary>
    public required string Id { get; init; }

    /// <summary>The archive's file name, for display.</summary>
    public required string Archive { get; init; }

    /// <summary>The installed variant's folder in the archive (e.g. <c>DSOAL+HRTF/Win32</c>); empty for the archive's root.</summary>
    public string Variant { get; init; } = "";

    /// <summary>
    /// Every variant the game can load, in the archive's order, when there was more than one. Their files are kept
    /// in the app's data folder, so the game page can switch between them without the archive.
    /// </summary>
    public List<string> Variants { get; init; } = [];

    /// <summary>Files in the game folder, relative to the exe's folder.</summary>
    public List<string> Files { get; init; } = [];

    /// <summary>DLLs among <see cref="Files"/> that Wine must load from the game folder.</summary>
    public List<string> Dlls { get; init; } = [];
}

/// <summary>The app's <c>state.json</c>: every game it manages. Written atomically after each setup stage.</summary>
public sealed class GameRegistry
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    /// <summary>The games, in the order they were added.</summary>
    public List<GameRecord> Games { get; private set; } = [];

    private GameRegistry(string path) => _path = path;

    /// <summary>Loads <c>state.json</c> from <paramref name="dataRoot"/>, or starts empty.</summary>
    public static GameRegistry Load(string dataRoot)
    {
        var registry = new GameRegistry(Path.Combine(dataRoot, "state.json"));
        if (File.Exists(registry._path))
            registry.Games = JsonSerializer.Deserialize<StateFile>(File.ReadAllBytes(registry._path), Options)?.Games ?? [];
        return registry;
    }

    /// <summary>The game whose shortcut has <paramref name="steamAppId"/>.</summary>
    public GameRecord? Find(uint steamAppId) => Games.FirstOrDefault(g => g.SteamAppId == steamAppId);

    /// <summary>Adds or replaces (by Steam app id) a game and saves.</summary>
    public void Upsert(GameRecord record)
    {
        var index = Games.FindIndex(g => g.SteamAppId == record.SteamAppId);
        if (index >= 0)
            Games[index] = record;
        else
            Games.Add(record);
        Save();
    }

    /// <summary>Removes a game and saves. Returns whether it was there.</summary>
    public bool Remove(uint steamAppId)
    {
        var removed = Games.RemoveAll(g => g.SteamAppId == steamAppId) > 0;
        if (removed)
            Save();
        return removed;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".partial";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new StateFile(1, Games), Options));
        File.Move(temp, _path, overwrite: true);
    }

    private sealed record StateFile(int Version, List<GameRecord> Games);
}
