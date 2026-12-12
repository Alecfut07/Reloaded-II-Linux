using SharpCompress.Archives;
using SharpCompress.Common;
using Sewer56.Update.Packaging.Interfaces;

namespace Reloaded.Linux.Core.Mods;

/// <summary>
/// Managed archive extractor (7z, zip, rar, tar) for hosts where the Windows-native 7z library
/// behind <c>SevenZipSharpExtractor</c> is unavailable. Install it with
/// <c>PackageExtractorProvider.Default = new SharpCompressExtractor()</c> at startup.
/// </summary>
public sealed class SharpCompressExtractor : IPackageExtractor
{
    /// <inheritdoc />
    public Task ExtractPackageAsync(string sourceFilePath, string destDirPath, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Extract(sourceFilePath, destDirPath, progress, cancellationToken), cancellationToken);
    }

    private static void Extract(string sourceFilePath, string destDirPath, IProgress<double>? progress, CancellationToken token)
    {
        var root = Path.GetFullPath(destDirPath);
        Directory.CreateDirectory(root);
        var rootWithSlash = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;

        using var archive = ArchiveFactory.OpenArchive(sourceFilePath);
        var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();
        var total = Math.Max(1L, entries.Sum(e => Math.Max(0L, e.Size)));
        long done = 0;

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();

            // Archives made on Windows use backslashes; normalise, then refuse anything escaping the root (zip-slip).
            var relative = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (relative.Length == 0 || !target.StartsWith(rootWithSlash, StringComparison.Ordinal))
                throw new InvalidDataException($"Archive entry \"{entry.Key}\" would extract outside the target folder.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.WriteToFile(target, new ExtractionOptions { Overwrite = true, PreserveFileTime = true });

            done += Math.Max(0L, entry.Size);
            progress?.Report((double)done / total);
        }

        progress?.Report(1);
    }
}
