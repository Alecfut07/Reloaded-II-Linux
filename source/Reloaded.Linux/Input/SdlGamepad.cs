using System.Diagnostics;
using SDL2;

namespace Reloaded.Linux.Input;

/// <summary>
/// Reads controllers through SDL2's GameController API on a background thread and reports
/// <see cref="GamepadAction"/>s. In Steam Game Mode this sees Steam Input's virtual pad; on a desktop, any pad.
/// A south (A) presses, east (B) goes back; D-pad and left stick move with repeat.
/// If SDL can't start (no library, no display), the app simply runs without gamepad input.
/// </summary>
public sealed class SdlGamepad : IDisposable
{
    private readonly Action<GamepadAction> _onAction;
    private readonly Thread _thread;
    private volatile bool _stop;

    private SdlGamepad(Action<GamepadAction> onAction)
    {
        _onAction = onAction;
        _thread = new Thread(Run) { IsBackground = true, Name = "SDL gamepad" };
    }

    /// <summary>Starts reading controllers. <paramref name="onAction"/> is called on the SDL thread.</summary>
    public static SdlGamepad Start(Action<GamepadAction> onAction)
    {
        var pad = new SdlGamepad(onAction);
        pad._thread.Start();
        return pad;
    }

    private void Run()
    {
        try
        {
            // We don't own the window focus SDL expects; read the pad regardless.
            SDL.SDL_SetHint(SDL.SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
            if (SDL.SDL_Init(SDL.SDL_INIT_GAMECONTROLLER) != 0)
            {
                Trace.WriteLine($"Gamepad input unavailable: {SDL.SDL_GetError()}");
                return;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Trace.WriteLine($"Gamepad input unavailable: {e.Message}");
            return;
        }

        var controllers = new Dictionary<int, IntPtr>();
        var repeater = new DirectionRepeater();
        var clock = Stopwatch.StartNew();
        try
        {
            while (!_stop)
            {
                while (SDL.SDL_WaitEventTimeout(out var e, 16) == 1)
                {
                    switch (e.type)
                    {
                        case SDL.SDL_EventType.SDL_CONTROLLERDEVICEADDED:
                            var handle = SDL.SDL_GameControllerOpen(e.cdevice.which);
                            if (handle != IntPtr.Zero)
                                controllers[SDL.SDL_JoystickInstanceID(SDL.SDL_GameControllerGetJoystick(handle))] = handle;
                            break;
                        case SDL.SDL_EventType.SDL_CONTROLLERDEVICEREMOVED:
                            if (controllers.Remove(e.cdevice.which, out var removed))
                                SDL.SDL_GameControllerClose(removed);
                            break;
                        case SDL.SDL_EventType.SDL_CONTROLLERBUTTONDOWN:
                            switch ((SDL.SDL_GameControllerButton)e.cbutton.button)
                            {
                                case SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_A:
                                    _onAction(GamepadAction.Activate);
                                    break;
                                case SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_B:
                                    _onAction(GamepadAction.Back);
                                    break;
                            }
                            break;
                    }
                    if (_stop)
                        break;
                }

                var move = repeater.Update(HeldDirection(controllers.Values), clock.Elapsed);
                if (move != null)
                    _onAction(move.Value);
            }
        }
        finally
        {
            foreach (var handle in controllers.Values)
                SDL.SDL_GameControllerClose(handle);
            SDL.SDL_Quit();
        }
    }

    /// <summary>The direction held on any controller: D-pad first, else the left stick.</summary>
    private static GamepadAction? HeldDirection(IEnumerable<IntPtr> controllers)
    {
        foreach (var pad in controllers)
        {
            bool Down(SDL.SDL_GameControllerButton b) => SDL.SDL_GameControllerGetButton(pad, b) == 1;
            if (Down(SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_UP)) return GamepadAction.Up;
            if (Down(SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_DOWN)) return GamepadAction.Down;
            if (Down(SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_LEFT)) return GamepadAction.Left;
            if (Down(SDL.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_DPAD_RIGHT)) return GamepadAction.Right;

            var x = SDL.SDL_GameControllerGetAxis(pad, SDL.SDL_GameControllerAxis.SDL_CONTROLLER_AXIS_LEFTX) / 32768.0;
            var y = SDL.SDL_GameControllerGetAxis(pad, SDL.SDL_GameControllerAxis.SDL_CONTROLLER_AXIS_LEFTY) / 32768.0;
            if (DirectionRepeater.FromStick(x, y) is { } stick)
                return stick;
        }
        return null;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(TimeSpan.FromSeconds(1));
    }
}
