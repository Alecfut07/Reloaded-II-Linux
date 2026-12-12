using Reloaded.Linux.Core.Profiles;
using Reloaded.Linux.Core.Saves;
using Reloaded.Linux.Tests.Steam;

namespace Reloaded.Linux.Tests.Saves;

public sealed class SaveBackupTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-saves-").FullName;
    private readonly ProfileStore _store = new();
    private string AppData => Path.Combine(_tmp, "pfx", "AppData", "Roaming");
    private string Backups => Path.Combine(_tmp, "Saves");
    private GameProfile Heroes => _store.Find("tsonic_win.exe")!;
    private static readonly DateTime When = new(2026, 12, 11, 20, 30, 5, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    [Fact]
    public void NothingToKeepWhenMissingOrOnlyTheDefaultIni()
    {
        // Act & Assert
        Assert.Null(SaveBackup.Backup(Heroes, _store, AppData, Backups, When));
        DefaultFiles.WriteIfMissing(Heroes, _store, AppData);
        Assert.Null(SaveBackup.Backup(Heroes, _store, AppData, Backups, When));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public void CopiesSavesAndIniToTimestampedFolder()
    {
        // Arrange
        DefaultFiles.WriteIfMissing(Heroes, _store, AppData);
        File.WriteAllText(Path.Combine(AppData, "Sega", "SONICHEROES", "SONICHEROES_00").CreateParent(), "save");

        // Act
        var folder = SaveBackup.Backup(Heroes, _store, AppData, Backups, When);

        // Assert
        Assert.Equal(Path.Combine(Backups, "tsonic_win.exe", "2026-12-11T203005Z"), folder);
        Assert.Equal("save", File.ReadAllText(Path.Combine(folder!, "Sega", "SONICHEROES", "SONICHEROES_00")));
        Assert.True(File.Exists(Path.Combine(folder!, "Sega", "SONICHEROES", "sonic_h.ini")));
    }
}
