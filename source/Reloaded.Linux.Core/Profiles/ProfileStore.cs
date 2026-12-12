using System.Reflection;
using System.Text.Json;

namespace Reloaded.Linux.Core.Profiles;

/// <summary>
/// Finds game profiles: <c>&lt;userDir&gt;/&lt;appid&gt;.json</c> first, then the embedded ones.
/// </summary>
public sealed class ProfileStore
{
    private static readonly Assembly Assembly = typeof(ProfileStore).Assembly;
    private readonly string? _userDir;

    /// <param name="userDir">Folder with user or community profiles that override the embedded ones. Optional.</param>
    public ProfileStore(string? userDir = null) => _userDir = userDir;

    /// <summary>The profile for <paramref name="appId"/>, or null when the game has none.</summary>
    public GameProfile? Find(string appId)
    {
        var fileName = appId.ToLowerInvariant() + ".json";

        if (_userDir != null)
        {
            var userPath = Path.Combine(_userDir, fileName);
            if (File.Exists(userPath))
                return Parse(File.ReadAllBytes(userPath), userPath);
        }

        using var stream = Assembly.GetManifestResourceStream("Profiles/" + fileName);
        if (stream == null)
            return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Parse(buffer.ToArray(), "embedded " + fileName);
    }

    /// <summary>The exact bytes of a <see cref="DefaultFile"/>: from the user dir if present there, else embedded.</summary>
    public byte[] ReadResource(string resource)
    {
        if (_userDir != null)
        {
            var userPath = Path.Combine(_userDir, resource);
            if (File.Exists(userPath))
                return File.ReadAllBytes(userPath);
        }

        using var stream = Assembly.GetManifestResourceStream("Profiles/" + resource)
            ?? throw new FileNotFoundException($"Profile resource \"{resource}\" not found.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static GameProfile Parse(byte[] json, string source)
    {
        try
        {
            return JsonSerializer.Deserialize<GameProfile>(json, GameProfile.JsonOptions)
                ?? throw new InvalidDataException($"Profile {source} is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Profile {source} is not valid: {e.Message}", e);
        }
    }
}
