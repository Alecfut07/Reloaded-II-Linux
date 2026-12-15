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

    private bool _seenActive;
    private bool _active;

    /// <summary>
    /// Whether controller input reaches this window. SDL reads the pad in the background (we have no SDL window), so
    /// while the game is in front its button presses would also press our focused button (Play again). Input stops
    /// once this window has lost activation to another window and resumes when it's back. A window that never
    /// reports activation (some compositors) keeps input, so the controller can't end up dead.
    /// </summary>
    public bool AcceptsGamepad => _active || !_seenActive;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Activated += (_, _) => NoteActivation(true);
        Deactivated += (_, _) => NoteActivation(false);
    }

    /// <summary>Records activation changes (from the window events; tests call it directly).</summary>
    internal void NoteActivation(bool active)
    {
        _active = active;
        if (active)
            _seenActive = true;
    }

    /// <summary>Applies a controller action to this window. Public so tests can drive it.</summary>
    public void HandleGamepad(GamepadAction action)
    {
        if (!AcceptsGamepad)
            return;
        FocusNavigator.Handle(this, action, () => (DataContext as MainViewModel)?.GoBack() ?? false);
    }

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
