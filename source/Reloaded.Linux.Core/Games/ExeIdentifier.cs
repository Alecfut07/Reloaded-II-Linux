using Reloaded.Mod.Loader.Community.Config;
using Reloaded.Mod.Loader.Community.Utility;
using CommunityIndex = Reloaded.Mod.Loader.Community.Config.Index;

namespace Reloaded.Linux.Core.Games;

/// <summary>What we know about a game exe before setting it up.</summary>
/// <param name="ExePath">The exe, with its real on-disk spelling.</param>
/// <param name="AppId">Reloaded AppId by convention (lowercase file name). The authoritative one is the matched
/// entry's <c>AppItem.AppId</c>, fetched with <c>IndexApi.GetApplicationAsync</c> during setup.</param>
/// <param name="Hash">xxHash64, upper-case hex (Reloaded's format).</param>
/// <param name="Pe">Architecture and sections (SafeDisc).</param>
/// <param name="Imports">DLLs the exe imports, for proxy selection.</param>
/// <param name="IndexMatches">Community index entries for this exe, by hash first, else by AppId.</param>
/// <param name="HashMatches">Whether <paramref name="IndexMatches"/> came from a hash match.</param>
public sealed record ExeIdentity(
    string ExePath,
    string AppId,
    string Hash,
    PeInfo Pe,
    IReadOnlyList<string> Imports,
    IReadOnlyList<IndexAppEntry> IndexMatches,
    bool HashMatches)
{
    /// <summary>The exe is known to the community index by its exact hash.</summary>
    public bool Recognised => HashMatches && IndexMatches.Count > 0;
}

/// <summary>Hashes an exe, reads its headers, and looks it up in the Reloaded community index.</summary>
public static class ExeIdentifier
{
    /// <summary>The Reloaded AppId convention for an exe: its file name in lower case.</summary>
    public static string DefaultAppId(string exePath) => Path.GetFileName(exePath).ToLowerInvariant();

    /// <summary>Identifies <paramref name="exePath"/>. Pass the downloaded index, or null when offline.</summary>
    public static async Task<ExeIdentity> IdentifyAsync(string exePath, CommunityIndex? index)
    {
        ulong hashValue;
        await using (var stream = File.OpenRead(exePath))
            hashValue = await Hashing.FromStreamAsync(stream);
        var hash = Hashing.ToString(hashValue);

        var pe = PeInfo.Read(exePath);

        var appId = DefaultAppId(exePath);
        List<IndexAppEntry> matches = [];
        var hashMatches = false;
        if (index != null)
            matches = index.FindApplication(hash, appId, out hashMatches);

        return new ExeIdentity(exePath, appId, hash, pe, pe.Imports, matches, hashMatches);
    }
}
