using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Reloaded.Linux.Input;
using Reloaded.Linux.ViewModels;

namespace Reloaded.Linux.Views;

public partial class MainWindow : Window
{
    private SdlGamepad? _gamepad;
    private MainViewModel? _observed;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as MainViewModel);
    }

    /// <summary>Starts reading controllers (not in tests or the designer).</summary>
    public void EnableGamepad() =>
        _gamepad ??= SdlGamepad.Start(action => Dispatcher.UIThread.Post(() => HandleGamepad(action)));

    /// <summary>Applies a controller action to this window. Public so tests can drive it.</summary>
    public void HandleGamepad(GamepadAction action) =>
        FocusNavigator.Handle(this, action, () => (DataContext as MainViewModel)?.GoBack() ?? false);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Escape mirrors the B button.
        if (e.Key == Key.Escape && !e.Handled && DataContext is MainViewModel vm && vm.GoBack())
            e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _gamepad?.Dispose();
        base.OnClosed(e);
    }

    private void Observe(MainViewModel? vm)
    {
        if (_observed != null)
            _observed.PropertyChanged -= OnMainChanged;
        _observed = vm;
        if (vm != null)
            vm.PropertyChanged += OnMainChanged;
    }

    /// <summary>A new page gets focus on its first control, so the controller always has a starting point.</summary>
    private void OnMainChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Current))
            Dispatcher.UIThread.Post(() => FocusNavigator.FocusFirst(this), DispatcherPriority.Loaded);
    }
}
