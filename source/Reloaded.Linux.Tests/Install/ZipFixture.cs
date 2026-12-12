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
