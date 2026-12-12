using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Reloaded.Linux.Input;

/// <summary>A page that knows what "back" means (B button / Escape).</summary>
public interface IBackHandler
{
    /// <summary>Goes back. Returns false when there's nowhere to go (the home screen).</summary>
    bool GoBack();
}

/// <summary>
/// Applies <see cref="GamepadAction"/>s to a window: directions move focus spatially (Avalonia's directional
/// navigation, falling back to tab order), A presses the focused control as Enter would, and B goes back.
/// </summary>
public static class FocusNavigator
{
    public static void Handle(TopLevel top, GamepadAction action, Func<bool> goBack)
    {
        var focused = top.FocusManager?.GetFocusedElement() as InputElement;
        switch (action)
        {
            case GamepadAction.Back:
                goBack();
                return;

            case GamepadAction.Activate:
                if (focused == null)
                    FocusFirst(top);
                else
                    Press(focused);
                return;

            default:
                if (focused == null || !focused.IsEffectivelyVisible)
                {
                    FocusFirst(top);
                    return;
                }
                var direction = action switch
                {
                    GamepadAction.Up => NavigationDirection.Up,
                    GamepadAction.Down => NavigationDirection.Down,
                    GamepadAction.Left => NavigationDirection.Left,
                    _ => NavigationDirection.Right,
                };
                var next = KeyboardNavigationHandler.GetNext(focused, direction)
                           ?? (action is GamepadAction.Down or GamepadAction.Right
                               ? KeyboardNavigationHandler.GetNext(focused, NavigationDirection.Next)
                               : KeyboardNavigationHandler.GetNext(focused, NavigationDirection.Previous));
                if (next is InputElement element)
                    FocusAndReveal(element);
                return;
        }
    }

    /// <summary>Focuses the first focusable control (called when a page appears and nothing has focus).</summary>
    public static bool FocusFirst(TopLevel top)
    {
        var first = top.GetVisualDescendants()
            .OfType<InputElement>()
            .FirstOrDefault(e => e.Focusable && e.IsEffectivelyEnabled && e.IsEffectivelyVisible && e is not TopLevel);
        if (first == null)
            return false;
        FocusAndReveal(first);
        return true;
    }

    private static void FocusAndReveal(InputElement element)
    {
        element.Focus(NavigationMethod.Directional);
        (element as Control)?.BringIntoView();
    }

    /// <summary>Presses a control the way Enter does: buttons click, toggles flip, combo boxes open.</summary>
    private static void Press(InputElement element)
    {
        switch (element)
        {
            case ComboBox combo:
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                break;
            default:
                element.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = element });
                element.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, Source = element });
                break;
        }
    }
}
