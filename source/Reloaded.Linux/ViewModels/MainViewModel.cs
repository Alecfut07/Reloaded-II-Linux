using CommunityToolkit.Mvvm.ComponentModel;
using Reloaded.Linux.Input;
using Reloaded.Linux.Services;

namespace Reloaded.Linux.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, INavigator
{
    private readonly AppServices _services;

    [ObservableProperty]
    private ViewModelBase _current;

    public MainViewModel(AppServices services)
    {
        _services = services;
        _current = new GamesViewModel(services, this);
    }

    public void Navigate(ViewModelBase page) => Current = page;

    public void GoHome() => Current = new GamesViewModel(_services, this);

    /// <summary>B button / Escape: the page's own back action. False on the home screen.</summary>
    public bool GoBack() => Current is IBackHandler page && page.GoBack();
}
