using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

public sealed class SteamProcessTests : IDisposable
{
    private readonly string _proc = Directory.CreateTempSubdirectory("rl-proc-").FullName;

    public void Dispose() => Directory.Delete(_proc, recursive: true);

    private void Process(string pid, string comm) =>
        File.WriteAllText(Path.Combine(_proc, pid, "comm").CreateParent(), comm + "\n");

    [Fact]
    public void DetectsOnlyAnExactSteamComm()
    {
        // Arrange
        Process("100", "steamwebhelper");
        Process("self", "steam"); // not a pid
        Process("101", "bash");

        // Act & Assert
        Assert.False(SteamProcess.IsRunningIn(_proc));
        Process("102", "steam");
        Assert.True(SteamProcess.IsRunningIn(_proc));
        Assert.False(SteamProcess.IsRunningIn(Path.Combine(_proc, "missing")));
    }
}
