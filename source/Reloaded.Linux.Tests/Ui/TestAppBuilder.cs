using Avalonia;
using Avalonia.Headless;

[assembly: Avalonia.Headless.AvaloniaTestApplication(typeof(Reloaded.Linux.Tests.Ui.TestAppBuilder))]

namespace Reloaded.Linux.Tests.Ui;

/// <summary>The real App (styles, view templates) on Avalonia's headless platform, drawn with Skia so frames can be captured.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
