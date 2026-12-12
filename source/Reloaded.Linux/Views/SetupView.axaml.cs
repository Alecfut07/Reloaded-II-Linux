using Avalonia;
using Avalonia.Controls;
using Reloaded.Linux.ViewModels;

namespace Reloaded.Linux.Views;

public partial class SetupView : UserControl
{
    public SetupView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is SetupViewModel vm)
            _ = vm.RunAsync();
    }
}
