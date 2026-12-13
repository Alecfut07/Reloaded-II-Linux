using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reloaded.Linux.ViewModels;

namespace Reloaded.Linux.Views;

public partial class GamePageView : UserControl
{
    private GamePageViewModel? _observed;

    public GamePageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_observed != null)
                _observed.Moved -= OnMoved;
            _observed = DataContext as GamePageViewModel;
            if (_observed != null)
                _observed.Moved += OnMoved;
        };
    }

    /// <summary>
    /// After ▲/▼ the row is re-created in its new place; put focus back on the same button there, so pressing A
    /// again keeps moving the mod (or on the other arrow once it reaches the end).
    /// </summary>
    private void OnMoved(ModItem item, int delta) => Dispatcher.UIThread.Post(() =>
    {
        var container = ModList.ContainerFromItem(item);
        if (container == null)
            return;
        var wanted = delta < 0
            ? item.CanMoveUp ? "MoveUp" : "MoveDown"
            : item.CanMoveDown ? "MoveDown" : "MoveUp";
        var button = container.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == wanted);
        if (button == null)
            return;
        button.Focus(NavigationMethod.Directional);
        button.BringIntoView();
    }, DispatcherPriority.Loaded);
}
