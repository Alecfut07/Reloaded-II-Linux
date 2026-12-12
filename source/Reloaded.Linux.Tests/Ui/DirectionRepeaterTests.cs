using Reloaded.Linux.Input;

namespace Reloaded.Linux.Tests.Ui;

public class DirectionRepeaterTests
{
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void FiresOnPressThenRepeatsAfterDelay()
    {
        // Arrange
        var r = new DirectionRepeater();

        // Act & Assert
        Assert.Equal(GamepadAction.Down, r.Update(GamepadAction.Down, Ms(0)));
        Assert.Null(r.Update(GamepadAction.Down, Ms(300)));
        Assert.Equal(GamepadAction.Down, r.Update(GamepadAction.Down, Ms(400)));
        Assert.Null(r.Update(GamepadAction.Down, Ms(450)));
        Assert.Equal(GamepadAction.Down, r.Update(GamepadAction.Down, Ms(510)));
        Assert.Null(r.Update(null, Ms(520)));
        Assert.Equal(GamepadAction.Down, r.Update(GamepadAction.Down, Ms(530))); // new press fires at once
        Assert.Equal(GamepadAction.Left, r.Update(GamepadAction.Left, Ms(540))); // direction change too
    }

    [Theory]
    [InlineData(0.2, 0.3, null)]
    [InlineData(-0.9, 0.2, GamepadAction.Left)]
    [InlineData(0.6, -0.8, GamepadAction.Up)]
    [InlineData(0.1, 0.7, GamepadAction.Down)]
    [InlineData(0.8, 0.0, GamepadAction.Right)]
    public void StickUsesDeadZoneAndLargerAxis(double x, double y, GamepadAction? expected)
    {
        // Act & Assert
        Assert.Equal(expected, DirectionRepeater.FromStick(x, y));
    }
}
