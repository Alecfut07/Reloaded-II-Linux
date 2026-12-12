using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Core.Setup;

/// <summary>Starting and stopping the Steam client. A seam so setup can be tested without a live Steam.</summary>
public interface ISteamControl
{
    /// <summary>Whether Steam is running.</summary>
    bool IsRunning();

    /// <summary>Closes Steam and waits for it to exit. Returns whether it was running.</summary>
    Task<bool> CloseAsync(CancellationToken token);

    /// <summary>Starts Steam detached.</summary>
    void Start();
}

/// <summary>The real Steam client, through <see cref="SteamProcess"/>.</summary>
public sealed class SteamControl : ISteamControl
{
    /// <inheritdoc />
    public bool IsRunning() => SteamProcess.IsRunning();

    /// <inheritdoc />
    public Task<bool> CloseAsync(CancellationToken token) => SteamProcess.CloseAsync(token: token);

    /// <inheritdoc />
    public void Start() => SteamProcess.Start();
}
