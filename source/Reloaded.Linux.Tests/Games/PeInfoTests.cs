using Reloaded.Linux.Core.Games;

namespace Reloaded.Linux.Tests.Games;

public class PeInfoTests
{
    /// <summary>A synthetic PE header with the given machine and section names; no real executable bytes.</summary>
    internal static byte[] FakePe(ushort machine, params string[] sections)
    {
        var bytes = new List<byte>(new byte[0x80]);
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        bytes[0x3C] = 0x80;
        var coff = new byte[24];
        "PE\0\0"u8.CopyTo(coff);
        BitConverter.GetBytes(machine).CopyTo(coff, 4);
        BitConverter.GetBytes((ushort)sections.Length).CopyTo(coff, 6);
        bytes.AddRange(coff); // optional header size 0
        foreach (var name in sections)
        {
            var section = new byte[40];
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(section, 0);
            bytes.AddRange(section);
        }
        return bytes.ToArray();
    }

    [Fact]
    public void DetectsSafeDiscSectionsAndX86()
    {
        // Act
        var info = PeInfo.Read(new MemoryStream(FakePe(0x014C, ".text", ".rdata", "stxt774", "stxt371")));

        // Assert
        Assert.Equal(PeArchitecture.X86, info.Architecture);
        Assert.Equal([".text", ".rdata", "stxt774", "stxt371"], info.Sections);
        Assert.True(info.SafeDiscProtected);
    }

    [Fact]
    public void UnprotectedX64()
    {
        // Act
        var info = PeInfo.Read(new MemoryStream(FakePe(0x8664, ".text", ".rdata", ".data")));

        // Assert
        Assert.Equal(PeArchitecture.X64, info.Architecture);
        Assert.False(info.SafeDiscProtected);
    }

    [Theory]
    [InlineData(new byte[] { (byte)'M', (byte)'Z' })]
    [InlineData(new byte[] { (byte)'P', (byte)'K', 3, 4 })]
    public void RejectsNonPe(byte[] data)
    {
        // Act & Assert
        Assert.Throws<InvalidDataException>(() => PeInfo.Read(new MemoryStream(data)));
    }
}
