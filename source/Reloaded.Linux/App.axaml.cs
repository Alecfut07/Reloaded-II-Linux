using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Reloaded.Linux.Services;
using Reloaded.Linux.ViewModels;
using Reloaded.Linux.Views;

namespace Reloaded.Linux;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var services = AppServices.CreateDefault(new FilePicker(window));
            window.DataContext = new MainViewModel(services);
            if (services.WantsFullScreen(desktop.Args ?? []))
                window.WindowState = Avalonia.Controls.WindowState.FullScreen;
            window.Opened += (_, _) =>
            {
                window.EnableGamepad();
                Input.FocusNavigator.FocusFirst(window);
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
