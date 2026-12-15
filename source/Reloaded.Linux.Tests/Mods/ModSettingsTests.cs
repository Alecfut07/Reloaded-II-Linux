using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Reloaded.Linux.Core.Install;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Tests.Steam;
using Reloaded.Mod.Loader.IO.Config;

namespace Reloaded.Linux.Tests.Mods.SettingsFixture
{
    // The shape of the Reloaded mod template's settings (as in Graphics Essentials and SH:FE), compiled into this
    // test assembly so ModSettings can read it as a "mod DLL".
    public class Configurable<TParent> where TParent : Configurable<TParent>, new()
    {
        [JsonIgnore, Browsable(false)]
        public string FilePath { get; set; } = "";
    }

    public class Config : Configurable<Config>
    {
        [DisplayName("Width"), Description("Width of the game window, in pixels"), DefaultValue(1280)]
        public int Width { get; set; } = 1280;

        [Category("Common Settings"), DisplayName("Demo Gameplay"), DefaultValue(true)]
        public bool DemoMode { get; set; } = true;

        [DisplayName("Aspect Ratio Limit"), DefaultValue(1.3333334f)]
        public float AspectRatioLimit { get; set; } = 1.3333334f;

        [DisplayName("HUD Style"), DefaultValue(Styles.Windows)]
        public Styles HUDStyle { get; set; }

        [DisplayName("Volume")]
        public byte Volume { get; set; } = 90;

        [DisplayName("Default Settings")]
        public DefaultSettings DefaultSettings { get; set; } = new();

        public enum Styles { Windows, GameCube, XBOX }
    }

    public class DefaultSettings
    {
        [DisplayName("Full Screen"), DefaultValue(false)]
        public bool Fullscreen { get; set; }
    }

    // Like Graphics Essentials: not the template's "Config.json".
    public class Configurator
    {
        private const string ConfigFileName = "Graphics.json";
        public string ConfigFolder { get; private set; } = "";
        public string ConfigPath => System.IO.Path.Combine(ConfigFolder, ConfigFileName);
        public void SetConfigDirectory(string configDirectory) => ConfigFolder = configDirectory;
    }
}

namespace Reloaded.Linux.Tests.Mods
{
    public sealed class ModSettingsTests : IDisposable
    {
        private readonly string _tmp = Directory.CreateTempSubdirectory("rl-settings-").FullName;
        private readonly HostLayout _layout;
        private readonly string _modFolder;
        private readonly ModConfig _config;

        public ModSettingsTests()
        {
            _layout = new HostLayout(Path.Combine(_tmp, "data"));
            _modFolder = Path.Combine(_layout.ModsDir, "test.mod");
            Directory.CreateDirectory(_modFolder);
            // ModDll is relative in real mods; an absolute path to this test assembly works the same.
            _config = new ModConfig { ModId = "test.mod", ModDll = typeof(SettingsFixture.Config).Assembly.Location };
        }

        public void Dispose() => Directory.Delete(_tmp, recursive: true);

        [Fact]
        public void ReadsSettingsFromTheDllWithoutRunningIt()
        {
            // Act
            var schema = ModSettings.Read(_layout, _modFolder, _config);

            // Assert
            Assert.NotNull(schema);
            // V2 configurator: user folder; the file name is the one in the configurator's code.
            Assert.Equal(Path.Combine(_layout.ModUserConfigDir, "test.mod", "Graphics.json"), schema.ConfigPath);
            Assert.Equal(["Width", "DemoMode", "AspectRatioLimit", "HUDStyle", "Volume", "DefaultSettings.Fullscreen"], schema.Settings.Select(s => s.Key));
            var width = schema.Settings[0];
            Assert.Equal((SettingKind.Integer, "Width of the game window, in pixels", 1280L), (width.Kind, width.Description, width.Default!.GetValue<long>()));
            Assert.Equal("Common Settings", schema.Settings[1].Category);
            Assert.Equal(1.3333334, schema.Settings[2].Default!.GetValue<double>());
            Assert.Equal(["Windows", "GameCube", "XBOX"], schema.Settings[3].Choices.Select(c => c.Name));
            Assert.Equal((0L, 255L), (schema.Settings[4].Minimum, schema.Settings[4].Maximum));
            Assert.Null(schema.Settings[4].Default); // only the mod knows (90)
            Assert.Equal("Default Settings", schema.Settings[5].Category);
        }

