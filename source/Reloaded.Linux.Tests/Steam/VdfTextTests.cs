using Reloaded.Linux.Core.Steam;

namespace Reloaded.Linux.Tests.Steam;

public class VdfTextTests
{
    private const string SteamShaped = "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"key\"\t\t\"va\\\"lue\"\n\t}\n}\n";

    [Fact]
    public void SteamLayoutRoundTripsExactly()
    {
        // Act
        var map = VdfText.Parse(SteamShaped);

        // Assert
        Assert.Equal(SteamShaped, VdfText.Serialize(map));
        Assert.Equal("va\"lue", map.GetPath("installconfigstore", "SOFTWARE")!.GetString("Key"));
    }

    [Fact]
    public void AcceptsCommentsBomAndUnquotedTokens()
    {
        // Act
        var map = VdfText.Parse("﻿// comment\nroot { a 1 \"b\" \"two\" }");

        // Assert
        var root = map.GetPath("root")!;
        Assert.Equal("1", root.GetString("a"));
        Assert.Equal("two", root.GetString("b"));
    }

    [Theory]
    [InlineData("\"a\" { \"b\" \"c\"")]     // missing }
    [InlineData("}")]                       // unmatched }
    [InlineData("\"a\" \"b")]               // unterminated string
    [InlineData("\"a\" \"b\" [$WIN32]")]    // conditional
    [InlineData("\"a\"")]                   // key with no value
    public void RejectsMalformedText(string text)
    {
        // Act & Assert
        Assert.Throws<FormatException>(() => VdfText.Parse(text));
    }

    [Fact]
    public void EnsurePathCreatesAndSetReplacesInPlace()
    {
        // Arrange
        var map = VdfText.Parse("\"a\" { \"x\" \"1\" \"y\" \"2\" }");

        // Act
        map.EnsurePath("a").Set("X", new VdfNode.Str("9"));
        map.EnsurePath("b", "c").Set("z", new VdfNode.Str("3"));

        // Assert
        Assert.Equal(["x", "y"], map.GetPath("a")!.Select(e => e.Key));
        Assert.Equal("9", map.GetPath("a")!.GetString("x"));
        Assert.Equal("3", map.GetPath("b", "c")!.GetString("z"));
        Assert.Throws<FormatException>(() => map.EnsurePath("a", "x"));
    }
}
