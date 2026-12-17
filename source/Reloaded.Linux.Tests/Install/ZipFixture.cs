using System.IO.Compression;
using System.Security.Cryptography;

namespace Reloaded.Linux.Tests.Install;

internal static class ZipFixture
{
    /// <summary>A zip with the given entries (path → text content).</summary>
    public static byte[] Make(params (string Path, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(content);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>The smallest file <c>PeInfo</c> reads: MZ header, PE signature and a COFF header for <paramref name="machine"/>.</summary>
    public static byte[] Pe(ushort machine)
    {
        var bytes = new byte[0x40 + 24];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        bytes[0x3C] = 0x40;
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x40));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44), machine);
        return bytes;
    }

    /// <summary>DSOAL's release layout: DSOAL.zip holding DSOAL_rNNN.zip with plain and +HRTF variants for Win32 and Win64.</summary>
    public static byte[] Dsoal()
    {
        var x86 = Pe(0x014C);
        var x64 = Pe(0x8664);
        var text = "x"u8.ToArray();
        var inner = MakeBytes(
            ("DSOAL/Documentation/DSOAL-ReadMe.txt", text),
            ("DSOAL/Win32/alsoft.ini", "# all commented"u8.ToArray()), ("DSOAL/Win32/dsoal-aldrv.dll", x86), ("DSOAL/Win32/dsound.dll", x86),
            ("DSOAL/Win32/log.cmd", text),
            ("DSOAL/Win64/alsoft.ini", text), ("DSOAL/Win64/dsoal-aldrv.dll", x64), ("DSOAL/Win64/dsound.dll", x64),
            ("DSOAL+HRTF/Documentation/alsoft.ini", text),
            ("DSOAL+HRTF/Win32/alsoft.ini", "[general]\nstereo-encoding=hrtf"u8.ToArray()), ("DSOAL+HRTF/Win32/dsoal-aldrv.dll", x86),
            ("DSOAL+HRTF/Win32/dsound.dll", x86),
            ("DSOAL+HRTF/Win64/alsoft.ini", text), ("DSOAL+HRTF/Win64/dsoal-aldrv.dll", x64), ("DSOAL+HRTF/Win64/dsound.dll", x64));
        return MakeBytes(("DSOAL_r697.zip", inner));
    }

    /// <summary>A zip with the given entries (path → raw bytes).</summary>
    public static byte[] MakeBytes(params (string Path, byte[] Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                using var stream = zip.CreateEntry(path).Open();
                stream.Write(content);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// A Release.zip with the real layout. Its "UltimateAsiLoader.7z" is a zip (SharpCompress detects by content)
    /// holding placeholder ASILoader32/64.dll bytes.
    /// </summary>
    public static byte[] SyntheticRelease()
    {
        var asi = MakeBytes(("ASILoader32.dll", "asi32"u8.ToArray()), ("ASILoader64.dll", "asi64"u8.ToArray()));
        return MakeBytes(
            ("Reloaded-II.exe", "launcher"u8.ToArray()),
            ("Loader/X86/Reloaded.Mod.Loader.dll", "x86"u8.ToArray()),
            ("Loader/X86/Reloaded.Mod.Loader.runtimeconfig.json", "{}"u8.ToArray()),
            ("Loader/X86/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll", "boot86"u8.ToArray()),
            ("Loader/X64/Reloaded.Mod.Loader.dll", "x64"u8.ToArray()),
            ("Loader/X64/Reloaded.Mod.Loader.runtimeconfig.json", "{}"u8.ToArray()),
            ("Loader/X64/Bootstrapper/Reloaded.Mod.Loader.Bootstrapper.dll", "boot64"u8.ToArray()),
            ("Loader/Asi/UltimateAsiLoader.7z", asi));
    }

    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sha512(byte[] data) => Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();
}
