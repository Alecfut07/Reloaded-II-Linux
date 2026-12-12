namespace Reloaded.Linux.Input;

/// <summary>
/// Turns held directions (D-pad or a stick past its dead zone) into discrete moves with keyboard-like repeat:
/// one move on press, then after <see cref="InitialDelay"/> one every <see cref="RepeatInterval"/>.
/// Pure logic (time is passed in) so it can be tested without a controller.
/// </summary>
public sealed class DirectionRepeater
{
    /// <summary>Stick deflection (0..1) treated as a press.</summary>
    public const double DeadZone = 0.5;

    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan RepeatInterval { get; init; } = TimeSpan.FromMilliseconds(110);

    private GamepadAction? _held;
    private TimeSpan _nextFire;

    /// <summary>The direction a stick position means, or null inside the dead zone. The larger axis wins.</summary>
    /// <param name="x">-1 (left) .. 1 (right).</param>
    /// <param name="y">-1 (up) .. 1 (down), SDL's convention.</param>
    public static GamepadAction? FromStick(double x, double y)
    {
        if (Math.Max(Math.Abs(x), Math.Abs(y)) < DeadZone)
            return null;
        return Math.Abs(x) > Math.Abs(y)
            ? x < 0 ? GamepadAction.Left : GamepadAction.Right
            : y < 0 ? GamepadAction.Up : GamepadAction.Down;
    }

    /// <summary>
    /// Feeds the currently held direction (null = none) at time <paramref name="now"/>. Returns a move to perform,
    /// or null.
    /// </summary>
    public GamepadAction? Update(GamepadAction? held, TimeSpan now)
    {
        if (held != _held)
        {
            _held = held;
            if (held == null)
                return null;
            _nextFire = now + InitialDelay;
            return held;
        }

        if (held == null || now < _nextFire)
            return null;
        _nextFire = now + RepeatInterval;
        return held;
    }
}
