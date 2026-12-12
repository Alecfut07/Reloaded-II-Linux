namespace Reloaded.Linux.Input;

/// <summary>What a controller press means to the UI.</summary>
public enum GamepadAction
{
    Up,
    Down,
    Left,
    Right,

    /// <summary>A (south button): press the focused control.</summary>
    Activate,

    /// <summary>B (east button): go back one screen.</summary>
    Back,
}
