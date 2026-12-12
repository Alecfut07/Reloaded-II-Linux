using System.Diagnostics;

namespace Reloaded.Linux.Core.Steam;

/// <summary>
/// Closing and starting the Steam client. Steam keeps <c>shortcuts.vdf</c> and <c>config.vdf</c> in memory and
/// overwrites them on exit, so it must be closed while we write them. Mirrors sh-pc-installer's
/// <c>close_steam</c>/<c>start_steam</c>. Inside our Flatpak, commands run on the host via <c>flatpak-spawn --host</c>.
/// </summary>
public static class SteamProcess
{
    /// <summary>How long <see cref="CloseAsync"/> waits for Steam to exit.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Whether this process runs inside a Flatpak sandbox.</summary>
    public static bool InFlatpak => File.Exists("/.flatpak-info");

    /// <summary>
    /// Is a process named <c>steam</c> running? Reads <c>/proc</c>. A Flatpak sandbox has its own PID namespace and
    /// can't see host processes, so there it runs <c>pgrep -x steam</c> on the host. False where <c>/proc</c> doesn't exist.
    /// </summary>
    public static bool IsRunning() => InFlatpak ? HostPgrepSteam() : IsRunningIn("/proc");

    /// <summary><see cref="IsRunning"/> against a given <c>/proc</c>-like folder (for tests).</summary>
    internal static bool IsRunningIn(string procRoot)
    {
        if (!Directory.Exists(procRoot))
            return false;
        foreach (var dir in Directory.EnumerateDirectories(procRoot))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || !name.All(char.IsAsciiDigit))
                continue;
            try
            {
                if (File.ReadAllText(Path.Combine(dir, "comm")).TrimEnd() == "steam")
                    return true;
            }
            catch (IOException) { } // the process exited while we looked
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }

    /// <summary>
    /// Asks a running Steam to exit (<c>steam -shutdown</c>) and waits until no <c>steam</c> process is left.
    /// Does nothing if Steam isn't running. Returns whether it was running.
    /// </summary>
    /// <exception cref="TimeoutException">Steam was still running after <paramref name="timeout"/>.</exception>
    public static async Task<bool> CloseAsync(TimeSpan? timeout = null, CancellationToken token = default)
    {
        if (!IsRunning())
            return false;

        StartQuiet("steam", "-shutdown");
        var deadline = DateTime.UtcNow + (timeout ?? CloseTimeout);
        while (IsRunning())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Steam did not exit within {(timeout ?? CloseTimeout).TotalSeconds:0} seconds.");
            await Task.Delay(500, token);
        }
        return true;
    }

    /// <summary>
    /// Starts Steam detached, in its own <c>app-steam-*.scope</c> (<c>systemd-run --user --scope</c>), so KDE doesn't
    /// treat it as part of our process and ask to share the screen with us. Falls back to <c>setsid -f steam</c>,
    /// then plain <c>steam</c>.
    /// </summary>
    public static void Start()
    {
        var unit = $"--unit=app-steam-{Environment.ProcessId}{DateTime.UtcNow.Ticks % 1_000_000_000:D9}.scope";
        if (RunQuiet("systemd-run", "--user", "--scope", "--quiet", "--slice=app.slice", unit, "--", "setsid", "-f", "steam") == 0)
            return;
        if (RunQuiet("setsid", "-f", "steam") == 0)
            return;
        StartQuiet("steam");
    }

    private static bool HostPgrepSteam() => RunQuiet("pgrep", "-x", "steam") == 0;

    /// <summary>Runs a host command to completion. Returns its exit code, or -1 if it couldn't start.</summary>
    private static int RunQuiet(string program, params string[] args)
    {
        try
        {
            using var process = Process.Start(CreateStartInfo(program, args));
            if (process == null)
                return -1;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1;
        }
    }

    private static void StartQuiet(string program, params string[] args)
    {
        using var _ = Process.Start(CreateStartInfo(program, args));
    }

    private static ProcessStartInfo CreateStartInfo(string program, string[] args)
    {
        var info = new ProcessStartInfo
        {
            // Nothing is redirected: an undrained pipe could block Steam, and its output is harmless.
            UseShellExecute = false,
        };
        if (InFlatpak)
        {
            info.FileName = "flatpak-spawn";
            info.ArgumentList.Add("--host");
            info.ArgumentList.Add(program);
        }
        else
        {
            info.FileName = program;
        }
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        return info;
    }
}
