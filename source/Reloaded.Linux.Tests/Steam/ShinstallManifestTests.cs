using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

public sealed class ShinstallManifestTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rl-shinstall-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Write(string json) => File.WriteAllText(Path.Combine(_dir, ShinstallManifest.FileName), json);

    [Fact]
    public void ReadsTheRecordedShortcut()
    {
        // Arrange: shape written by sh-pc-installer (serde, snake_case), with fields we ignore.
        Write("""
            {
              "version": 1,
              "discs": [1, 2],
              "files": ["Tsonic_win.EXE", "dvdroot/movie/E0104_GC.sfd"],
              "sizes": { "Tsonic_win.EXE": 1234 },
              "steam_shortcut": { "appid": 3221225473, "account": 12345 }
            }
            """);

        // Act
        var manifest = ShinstallManifest.TryLoad(_dir);

        // Assert
        Assert.Equal(new ShinstallShortcut(3221225473, 12345), manifest!.SteamShortcut);
    }

    [Theory]
    [InlineData("""{ "version": 1, "discs": [1], "files": [] }""", false)] // installed, never added to Steam
    [InlineData("""{ "version": 2, "steam_shortcut": { "appid": 1, "account": 1 } }""", true)] // unknown version
    [InlineData("not json", true)]
    public void MissingShortcutOrUnusableManifest(string json, bool expectNullManifest)
    {
        // Arrange
        Write(json);

        // Act
        var manifest = ShinstallManifest.TryLoad(_dir);

        // Assert
        Assert.Equal(expectNullManifest, manifest == null);
        Assert.Null(manifest?.SteamShortcut);
        Assert.Null(ShinstallManifest.TryLoad(Path.Combine(_dir, "none")));
    }
}
