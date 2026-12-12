using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reloaded.Linux.Core.Steam;

/// <summary>
/// Read-only view of sh-pc-installer's <c>&lt;install dir&gt;/shinstall-manifest.json</c>. When it records a
/// <c>steam_shortcut</c>, we adopt that shortcut (and so its prefix and saves) instead of adding our own.
/// We never write this file: sh-pc-installer's uninstall relies on it.
/// </summary>
public sealed record ShinstallManifest
{
    /// <summary>File name in the install directory.</summary>
    public const string FileName = "shinstall-manifest.json";

    /// <summary>The manifest format version we understand.</summary>
    public const uint SupportedVersion = 1;

    /// <summary>Manifest format version.</summary>
    [JsonPropertyName("version")]
    public uint Version { get; init; }

    /// <summary>The non-Steam shortcut sh-pc-installer added, if any.</summary>
    [JsonPropertyName("steam_shortcut")]
    public ShinstallShortcut? SteamShortcut { get; init; }

    /// <summary>
    /// Loads the manifest next to the game exe, or null when there is none or it is a version we don't know.
    /// A damaged manifest is treated as absent: adopting is an optimisation, never required.
    /// </summary>
    public static ShinstallManifest? TryLoad(string installDir)
    {
        var path = Path.Combine(installDir, FileName);
        if (!File.Exists(path))
            return null;
        try
        {
            var manifest = JsonSerializer.Deserialize<ShinstallManifest>(File.ReadAllBytes(path));
            return manifest?.Version == SupportedVersion ? manifest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A shortcut recorded by sh-pc-installer.</summary>
/// <param name="AppId">The shortcut's app id, which also names its Proton prefix.</param>
/// <param name="Account">The 32-bit Steam account id whose library holds it.</param>
public sealed record ShinstallShortcut(
    [property: JsonPropertyName("appid")] uint AppId,
    [property: JsonPropertyName("account")] uint Account);
