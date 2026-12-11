namespace Reloaded.Mod.Loader.Update.Providers;

/// <summary>
/// Supplies the archive extractor used for downloaded mod packages (.7z, .zip, .rar).
/// Defaults to <see cref="SevenZipSharpExtractor"/>, which needs the Windows-native 7z library.
/// Hosts that cannot load it (e.g. a native Linux app) replace <see cref="Default"/> at startup,
/// before any package is downloaded.
/// </summary>
public static class PackageExtractorProvider
{
    private static IPackageExtractor? _default;

    /// <summary>
    /// The archive extractor shared by all resolvers and downloadable packages.
    /// </summary>
    public static IPackageExtractor Default
    {
        get => _default ??= new SevenZipSharpExtractor();
        set => _default = value ?? throw new ArgumentNullException(nameof(value));
    }
}
