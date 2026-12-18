using Reloaded.Linux.Core.Profiles;

namespace Reloaded.Linux.Tests.Profiles;

public sealed class HeroesProfileTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("rl-tests-").FullName;
    private readonly ProfileStore _store = new();

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private GameProfile Heroes => _store.Find("tsonic_win.exe")!;

    [Fact]
    public void EmbeddedProfileLoads()
    {
        // Act
        var profile = _store.Find("TSONIC_WIN.EXE");

        // Assert
        Assert.NotNull(profile);
        Assert.Equal("winmm", profile.PreferredProxy);
        Assert.Equal(["dsound"], profile.AvoidProxies);
        Assert.Equal(["dsound.ini", "dsoal-aldrv.dll"], profile.GameFileWarnings.Select(w => w.File));
        Assert.Equal(["Sega/SONICHEROES"], profile.SaveDirs);
        Assert.Equal(["dvdroot"], profile.RequiredRelativeDirs);
        Assert.Equal(ConflictAction.Disable, Assert.Single(profile.ConflictFiles).Action);
        Assert.Null(_store.Find("unknown.exe"));
    }

    [Fact]
    public void DsoalVariantsAreNamedForSpeakersAndHeadphones()
    {
        // Act
        var names = Heroes.VariantNamesFor(["alsoft.ini", "DSOAL-ALDRV.dll", "dsound.dll"]);

        // Assert
        Assert.NotNull(names);
        Assert.Equal("DSOAL sound output", names.Title);
        Assert.Equal("Speakers", names.LabelFor("DSOAL/Win32"));
        Assert.Equal("Headphones (HRTF)", names.LabelFor("DSOAL+HRTF/Win32"));
        Assert.Null(Heroes.VariantNamesFor(["dsound.dll", "dsound.ini"]));
    }

    [Fact]
    public void DefaultIniIsByteIdenticalToShPcInstaller()
    {
        // Arrange
        var golden = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sonic_h.default.ini"));

        // Act
        var written = DefaultFiles.WriteIfMissing(Heroes, _store, _tmp);

        // Assert
        var (path, wasWritten) = Assert.Single(written);
        Assert.True(wasWritten);
        Assert.EndsWith("Sega/SONICHEROES/sonic_h.ini", path.Replace('\\', '/'));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(golden, bytes);
        var text = System.Text.Encoding.ASCII.GetString(bytes);
        Assert.StartsWith("Frame_Rate 1\r\nFree_Camera 0\r\n", text);
        Assert.Contains("\r\nLanguage 1\r\n", text); // English, not Japanese
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
    }

    [Fact]
    public void ExistingIniIsNeverOverwritten()
    {
        // Arrange
        var path = Path.Combine(_tmp, "Sega", "SONICHEROES", "sonic_h.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "Frame_Rate 2\r\n");

        // Act
        var (_, written) = Assert.Single(DefaultFiles.WriteIfMissing(Heroes, _store, _tmp));

        // Assert
        Assert.False(written);
        Assert.Equal("Frame_Rate 2\r\n", File.ReadAllText(path));
    }

    [Fact]
    public void OnlyDefaultsNeedsAnUntouchedIniAlone()
    {
        // Arrange & Act & Assert: missing folder is not "only defaults".
        Assert.False(DefaultFiles.IsOnlyDefaults(Heroes, _store, _tmp, "Sega/SONICHEROES"));

        DefaultFiles.WriteIfMissing(Heroes, _store, _tmp);
        Assert.True(DefaultFiles.IsOnlyDefaults(Heroes, _store, _tmp, "Sega/SONICHEROES"));

        var save = Path.Combine(_tmp, "Sega", "SONICHEROES", "SONICHEROES_00");
        File.WriteAllText(save, "save");
        Assert.False(DefaultFiles.IsOnlyDefaults(Heroes, _store, _tmp, "Sega/SONICHEROES"));

        File.Delete(save);
        File.AppendAllText(Path.Combine(_tmp, "Sega", "SONICHEROES", "sonic_h.ini"), "Free_Camera 1\r\n");
        Assert.False(DefaultFiles.IsOnlyDefaults(Heroes, _store, _tmp, "Sega/SONICHEROES"));
    }

    [Fact]
    public void UserProfileOverridesEmbedded()
    {
        // Arrange
        var userDir = Path.Combine(_tmp, "Profiles");
        Directory.CreateDirectory(userDir);
        File.WriteAllText(Path.Combine(userDir, "tsonic_win.exe.json"), """{ "appId": "tsonic_win.exe", "preferredProxy": "winmm" }""");

        // Act
        var profile = new ProfileStore(userDir).Find("tsonic_win.exe");

        // Assert
        Assert.Equal("winmm", profile!.PreferredProxy);
    }
}
