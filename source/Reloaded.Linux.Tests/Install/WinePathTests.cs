using Reloaded.Linux.Core.Install;

namespace Reloaded.Linux.Tests.Install;

public class WinePathTests
{
    [Theory]
    [InlineData("/home/deck/.local/share/ReloadedIILinux/Mods", @"Z:\home\deck\.local\share\ReloadedIILinux\Mods")]
    [InlineData("/run/media/deck/My SD #1/Games/Sonic Heroes", @"Z:\run\media\deck\My SD #1\Games\Sonic Heroes")]
    [InlineData("/run/media/mmcblk0p1/Games", @"Z:\run\media\mmcblk0p1\Games")]
    public void RoundTrips(string host, string wine)
    {
        // Act & Assert
        Assert.Equal(wine, WinePath.FromHost(host));
        Assert.Equal(host, WinePath.ToHost(wine));
    }

    [Fact]
    public void RejectsRelativeAndOtherDrives()
    {
        // Act & Assert
        Assert.Throws<ArgumentException>(() => WinePath.FromHost("relative/path"));
        Assert.Null(WinePath.ToHost(@"C:\windows"));
    }
}
