using System.Buffers.Binary;
using System.Text;

namespace Reloaded.Linux.Core.Games;

/// <summary>CPU architecture of a Windows executable.</summary>
public enum PeArchitecture
{
    /// <summary>Not x86 or x64.</summary>
    Other,

    /// <summary>32-bit x86 (<c>IMAGE_FILE_MACHINE_I386</c>).</summary>
    X86,

    /// <summary>64-bit x64 (<c>IMAGE_FILE_MACHINE_AMD64</c>).</summary>
    X64,
}

/// <summary>
/// Section names and architecture of a Windows executable, plus SafeDisc detection.
/// Detection only: nothing here ever modifies an executable. Same check as sh-pc-installer's <c>safedisc.rs</c>.
/// </summary>
/// <param name="Architecture">The machine type in the COFF header.</param>
/// <param name="Sections">PE section names in table order.</param>
public sealed record PeInfo(PeArchitecture Architecture, IReadOnlyList<string> Sections)
{
    /// <summary>
    /// SafeDisc adds sections named <c>stxt…</c> (<c>stxt774</c>, <c>stxt371</c> on the original Sonic Heroes disc).
    /// Proton cannot start such an exe; the user has to point us at an exe they already own.
    /// </summary>
    public bool SafeDiscProtected => Sections.Any(s => s.StartsWith("stxt", StringComparison.Ordinal));

    /// <summary>Reads the headers of <paramref name="path"/>.</summary>
    /// <exception cref="InvalidDataException">Not a PE file.</exception>
    public static PeInfo Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <inheritdoc cref="Read(string)"/>
    public static PeInfo Read(Stream stream)
    {
        Span<byte> dos = stackalloc byte[0x40];
        if (stream.ReadAtLeast(dos, dos.Length, throwOnEndOfStream: false) < dos.Length || dos[0] != 'M' || dos[1] != 'Z')
            throw new InvalidDataException("Not a Windows executable (no MZ header).");
        var peOffset = BinaryPrimitives.ReadUInt32LittleEndian(dos[0x3C..]);

        Span<byte> coff = stackalloc byte[24];
        stream.Seek(peOffset, SeekOrigin.Begin);
        if (stream.ReadAtLeast(coff, coff.Length, throwOnEndOfStream: false) < coff.Length || !coff[..4].SequenceEqual("PE\0\0"u8))
            throw new InvalidDataException("Not a Windows executable (no PE header).");

        var machine = BinaryPrimitives.ReadUInt16LittleEndian(coff[4..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(coff[6..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[20..]);

        stream.Seek(peOffset + 24L + optionalSize, SeekOrigin.Begin);
        var table = new byte[count * 40];
        if (stream.ReadAtLeast(table, table.Length, throwOnEndOfStream: false) < table.Length)
            throw new InvalidDataException("Truncated PE section table.");

        var sections = new List<string>(count);
        for (var x = 0; x < count; x++)
        {
            var name = table.AsSpan(x * 40, 8);
            var end = name.IndexOf((byte)0);
            sections.Add(Encoding.ASCII.GetString(end < 0 ? name : name[..end]));
        }

        var arch = machine switch
        {
            0x014C => PeArchitecture.X86,
            0x8664 => PeArchitecture.X64,
            _ => PeArchitecture.Other,
        };
        return new PeInfo(arch, sections);
    }
}
