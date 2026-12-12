using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

public class ShortcutsTests
{
    private static Shortcut Heroes(string launchOptions = "") => new(
        "Sonic Heroes", "/home/deck/Games/Sonic Heroes/Tsonic_win.EXE", "/home/deck/Games/Sonic Heroes", launchOptions);

    [Fact]
    public void AppIdMatchesShPcInstallerFormula()
    {
        // Arrange
        var shortcut = Heroes();

        // Act
        var appId = shortcut.AppId;

        // Assert: crc32 check value, then the same input sh-pc-installer's test uses.
        Assert.Equal(0xCBF4_3926u, System.IO.Hashing.Crc32.HashToUInt32("123456789"u8));
        Assert.Equal(Shortcuts.ComputeAppId("\"/home/deck/Games/Sonic Heroes/Tsonic_win.EXE\"", "Sonic Heroes"), appId);
        Assert.True(appId >= Shortcuts.ShortcutBit);
        Assert.Equal("\"/home/deck/Games/Sonic Heroes/\"", shortcut.StartDirField);
    }

    [Fact]
    public void RunGameIdPutsAppIdInHighBits()
    {
        // Act
        var id = Shortcuts.RunGameId(0x8000_0001);

        // Assert
        Assert.Equal(0x8000_0001_0200_0000ul, id);
    }

    [Fact]
    public void UpsertAddsReplacesAndRenumbers()
    {
        // Arrange
        var file = new VdfMap();
        var other = new Shortcut("Other", "/games/other.exe", "/games");
        Shortcuts.Upsert(file, other);

        // Act
        Shortcuts.Upsert(file, Heroes());
        Shortcuts.Upsert(file, Heroes("WINEDLLOVERRIDES=\"dsound=n,b\" %command%"));

        // Assert
        var list = Shortcuts.List(file);
        Assert.Equal(2, list.Count);
        Assert.Equal("WINEDLLOVERRIDES=\"dsound=n,b\" %command%", list[1].LaunchOptions);
        var keys = ((VdfValue.Map)file.Get("shortcuts")!).Value.Select(e => System.Text.Encoding.UTF8.GetString(e.Key));
        Assert.Equal(["0", "1"], keys);

        var reparsed = Shortcuts.List(VdfBinary.Parse(VdfBinary.Serialize(file)));
        Assert.Equal(list, reparsed);
    }

    [Fact]
    public void UpsertRefusesAppIdOwnedByAnotherExe()
    {
        // Arrange: a foreign entry that happens to carry Heroes' app id.
        var heroes = Heroes();
        var entry = new Shortcut("Impostor", "/games/impostor.exe", "/games").ToEntry();
        entry.Set("appid", new VdfValue.Int(heroes.AppId));
        var file = new VdfMap { { "shortcuts", new VdfValue.Map(new VdfMap { { "0", new VdfValue.Map(entry) } }) } };

        // Act & Assert
        var e = Assert.Throws<AppIdTakenException>(() => Shortcuts.Upsert(file, heroes));
        Assert.Equal("Impostor", e.OtherName);
    }

    [Fact]
    public void SetLaunchOptionsAndRemove()
    {
        // Arrange
        var file = new VdfMap();
        var heroes = Heroes();
        Shortcuts.Upsert(file, heroes);

        // Act
        var set = Shortcuts.SetLaunchOptions(file, heroes.AppId, "");
        var removed = Shortcuts.Remove(file, heroes.AppId);
        var removedAgain = Shortcuts.Remove(file, heroes.AppId);

        // Assert
        Assert.True(set);
        Assert.True(removed);
        Assert.False(removedAgain);
        Assert.Empty(Shortcuts.List(file));
    }
}
