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

    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sha512(byte[] data) => Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();
}
