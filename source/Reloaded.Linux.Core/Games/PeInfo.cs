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
/// <param name="Imports">Names of the DLLs in the import table, as written in the file.</param>
public sealed record PeInfo(PeArchitecture Architecture, IReadOnlyList<string> Sections, IReadOnlyList<string> Imports)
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

        var optional = new byte[optionalSize];
        if (stream.ReadAtLeast(optional, optional.Length, throwOnEndOfStream: false) < optional.Length)
            throw new InvalidDataException("Truncated PE optional header.");

        var table = new byte[count * 40];
        if (stream.ReadAtLeast(table, table.Length, throwOnEndOfStream: false) < table.Length)
            throw new InvalidDataException("Truncated PE section table.");

        var sections = new List<Section>(count);
        for (var x = 0; x < count; x++)
        {
            var entry = table.AsSpan(x * 40, 40);
            var name = entry[..8];
            var end = name.IndexOf((byte)0);
            sections.Add(new Section(
                Encoding.ASCII.GetString(end < 0 ? name : name[..end]),
                VirtualSize: BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]),
                VirtualAddress: BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]),
                RawSize: BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]),
                RawPointer: BinaryPrimitives.ReadUInt32LittleEndian(entry[20..])));
        }

        var arch = machine switch
        {
            0x014C => PeArchitecture.X86,
            0x8664 => PeArchitecture.X64,
            _ => PeArchitecture.Other,
        };
        return new PeInfo(arch, sections.Select(s => s.Name).ToList(), ReadImports(stream, optional, sections));
    }

    private readonly record struct Section(string Name, uint VirtualSize, uint VirtualAddress, uint RawSize, uint RawPointer);

    /// <summary>
    /// Reads the import table's DLL names, stopping at the all-zero descriptor that ends it (the directory size can
    /// include padding, so it is only an upper bound). Malformed entries end the list rather than throw.
    /// </summary>
    private static List<string> ReadImports(Stream stream, byte[] optional, List<Section> sections)
    {
        var imports = new List<string>();
        if (optional.Length < 2)
            return imports;

        // Import directory = data directory 1. PE32 data directories start at 96, PE32+ at 112.
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(optional);
        var importDirOffset = magic switch { 0x10B => 104, 0x20B => 120, _ => -1 };
        if (importDirOffset < 0 || optional.Length < importDirOffset + 8)
            return imports;
        var importRva = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(importDirOffset));
        var importSize = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(importDirOffset + 4));
        if (importRva == 0 || importSize == 0)
            return imports;

        long? ToFileOffset(uint rva)
        {
            foreach (var s in sections)
            {
                var size = Math.Max(s.VirtualSize, s.RawSize);
                if (rva >= s.VirtualAddress && rva < s.VirtualAddress + size)
                    return rva - s.VirtualAddress + (long)s.RawPointer;
            }
            return null;
        }

        if (ToFileOffset(importRva) is not { } tableOffset)
            return imports;

        Span<byte> descriptor = stackalloc byte[20];
        Span<byte> nameBuffer = stackalloc byte[260];
        for (var x = 0; x < importSize / 20; x++)
        {
            stream.Seek(tableOffset + x * 20L, SeekOrigin.Begin);
            if (stream.ReadAtLeast(descriptor, 20, throwOnEndOfStream: false) < 20 || descriptor.IndexOfAnyExcept((byte)0) < 0)
                break; // end of table

            var nameRva = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[12..]);
            if (ToFileOffset(nameRva) is not { } nameOffset)
                break;
            stream.Seek(nameOffset, SeekOrigin.Begin);
            var read = stream.ReadAtLeast(nameBuffer, nameBuffer.Length, throwOnEndOfStream: false);
            var end = nameBuffer[..read].IndexOf((byte)0);
            if (end <= 0)
                break;
            imports.Add(Encoding.ASCII.GetString(nameBuffer[..end]));
        }
        return imports;
    }
}
