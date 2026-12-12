using Reloaded.Linux.Core.Games;
using Reloaded.Mod.Loader.Community.Config;
using Reloaded.Mod.Loader.Community.Utility;
using Index = Reloaded.Mod.Loader.Community.Config.Index;

namespace Reloaded.Linux.Tests.Games;

/// <summary>Uses this test assembly as the "exe": a real PE32 (AnyCPU) that imports mscoree.dll. No game files.</summary>
public class ExeIdentifierTests
{
    private static readonly string Exe = typeof(ExeIdentifierTests).Assembly.Location;

    private static async Task<string> HashOf(string path)
    {
        await using var stream = File.OpenRead(path);
        return Hashing.ToString(await Hashing.FromStreamAsync(stream));
    }

    [Fact]
    public async Task OfflineIdentifiesHeadersAndDefaultAppId()
    {
        // Act
        var identity = await ExeIdentifier.IdentifyAsync(Exe, index: null);

        // Assert
        Assert.Equal(Path.GetFileName(Exe).ToLowerInvariant(), identity.AppId);
        Assert.Equal(PeArchitecture.X86, identity.Pe.Architecture);
        Assert.Contains("mscoree.dll", identity.Imports, StringComparer.OrdinalIgnoreCase);
        Assert.False(identity.Pe.SafeDiscProtected);
        Assert.False(identity.Recognised);
    }

    [Fact]
    public async Task HashMatchInIndexIsRecognised()
    {
        // Arrange
        var index = new Index();
        index.HashToAppDictionary[await HashOf(Exe)] = [new IndexAppEntry { AppName = "Test Game", FilePath = "t.json.br" }];

        // Act
        var identity = await ExeIdentifier.IdentifyAsync(Exe, index);

        // Assert
        Assert.True(identity.Recognised);
        Assert.Equal("Test Game", Assert.Single(identity.IndexMatches).AppName);
    }

    [Fact]
    public async Task AppIdMatchWithWrongHashIsNotRecognised()
    {
        // Arrange
        var index = new Index();
        index.IdToApps[Path.GetFileName(Exe).ToLowerInvariant()] = [new IndexAppEntry { AppName = "Other Version" }];

        // Act
        var identity = await ExeIdentifier.IdentifyAsync(Exe, index);

        // Assert
        Assert.Single(identity.IndexMatches);
        Assert.False(identity.HashMatches);
        Assert.False(identity.Recognised);
    }
}
