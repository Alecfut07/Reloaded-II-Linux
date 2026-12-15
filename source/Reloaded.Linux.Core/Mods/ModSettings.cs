using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reloaded.Linux.Core.Install;
using Reloaded.Mod.Loader.IO.Config;

namespace Reloaded.Linux.Core.Mods;

/// <summary>The editor a setting needs.</summary>
public enum SettingKind
{
    /// <summary>On/off.</summary>
    Toggle,

    /// <summary>Whole number within <see cref="ModSetting.Minimum"/>..<see cref="ModSetting.Maximum"/>.</summary>
    Integer,

    /// <summary>Decimal number.</summary>
    Decimal,

    /// <summary>Free text.</summary>
    Text,

    /// <summary>One of <see cref="ModSetting.Choices"/>.</summary>
    Choice,
}

/// <summary>A named value of an enum setting.</summary>
/// <param name="Name">The enum member's name (what <c>JsonStringEnumConverter</c> writes).</param>
/// <param name="Value">Its number.</param>
public sealed record SettingChoice(string Name, long Value);

/// <summary>One editable value in a mod's config file.</summary>
public sealed record ModSetting
{
    /// <summary>JSON property path in the config file (more than one part for a nested object's member).</summary>
    public required IReadOnlyList<string> Path { get; init; }

    /// <summary>Label (<c>[DisplayName]</c>, else the property name).</summary>
    public required string DisplayName { get; init; }

    /// <summary><c>[Description]</c>, if any.</summary>
    public string? Description { get; init; }

    /// <summary><c>[Category]</c>, or the nested object's display name.</summary>
    public string? Category { get; init; }

    /// <summary>Editor.</summary>
    public required SettingKind Kind { get; init; }

    /// <summary><c>[DefaultValue]</c> as JSON, or null when the mod doesn't declare one.</summary>
    public JsonNode? Default { get; init; }

    /// <summary>Choices for <see cref="SettingKind.Choice"/>.</summary>
    public IReadOnlyList<SettingChoice> Choices { get; init; } = [];

    /// <summary>Range for <see cref="SettingKind.Integer"/> (from the property's type).</summary>
    public long Minimum { get; init; }

    /// <summary>Range for <see cref="SettingKind.Integer"/>.</summary>
    public long Maximum { get; init; }

    /// <summary>Key for UI state, e.g. <c>DefaultSettings.Language</c>.</summary>
    public string Key => string.Join('.', Path);
}

/// <summary>A mod's settings: what they are and the file they live in.</summary>
/// <param name="ConfigPath">The JSON file the mod reads (it may not exist until the mod's first run).</param>
/// <param name="Settings">The settings, in declaration order.</param>
public sealed record ModSettingsSchema(string ConfigPath, IReadOnlyList<ModSetting> Settings);

