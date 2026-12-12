using Reloaded.Linux.Core.Setup;
using Reloaded.Linux.Core.Steam;
using Reloaded.Linux.Tests.Steam;

namespace Reloaded.Linux.Tests.Setup;

public sealed class ManagerEntryTests : IDisposable
{
    private const uint Account = 12345;
    private readonly string _root = Directory.CreateTempSubdirectory("rl-entry-").FullName;

    public ManagerEntryTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "userdata", Account.ToString(), "config"));
        File.WriteAllText(Path.Combine(_root, "config", "config.vdf").CreateParent(), "\"InstallConfigStore\" { }");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SteamInstall Steam => new(_root, () => false);

    [Fact]
    public void FlatpakEntryRunsFlatpakNatively()
    {
        // Act
        var entry = ManagerEntry.For(inFlatpak: true, "/app/bin/reloaded-ii-linux", "/home/deck");

        // Assert
        Assert.Equal("\"/usr/bin/flatpak\"", entry.ExeField);
        Assert.Equal("run io.github.Alecfut07.ReloadedIILinux", entry.LaunchOptions);
        Assert.Equal("Reloaded-II Linux", entry.AppName);
        Assert.Equal("\"/home/deck/\"", entry.StartDirField);
    }

    [Fact]
    public async Task AddsWithoutProtonAndIsDetectedAfterwards()
    {
        // Arrange
        var entry = ManagerEntry.For(inFlatpak: true, "/app/bin/reloaded-ii-linux", "/home/deck");
        var configBefore = File.ReadAllText(Steam.ConfigPath);
        Assert.False(ManagerEntry.IsPresent(Steam, Account, entry));

        // Act
        await ManagerEntry.AddAsync(Steam, new NoSteam(), Account, entry);

        // Assert
        Assert.True(ManagerEntry.IsPresent(Steam, Account, entry));
        Assert.Equal(configBefore, File.ReadAllText(Steam.ConfigPath)); // no CompatToolMapping: Steam runs it natively
        Assert.Single(Steam.ListShortcuts(Account));
    }

    [Fact]
    public void AnEntryAddedByHandIsRecognised()
    {
        // Arrange: the user added the Flatpak to Steam themselves; Steam gave it a random app id.
        var byHand = new Shortcut("Reloaded II", "/usr/bin/flatpak", "/home/deck", "run --branch=stable io.github.Alecfut07.ReloadedIILinux");
        Steam.AddNativeShortcut(Account, byHand);

        // Act & Assert
        Assert.True(ManagerEntry.IsPresent(Steam, Account, ManagerEntry.For(true, "/x", "/home/deck")));
    }

    private sealed class NoSteam : ISteamControl
    {
        public bool IsRunning() => false;
        public Task<bool> CloseAsync(CancellationToken token) => Task.FromResult(false);
        public void Start() { }
    }
}
