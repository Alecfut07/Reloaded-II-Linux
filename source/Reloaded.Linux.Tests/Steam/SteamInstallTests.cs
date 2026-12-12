using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

/// <summary>Runs against a synthetic Steam folder; never a live Steam client.</summary>
public sealed class SteamInstallTests : IDisposable
{
    private const uint Account = 12345;
    private readonly string _root = Directory.CreateTempSubdirectory("rl-steam-").FullName;
    private bool _steamRunning;

    public SteamInstallTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "steamapps", "common", "Proton - Experimental"));
        Directory.CreateDirectory(Path.Combine(_root, "steamapps", "common", "Proton 9.0 (Beta)"));
        Directory.CreateDirectory(Path.Combine(_root, "userdata", Account.ToString(), "config"));
        File.WriteAllText(Path.Combine(_root, "config", "loginusers.vdf").CreateParent(), $$"""
            "users"
            {
            	"{{76561197960265728UL + Account}}"
            	{
            		"AccountName"		"deck"
            		"PersonaName"		"Deck User"
            		"MostRecent"		"1"
            	}
            	"{{76561197960265728UL + 999}}"
            	{
            		"AccountName"		"other"
            		"MostRecent"		"0"
            	}
            }
            """);
        File.WriteAllText(Path.Combine(_root, "config", "config.vdf"), """
            "InstallConfigStore"
            {
            	"Software"
            	{
            		"Valve"
            		{
            			"Steam"
            			{
            				"CompatToolMapping"
            				{
            					"111"
            					{
            						"name"		"GE-Proton9-20"
            						"config"		""
            						"priority"		"250"
            					}
            				}
            			}
            		}
            	}
            }
            """);
        var ge = Path.Combine(_root, "compatibilitytools.d", "GE-Proton9-20", "compatibilitytool.vdf").CreateParent();
        File.WriteAllText(ge, "\"compatibilitytools\" { \"compat_tools\" { \"GE-Proton9-20\" { \"display_name\" \"GE\" } } }");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SteamInstall Steam => new(_root, () => _steamRunning);

    private static Shortcut Heroes => new("Sonic Heroes", "/home/deck/Games/Sonic Heroes/Tsonic_win.EXE", "/home/deck/Games/Sonic Heroes");

    [Fact]
    public void FindsSteamUnderHome()
    {
        // Arrange
        var home = Path.Combine(_root, "home");
        Directory.CreateDirectory(Path.Combine(home, ".local", "share", "Steam", "steamapps"));

        // Act
        var steam = SteamInstall.Find(home);

        // Assert
        Assert.NotNull(steam);
        Assert.EndsWith(Path.Combine(".local", "share", "Steam"), steam.Root);
        Assert.False(steam.IsFlatpak);
        Assert.Null(SteamInstall.Find(Path.Combine(_root, "nobody")));
    }

    [Fact]
    public void ChoosesMostRecentAccount()
    {
        // Act
        var accounts = Steam.Accounts();
        var chosen = Steam.ChooseAccount();

        // Assert
        Assert.Equal(2, accounts.Count);
        Assert.Equal(new SteamAccount(Account, "Deck User", true), chosen);
        Assert.Equal(999u, Steam.ChooseAccount(999).Id);
        Assert.Throws<AccountChoiceException>(() => Steam.ChooseAccount(4));
    }

    [Fact]
    public void AsksWhenSeveralAccountsAndNoneMostRecent()
    {
        // Arrange
        File.Delete(Path.Combine(_root, "config", "loginusers.vdf"));
        Directory.CreateDirectory(Path.Combine(_root, "userdata", "999"));

        // Act
        var e = Assert.Throws<AccountChoiceException>(() => Steam.ChooseAccount());

        // Assert
        Assert.Equal([999u, Account], e.Accounts.Select(a => a.Id));
    }

    [Fact]
    public void CompatToolsPreferExperimentalAndOfferOnlyInstalled()
    {
        // Act
        var tools = Steam.CompatTools();

        // Assert
        Assert.Equal("proton_experimental", tools.Suggested);
        Assert.Equal(["proton_experimental", "proton_9", "GE-Proton9-20"], tools.Choices());
        Assert.Null(CompatTools.ValveToolName("Proton 6.3"));
        Assert.Equal("proton_hotfix", CompatTools.ValveToolName("Proton Hotfix"));
    }

    [Fact]
    public void AddShortcutWritesBothFilesWithBackups()
    {
        // Arrange
        var configBefore = File.ReadAllText(Steam.ConfigPath);

        // Act
        var appId = Steam.AddShortcut(Account, Heroes, "proton_experimental");

        // Assert
        Assert.Equal(Heroes.AppId, appId);
        Assert.Equal(Heroes.ExeField, Assert.Single(Steam.ListShortcuts(Account)).ExeField);
        var mapping = VdfText.Parse(File.ReadAllText(Steam.ConfigPath))
            .GetPath("InstallConfigStore", "Software", "Valve", "Steam", "CompatToolMapping")!;
        Assert.Equal("proton_experimental", mapping.GetPath(appId.ToString())!.GetString("name"));
        Assert.Equal("GE-Proton9-20", mapping.GetPath("111")!.GetString("name")); // others untouched
        Assert.Equal(configBefore, File.ReadAllText(Steam.ConfigPath + SteamInstall.BackupSuffix));
        Assert.False(File.Exists(Steam.ShortcutsPath(Account) + SteamInstall.BackupSuffix)); // nothing to back up
    }

    [Fact]
    public void RefusesToWriteWhileSteamRuns()
    {
        // Arrange
        _steamRunning = true;
        var before = File.ReadAllText(Steam.ConfigPath);

        // Act & Assert
        Assert.Throws<SteamRunningException>(() => Steam.AddShortcut(Account, Heroes, "proton_experimental"));
        Assert.Equal(before, File.ReadAllText(Steam.ConfigPath));
        Assert.False(File.Exists(Steam.ShortcutsPath(Account)));
    }

    [Fact]
    public void DamagedShortcutsFileIsNeverRewritten()
    {
        // Arrange
        var path = Steam.ShortcutsPath(Account);
        File.WriteAllBytes(path, [0x00, (byte)'s', 0x00, 0x09]);

        // Act & Assert
        Assert.Throws<FormatException>(() => Steam.AddShortcut(Account, Heroes, "proton_experimental"));
        Assert.Equal([0x00, (byte)'s', 0x00, 0x09], File.ReadAllBytes(path));
    }

    [Fact]
    public void SetLaunchOptionsUpdatesTheEntry()
    {
        // Arrange
        Steam.AddShortcut(Account, Heroes, "proton_experimental");

        // Act
        var found = Steam.SetLaunchOptions(Account, Heroes.AppId, "WINEDLLOVERRIDES=\"dsound=n,b\" %command%");

        // Assert
        Assert.True(found);
        Assert.Equal("WINEDLLOVERRIDES=\"dsound=n,b\" %command%", Steam.ListShortcuts(Account)[0].LaunchOptions);
        Assert.False(Steam.SetLaunchOptions(Account, 1, ""));
    }

    [Fact]
    public void PrefixPaths()
    {
        // Act
        var appData = Steam.AppDataDir(0x8000_0001);

        // Assert
        Assert.Equal(Path.Combine(_root, "steamapps", "compatdata", "2147483649", "pfx", "drive_c", "users", "steamuser", "AppData", "Roaming"), appData);
        Assert.False(Steam.PrefixReady(0x8000_0001));
        File.WriteAllText(Path.Combine(Steam.PrefixDir(0x8000_0001), "pfx", "system.reg").CreateParent(), "");
        Assert.True(Steam.PrefixReady(0x8000_0001));
    }
}

internal static class PathTestExtensions
{
    /// <summary>Creates the parent folder of a file path and returns the path.</summary>
    public static string CreateParent(this string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}
