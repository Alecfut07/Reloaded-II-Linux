using CommunityToolkit.Mvvm.ComponentModel;

namespace Reloaded.Linux.ViewModels;

public abstract class ViewModelBase : ObservableObject;

/// <summary>Moves between screens. One page at a time, so it works as a single fullscreen window under gamescope.</summary>
public interface INavigator
{
    void Navigate(ViewModelBase page);
    void GoHome();
}
