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
        var total = Math.Max(1L, archive.Entries.Where(e => !e.IsDirectory).Sum(e => Math.Max(0L, e.Size)));
        long done = 0;

        string Target(IEntry entry)
        {
            // Archives made on Windows use backslashes; normalise, then refuse anything escaping the root (zip-slip).
            var relative = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (relative.Length == 0 || !target.StartsWith(rootWithSlash, StringComparison.Ordinal))
                throw new InvalidDataException($"Archive entry \"{entry.Key}\" would extract outside the target folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            return target;
        }

        void Done(IEntry entry, string target)
        {
            if (entry.LastModifiedTime is { } modified)
                File.SetLastWriteTime(target, modified);
            done += Math.Max(0L, entry.Size);
            progress?.Report((double)done / total);
        }

        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            // One sequential pass. Extracting entry by entry restarts decompression at the start of each solid 7z
            // block, which turns a 30 MB mod into minutes of work.
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                if (reader.Entry.IsDirectory)
                    continue;
                var target = Target(reader.Entry);
                using (var output = File.Create(target))
                    reader.WriteEntryTo(output);
                Done(reader.Entry, target);
            }
        }
        else
        {
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                token.ThrowIfCancellationRequested();
                var target = Target(entry);
                using (var input = entry.OpenEntryStream())
                using (var output = File.Create(target))
                    input.CopyTo(output);
                Done(entry, target);
            }
        }

        progress?.Report(1);
    }
}