/// <summary>
/// Reads and writes the settings of C# Reloaded mods without running them. Such a mod declares its settings as a
/// class deriving from <c>Configurable&lt;T&gt;</c> (from the Reloaded mod template), whose public properties carry
/// <c>[DisplayName]</c>, <c>[Description]</c>, <c>[Category]</c> and <c>[DefaultValue]</c>; the Windows launcher shows
/// them in a property grid by loading the DLL. Here the DLL is only inspected as metadata
/// (<see cref="MetadataLoadContext"/>), so nothing in it executes and Windows-only dependencies don't matter.
/// <para>
/// Where the values live is the mod's choice. Template configurators from V2 on (<c>SetConfigDirectory</c>) use the
/// user config folder <c>User/Mods/&lt;ModId&gt;/Config.json</c>; older ones use <c>Config.json</c> in the mod folder.
/// An existing file wins over the rule.
/// </para>
/// </summary>
public static class ModSettings
{
    /// <summary>The template's config file name, used when a mod's own can't be found in its code.</summary>
    public const string ConfigFileName = "Config.json";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// The folder with the .NET base library files (<c>System.Private.CoreLib.dll</c>, <c>System.Runtime.dll</c>, …)
    /// that a mod's DLL is read against, or null when they aren't on disk. A normal (folder) publish, like the
    /// Flatpak's, has them next to the app; a single-file publish packs them into the executable, and then no mod
    /// shows settings. The app's project forbids single-file publishing for this reason.
    /// </summary>
    public static string? RuntimeDirectory { get; } = new[]
        {
            RuntimeEnvironment.GetRuntimeDirectory(),
            Path.GetDirectoryName(typeof(object).Assembly.Location),
            AppContext.BaseDirectory,
        }
        .FirstOrDefault(d => !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "System.Private.CoreLib.dll")));

    /// <summary>
    /// The mod's settings, or null when it has none we can show (no managed DLL, no <c>Configurable</c> class, or a
    /// custom settings window, like Heroes Controller Hook's).
    /// </summary>
    public static ModSettingsSchema? Read(HostLayout layout, string modFolder, ModConfig config)
    {
        var dll = ManagedDll(modFolder, config);
        if (dll == null)
            return null;

        try
        {
            if (RuntimeDirectory == null)
                return null;
            var paths = Directory.GetFiles(RuntimeDirectory, "*.dll").ToList();
            var names = new HashSet<string>(paths.Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(dll)!, "*.dll"))
                if (names.Add(Path.GetFileName(file)))
                    paths.Add(file);
            if (!paths.Contains(dll))
                paths.Add(dll);

            using var context = new MetadataLoadContext(new PathAssemblyResolver(paths));
            var types = LoadableTypes(context.LoadFromAssemblyPath(dll));

            var configType = types
                .Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false } && DerivesFromConfigurable(t))
                .OrderBy(t => t.Name == "Config" ? 0 : 1)
                .FirstOrDefault();
            if (configType == null)
                return null;

            var settings = new List<ModSetting>();
            Collect(configType, [], null, settings, depth: 0);
            if (settings.Count == 0)
                return null;

            var configurators = types.Where(t => !t.IsInterface && DeclaresSetConfigDirectory(t)).ToList();
            var usesUserFolder = configurators.Count > 0;
            var fileName = ConfigFileNameIn(dll, configurators.Select(t => t.FullName!).Append(configType.FullName!)) ?? ConfigFileName;
            return new ModSettingsSchema(ConfigPath(layout, modFolder, config.ModId, usesUserFolder, fileName), settings);
        }
        catch (Exception e) when (e is BadImageFormatException or FileNotFoundException or FileLoadException or TypeLoadException)
        {
            return null;
        }
    }

    /// <summary>Where a mod keeps <c>Config.json</c> (an existing file wins).</summary>
    public static string ConfigPath(HostLayout layout, string modFolder, string modId, bool usesUserFolder, string fileName = ConfigFileName)
    {
        var user = Path.Combine(layout.ModUserConfigDir, Reloaded.Mod.Loader.IO.Utility.IOEx.ForceValidFilePath(modId), fileName);
        var local = Path.Combine(modFolder, fileName);
        if (File.Exists(user))
            return user;
        if (File.Exists(local))
            return local;
        return usesUserFolder ? user : local;
    }

    /// <summary>
    /// Current values: the file's where present, else the declared default, else null (the mod's built-in default,
    /// which only running the mod would reveal; after its first launch the file has every value).
    /// </summary>
    public static Dictionary<string, JsonNode?> Load(ModSettingsSchema schema)
    {
        var root = ReadFile(schema.ConfigPath);
        return schema.Settings.ToDictionary(s => s.Key, s => Find(root, s.Path)?.DeepClone() ?? s.Default?.DeepClone());
    }

    /// <summary>
    /// Writes <paramref name="values"/> into the config file, keeping every other property (and its formatting
    /// choices, e.g. enums as names or numbers) as the mod wrote it. A null value leaves the property out (or as is).
    /// </summary>
    public static void Save(ModSettingsSchema schema, IReadOnlyDictionary<string, JsonNode?> values)
    {
        var root = ReadFile(schema.ConfigPath) ?? new JsonObject();
        foreach (var setting in schema.Settings)
        {
            if (!values.TryGetValue(setting.Key, out var value) || value == null)
                continue;

            var parent = root;
            foreach (var part in setting.Path.Take(setting.Path.Count - 1))
            {
                var key = ExistingKey(parent, part);
                if (parent[key] is not JsonObject child)
                    parent[key] = child = new JsonObject();
                parent = child;
            }

            var name = ExistingKey(parent, setting.Path[^1]);
            // Enums: keep the file's style (the template's JsonStringEnumConverter reads both; plain ones only numbers).
            if (setting.Kind == SettingKind.Choice && parent[name] is JsonValue old && old.GetValueKind() == JsonValueKind.String
                && value.GetValueKind() == JsonValueKind.Number)
            {
                var number = value.GetValue<long>();
                value = setting.Choices.FirstOrDefault(c => c.Value == number)?.Name is { } choiceName ? JsonValue.Create(choiceName) : value;
            }
            parent[name] = value.DeepClone();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(schema.ConfigPath)!);
        var temp = schema.ConfigPath + ".partial";
        File.WriteAllText(temp, root.ToJsonString(WriteOptions));
        File.Move(temp, schema.ConfigPath, overwrite: true);
    }

    /// <summary>
    /// Fixes settings that an earlier version of this app saved under the template's name (<c>Config.json</c>) when
    /// the mod uses another (<c>Graphics.json</c>), or another case (<c>config.json</c>; Wine ignores case, so two
    /// such files make the mod's choice unpredictable). A stray file whose properties are all this mod's settings
    /// was ours: its values move into the real file, and it's deleted. Returns whether anything moved.
    /// </summary>
    public static bool MoveMisplacedValues(ModSettingsSchema schema)
    {
        var dir = Path.GetDirectoryName(schema.ConfigPath)!;
        if (!Directory.Exists(dir))
            return false;
        var target = Path.GetFileName(schema.ConfigPath);
        var stray = Directory.EnumerateFiles(dir)
            .FirstOrDefault(f => Path.GetFileName(f) is var name && name != target
                                 && (name.Equals(ConfigFileName, StringComparison.OrdinalIgnoreCase) || name.Equals(target, StringComparison.OrdinalIgnoreCase)));
        if (stray == null || ReadFile(stray) is not { } strayValues)
            return false;

        var known = new HashSet<string>(schema.Settings.Select(x => x.Path[0]), StringComparer.OrdinalIgnoreCase);
        if (strayValues.Count == 0 || strayValues.Any(p => !known.Contains(p.Key)))
            return false; // not written by us: leave it

        var values = Load(schema);
        foreach (var setting in schema.Settings)
            if (Find(strayValues, setting.Path) is { } value)
                values[setting.Key] = value.DeepClone();
        // Delete before saving: on a case-insensitive file system the "stray" file may be the target itself.
        File.Delete(stray);
        Save(schema, values);
        return true;
    }

    /// <summary>The numeric value of a choice setting's current value, which may be stored as a name or a number.</summary>
    public static long? ChoiceValue(ModSetting setting, JsonNode? value)
    {
        if (value is not JsonValue v)
            return null;
        if (v.GetValueKind() == JsonValueKind.Number)
            return v.GetValue<long>();
        if (v.GetValueKind() == JsonValueKind.String)
            return setting.Choices.FirstOrDefault(c => c.Name.Equals(v.GetValue<string>(), StringComparison.OrdinalIgnoreCase))?.Value;
        return null;
    }

    /// <summary>
    /// The settings file name a mod's own code uses, e.g. Graphics Essentials' <c>"Graphics.json"</c> (template
    /// mods use <c>"Config.json"</c>, but nothing forces it). It's the <c>.json</c> string literal (<c>ldstr</c>) in the
    /// configurator's methods, which build the path as <c>Path.Combine(ConfigFolder, "&lt;name&gt;.json")</c>; a
    /// <c>const</c> is inlined there too. Null when there's none, or several.
    /// </summary>
    /// <param name="dll">The mod's DLL.</param>
    /// <param name="typeNames">Full names of the types to look in (configurators first).</param>
    internal static string? ConfigFileNameIn(string dll, IEnumerable<string> typeNames)
    {
        using var stream = File.OpenRead(dll);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        if (!pe.HasMetadata)
            return null;
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);

        var wanted = typeNames.ToList();
        foreach (var typeName in wanted)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                var fullName = FullName(reader, type);
                // Lambdas and iterators of the type live in nested compiler-generated types ("Configurator+<>c").
                if (fullName != typeName && !fullName.StartsWith(typeName + "+", StringComparison.Ordinal))
                    continue;
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    if (method.RelativeVirtualAddress == 0)
                        continue;
                    var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
                    if (il == null)
                        continue;
                    foreach (var literal in StringLiterals(reader, il))
                        if (literal.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && IsSettingsFileName(literal))
                            names.Add(literal);
                }
            }
            if (names.Count == 1)
                return names.First();
            if (names.Count > 1)
                return names.FirstOrDefault(n => n.Equals(ConfigFileName, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static bool IsSettingsFileName(string name) =>
        !name.Contains('/') && !name.Contains('\\')
        && !name.Equals("ModConfig.json", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("ModUserConfig.json", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// String literals loaded by <c>ldstr</c> (0x72 + a user-string token, 0x70xxxxxx). A plain byte scan can meet
    /// 0x72 inside another instruction's operand; requiring a valid user-string token filters those out.
    /// </summary>
    private static IEnumerable<string> StringLiterals(System.Reflection.Metadata.MetadataReader reader, byte[] il)
    {
        var heapSize = reader.GetHeapSize(System.Reflection.Metadata.Ecma335.HeapIndex.UserString);
        for (var x = 0; x + 4 < il.Length; x++)
        {
            if (il[x] != 0x72 || il[x + 4] != 0x70)
                continue;
            var offset = il[x + 1] | il[x + 2] << 8 | il[x + 3] << 16;
            if (offset <= 0 || offset >= heapSize)
                continue;
            string value;
            try
            {
                value = reader.GetUserString(System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(offset));
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            yield return value;
        }
    }

    private static string FullName(System.Reflection.Metadata.MetadataReader reader, System.Reflection.Metadata.TypeDefinition type)
    {
        var name = reader.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
            return FullName(reader, reader.GetTypeDefinition(declaring)) + "+" + name;
        var ns = reader.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private static string? ManagedDll(string modFolder, ModConfig config)
    {
        foreach (var relative in new[] { config.ModDll, config.ModR2RManagedDll32, config.ModR2RManagedDll64 })
        {
            if (string.IsNullOrWhiteSpace(relative))
                continue;
            var path = Path.GetFullPath(Path.Combine(modFolder, relative.Replace('\\', '/')));
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static List<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes().ToList();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.Where(t => t != null).ToList()!;
        }
    }

    private static bool DerivesFromConfigurable(Type type)
    {
        try
        {
            for (var t = type.BaseType; t != null; t = t.BaseType)
                if (t.IsGenericType && t.Name == "Configurable`1")
                    return true;
        }
        catch (FileNotFoundException) { /* base type in an assembly we don't have */ }
        return false;
    }

    /// <summary>
    /// Whether a type is a V2+ configurator (it has <c>IConfiguratorV2.SetConfigDirectory</c>). Checked by method
    /// name, because the interface lives in <c>Reloaded.Mod.Interfaces.dll</c>, which mods usually don't ship (the
    /// loader provides it), so resolving the interface itself fails.
    /// </summary>
    private static bool DeclaresSetConfigDirectory(Type type)
    {
        try
        {
            return type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Any(m => m.Name == "SetConfigDirectory" || m.Name.EndsWith(".SetConfigDirectory", StringComparison.Ordinal));
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static void Collect(Type type, List<string> prefix, string? category, List<ModSetting> into, int depth)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken))
        {
            if (property.GetMethod == null || property.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length > 0)
                continue;

            var attributes = Attributes(property);
            if (attributes.ContainsKey("JsonIgnoreAttribute") || attributes.TryGetValue("BrowsableAttribute", out var browsable) && browsable is false)
                continue;

            var jsonName = attributes.TryGetValue("JsonPropertyNameAttribute", out var renamed) && renamed is string s ? s : property.Name;
            var display = attributes.TryGetValue("DisplayNameAttribute", out var d) && d is string ds && ds.Length > 0 ? ds : property.Name;
            var description = attributes.TryGetValue("DescriptionAttribute", out var desc) ? desc as string : null;
            var ownCategory = attributes.TryGetValue("CategoryAttribute", out var cat) ? cat as string : null;
            attributes.TryGetValue("DefaultValueAttribute", out var defaultValue);

            Type propertyType;
            try
            {
                propertyType = property.PropertyType;
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            var path = new List<string>(prefix) { jsonName };
            var setting = Describe(propertyType, path, display, description, ownCategory ?? category, defaultValue);
            if (setting != null)
            {
                into.Add(setting);
                continue;
            }

            // A nested settings object (e.g. Graphics Essentials' DefaultSettings): its members, one level deep.
            if (depth == 0 && (propertyType.IsClass || propertyType is { IsValueType: true, IsPrimitive: false, IsEnum: false })
                && !propertyType.IsArray && !propertyType.IsGenericType && propertyType.Assembly.GetName().Name != "System.Private.CoreLib")
                Collect(propertyType, path, display, into, depth + 1);
        }
    }

    private static ModSetting? Describe(Type type, List<string> path, string display, string? description, string? category, object? defaultValue)
    {
        var underlying = type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1" ? type.GetGenericArguments()[0] : type;

        if (underlying.IsEnum)
        {
            var choices = underlying.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(f => new SettingChoice(f.Name, Convert.ToInt64(f.GetRawConstantValue(), CultureInfo.InvariantCulture)))
                .ToList();
            JsonNode? def = defaultValue switch
            {
                null => null,
                string name => choices.FirstOrDefault(c => c.Name == name) is { } c ? JsonValue.Create(c.Value) : null,
                _ when IsNumber(defaultValue) => JsonValue.Create(Convert.ToInt64(defaultValue, CultureInfo.InvariantCulture)),
                _ => null,
            };
            return new ModSetting { Path = path, DisplayName = display, Description = description, Category = category, Kind = SettingKind.Choice, Choices = choices, Default = def };
        }

        (SettingKind Kind, long Min, long Max)? shape = underlying.FullName switch
        {
            "System.Boolean" => (SettingKind.Toggle, 0, 0),
            "System.Byte" => (SettingKind.Integer, byte.MinValue, byte.MaxValue),
            "System.SByte" => (SettingKind.Integer, sbyte.MinValue, sbyte.MaxValue),
            "System.Int16" => (SettingKind.Integer, short.MinValue, short.MaxValue),
            "System.UInt16" => (SettingKind.Integer, ushort.MinValue, ushort.MaxValue),
            "System.Int32" => (SettingKind.Integer, int.MinValue, int.MaxValue),
            "System.UInt32" => (SettingKind.Integer, uint.MinValue, uint.MaxValue),
            "System.Int64" => (SettingKind.Integer, long.MinValue, long.MaxValue),
            "System.Single" or "System.Double" or "System.Decimal" => (SettingKind.Decimal, 0, 0),
            "System.String" => (SettingKind.Text, 0, 0),
            _ => null,
        };
        if (shape is not var (kind, min, max))
            return null;

        JsonNode? value = defaultValue switch
        {
            null => null,
            bool b when kind == SettingKind.Toggle => JsonValue.Create(b),
            string s when kind == SettingKind.Text => JsonValue.Create(s),
            // [DefaultValue(1.3333334f)] → 1.3333334, not 1.33333337306976.
            float f when kind == SettingKind.Decimal => JsonValue.Create(double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)),
            _ when kind == SettingKind.Decimal && IsNumber(defaultValue) => JsonValue.Create(Convert.ToDouble(defaultValue, CultureInfo.InvariantCulture)),
            _ when kind == SettingKind.Integer && IsNumber(defaultValue) => JsonValue.Create(Convert.ToInt64(defaultValue, CultureInfo.InvariantCulture)),
            _ => null,
        };
        return new ModSetting { Path = path, DisplayName = display, Description = description, Category = category, Kind = kind, Default = value, Minimum = min, Maximum = max };
    }

    private static bool IsNumber(object value) => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    /// <summary>Attribute name → first constructor argument (or true when it has none).</summary>
    private static Dictionary<string, object?> Attributes(PropertyInfo property)
    {
        var result = new Dictionary<string, object?>();
        IList<CustomAttributeData> data;
        try
        {
            data = property.GetCustomAttributesData();
        }
        catch (FileNotFoundException)
        {
            return result;
        }

        foreach (var attribute in data)
        {
            string name;
            try
            {
                name = attribute.AttributeType.Name;
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            object? value = true;
            if (attribute.ConstructorArguments.Count == 1)
                value = attribute.ConstructorArguments[0].Value;
            else if (attribute.ConstructorArguments.Count == 2 && name == "DefaultValueAttribute")
                value = attribute.ConstructorArguments[1].Value; // DefaultValue(Type, string)
            result[name] = value;
        }
        return result;
    }

    private static JsonObject? ReadFile(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonNode? Find(JsonObject? root, IReadOnlyList<string> path)
    {
        JsonNode? node = root;
        foreach (var part in path)
        {
            if (node is not JsonObject obj)
                return null;
            node = obj[ExistingKey(obj, part)];
        }
        return node;
    }

    /// <summary>The file's spelling of a property name (System.Text.Json matches names case-insensitively only if asked).</summary>
    private static string ExistingKey(JsonObject obj, string name) =>
        obj.Select(p => p.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
}