        [Fact]
        public void SaveKeepsUnknownPropertiesAndEnumStyle()
        {
            // Arrange: the file the mod wrote on its first run (enum as a name, plus a property we don't show)
            var schema = ModSettings.Read(_layout, _modFolder, _config)!;
            File.WriteAllText(schema.ConfigPath.CreateParent(), """
                { "width": 1920, "HUDStyle": "Windows", "Secret": 42, "DefaultSettings": { "Fullscreen": false, "Language": 1 } }
                """);
            var values = ModSettings.Load(schema);
            Assert.Equal(1920, values["Width"]!.GetValue<long>()); // file's value, matched case-insensitively
            Assert.Null(values["Volume"]); // unknown: not in the file, no declared default

            // Act
            values["HUDStyle"] = JsonValue.Create(2L);
            values["DefaultSettings.Fullscreen"] = JsonValue.Create(true);
            ModSettings.Save(schema, values);

            // Assert
            var saved = JsonNode.Parse(File.ReadAllText(schema.ConfigPath))!.AsObject();
            Assert.Equal("XBOX", saved["HUDStyle"]!.GetValue<string>());
            Assert.Equal(42, saved["Secret"]!.GetValue<int>());
            Assert.Equal(1920, saved["width"]!.GetValue<int>());
            Assert.False(saved.ContainsKey("Volume"));
            Assert.True(saved["DefaultSettings"]!["Fullscreen"]!.GetValue<bool>());
            Assert.Equal(1, saved["DefaultSettings"]!["Language"]!.GetValue<int>());
        }

        [Fact]
        public void RuntimeLibraryFilesAreFound()
        {
            // Act & Assert: without them no mod shows settings (e.g. after a single-file publish)
            Assert.NotNull(ModSettings.RuntimeDirectory);
            Assert.True(File.Exists(Path.Combine(ModSettings.RuntimeDirectory, "System.Runtime.dll")));
        }

        [Fact]
        public void ValuesSavedUnderTheWrongNameMoveToTheModsFile()
        {
            // Arrange: an older app version saved to Config.json; the mod wrote its defaults to Graphics.json
            var schema = ModSettings.Read(_layout, _modFolder, _config)!;
            var dir = Path.GetDirectoryName(schema.ConfigPath)!;
            File.WriteAllText(Path.Combine(dir, "Config.json").CreateParent(), """{ "Width": 1280, "DefaultSettings": { "Fullscreen": true } }""");
            File.WriteAllText(schema.ConfigPath, """{ "Width": 1920, "DemoMode": true, "ModOnly": 7, "DefaultSettings": { "Fullscreen": false, "Language": 1 } }""");

            // Act
            var moved = ModSettings.MoveMisplacedValues(schema);

            // Assert
            Assert.True(moved);
            Assert.False(File.Exists(Path.Combine(dir, "Config.json")));
            var saved = JsonNode.Parse(File.ReadAllText(schema.ConfigPath))!;
            Assert.Equal(1280, saved["Width"]!.GetValue<int>());
            Assert.True(saved["DefaultSettings"]!["Fullscreen"]!.GetValue<bool>());
            Assert.Equal(7, saved["ModOnly"]!.GetValue<int>()); // the mod's own properties kept
            Assert.False(ModSettings.MoveMisplacedValues(schema)); // once
        }

        [Fact]
        public void AFileWithForeignPropertiesIsLeftAlone()
        {
            // Arrange: a Config.json that isn't ours (has a property the schema doesn't know)
            var schema = ModSettings.Read(_layout, _modFolder, _config)!;
            var stray = Path.Combine(Path.GetDirectoryName(schema.ConfigPath)!, "Config.json");
            File.WriteAllText(stray.CreateParent(), """{ "Width": 1, "SomethingElse": true }""");

            // Act & Assert
            Assert.False(ModSettings.MoveMisplacedValues(schema));
            Assert.True(File.Exists(stray));
        }

        [Fact]
        public void ModWithoutManagedDllHasNoSettings()
        {
            // Act & Assert
            Assert.Null(ModSettings.Read(_layout, _modFolder, new ModConfig { ModId = "assets.only" }));
        }
    }
}
