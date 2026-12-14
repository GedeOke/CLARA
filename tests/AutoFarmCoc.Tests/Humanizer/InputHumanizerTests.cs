using AutoFarmCoc.Core.Humanizer;
using AutoFarmCoc.Core.Primitives;

namespace AutoFarmCoc.Tests.Humanizer;

public sealed class InputHumanizerTests
{
    [Fact]
    public void JitterInside_AlwaysClampsPointsWithinTargetRectangle()
    {
        var humanizer = new InputHumanizer(new Random(42));
        var rect = new Rect2D(100, 200, 50, 30);

        for (var i = 0; i < 500; i++)
        {
            var point = humanizer.JitterInside(rect);
            Assert.True(rect.Contains(point), $"Point ({point.X}, {point.Y}) fell outside rect.");
        }
    }

    [Fact]
    public void GenerateIsometricRingPoints_ProducesRequestedCountWithinSafePlayfield()
    {
        var humanizer = new InputHumanizer(new Random(7));

        var points = humanizer.GenerateIsometricRingPoints(24);

        Assert.Equal(24, points.Count);
        foreach (var point in points)
        {
            // Points must stay inside 1280x720 and avoid the top HUD (<65) and bottom army bar (>590).
            Assert.InRange(point.X, 60, 1220);
            Assert.InRange(point.Y, 65, 590);
        }
    }

    [Fact]
    public void NextDelayMs_StaysWithinInclusiveBounds()
    {
        var humanizer = new InputHumanizer(new Random(99));

        for (var i = 0; i < 100; i++)
        {
            var delay = humanizer.NextDelayMs(120, 260);
            Assert.InRange(delay, 120, 260);
        }
    }
}
