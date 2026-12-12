using System.Security.Cryptography;

namespace Reloaded.Linux.Core.Install;

/// <summary>Thrown when a download's hash doesn't match the expected value. The file is deleted.</summary>
public sealed class HashMismatchException(string url, string expected, string actual)
    : Exception($"The download from {url} is damaged or was changed (expected {expected[..Math.Min(16, expected.Length)]}…, got {actual[..Math.Min(16, actual.Length)]}…).");

/// <summary>Downloads a file and checks its hash before anyone uses it.</summary>
public static class VerifiedDownload
{
    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="destination"/> and checks it against
    /// <paramref name="expectedHex"/> (SHA-256 or SHA-512, chosen by length). On mismatch the file is deleted.
    /// </summary>
    public static async Task DownloadAsync(HttpClient http, string url, string destination, string expectedHex,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        using var hash = expectedHex.Length switch
        {
            64 => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
            128 => IncrementalHash.CreateHash(HashAlgorithmName.SHA512),
            _ => throw new ArgumentException("Expected a SHA-256 or SHA-512 hex digest.", nameof(expectedHex)),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write);
            var buffer = new byte[256 * 1024];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), token);
                done += read;
                if (total > 0)
                    progress?.Report((double)done / total.Value);
            }
        }

        var actual = Convert.ToHexString(hash.GetHashAndReset());
        if (!actual.Equals(expectedHex, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(destination);
            throw new HashMismatchException(url, expectedHex, actual);
        }
        progress?.Report(1);
    }
}
