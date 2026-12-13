using System.Diagnostics;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.State;
using Reloaded.Linux.Core.Steam;
using Reloaded.Mod.Loader.Community;
using CommunityIndex = Reloaded.Mod.Loader.Community.Config.Index;

namespace Reloaded.Linux.Services;

/// <summary>Everything the screens use, built once at startup.</summary>
public sealed class AppServices
{
    private CommunityIndex? _index;

    public required HostLayout Layout { get; init; }
    public required SteamInstall? Steam { get; init; }
    public required ISteamControl SteamControl { get; init; }
    public required ProfileStore Profiles { get; init; }
    public required GameRegistry Registry { get; init; }
    public required ModManager Mods { get; init; }
    public required HttpClient Http { get; init; }
    public required IFilePicker FilePicker { get; init; }

    /// <summary>Downloads mods' missing dependencies. Null (tests, offline builds): the app only lists them.</summary>
    public DependencyDownloader? Dependencies { get; init; }
    public LoaderRelease LoaderRelease { get; init; } = LoaderRelease.Default;

    /// <summary>Fetches the community index for identifying games. Null when offline: games still work, unverified.</summary>
    public Func<Task<CommunityIndex?>> IndexLoader { get; init; } = () => Task.FromResult<CommunityIndex?>(null);

    /// <summary>The Steam library entry that opens this app (Flatpak or development build).</summary>
    public Shortcut ManagerShortcut { get; init; } = ManagerEntry.For(SteamProcess.InFlatpak,
        Environment.ProcessPath ?? "/usr/bin/reloaded-ii-linux", Environment.GetEnvironmentVariable("HOME") ?? "/");

    /// <summary>Opens a URL with the desktop's handler (steam:// goes to Steam).</summary>
    public Action<string> OpenUrl { get; init; } = DefaultOpenUrl;

    /// <summary>Setup runner, or null when Steam wasn't found.</summary>
    public GameSetup? Setup => Steam == null ? null : new GameSetup(Steam, SteamControl, Layout, Profiles, Registry);

    public static AppServices CreateDefault(IFilePicker picker)
    {
        var layout = HostLayout.Default();
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var mods = new ModManager(layout);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Reloaded-II-Linux");
        return new AppServices
        {
            Layout = layout,
            Steam = SteamInstall.Find(),
            SteamControl = new SteamControl(),
            Profiles = new ProfileStore(layout.ProfilesDir),
            Registry = GameRegistry.Load(layout.DataRoot),
            Mods = mods,
            Dependencies = new DependencyDownloader(mods, layout.ModsDir),
            Http = http,
            FilePicker = picker,
            IndexLoader = async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    return await new IndexApi().GetIndexAsync().WaitAsync(timeout.Token);
                }
                catch (Exception)
                {
                    return null;
                }
            },
        };
    }

    /// <summary>The index, downloaded once per run.</summary>
    public async Task<CommunityIndex?> GetIndexAsync() => _index ??= await IndexLoader();

    /// <summary>Fullscreen in Game Mode (gamescope) or with <c>--fullscreen</c>.</summary>
    public bool WantsFullScreen(string[] args) =>
        args.Contains("--fullscreen") ||
        Environment.GetEnvironmentVariable("SteamDeck") == "1" && Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY") != null ||
        Environment.GetEnvironmentVariable("SteamGamepadUI") == "1";

    /// <summary>Starts a set-up game through Steam, so it gets the shortcut's Proton and launch options.</summary>
    public void Play(GameRecord record) => OpenUrl($"steam://rungameid/{Shortcuts.RunGameId(record.SteamAppId)}");

    private static void DefaultOpenUrl(string url)
    {
        var info = SteamProcess.InFlatpak
            ? new ProcessStartInfo("flatpak-spawn", ["--host", "xdg-open", url])
            : new ProcessStartInfo("xdg-open", [url]);
        info.UseShellExecute = false;
        using var _ = Process.Start(info);
    }
}
