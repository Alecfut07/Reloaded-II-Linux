using Avalonia;
using Reloaded.Linux.Core.Mods;
using Reloaded.Mod.Loader.Update.Providers;

namespace Reloaded.Linux;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The Windows-native 7z library can't load here; use the managed extractor everywhere.
        PackageExtractorProvider.Default = new SharpCompressExtractor();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Also used by the designer and headless tests.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
