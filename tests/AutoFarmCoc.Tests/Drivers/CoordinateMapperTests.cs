using AutoFarmCoc.Core.Drivers;
using AutoFarmCoc.Core.Primitives;

namespace AutoFarmCoc.Tests.Drivers;

public sealed class CoordinateMapperTests
{
    [Fact]
    public void ToScreenPoint_ScalesCanonicalCoordinatesToClientViewport()
    {
        var clientOnScreen = new Rect2D(X: 100, Y: 50, Width: 1600, Height: 900);

        var center = CoordinateMapper.ToScreenPoint(
            new Point2D(640, 360),
            canonicalWidth: 1280,
            canonicalHeight: 720,
            clientScreenBounds: clientOnScreen);

        Assert.Equal(100 + 800, center.X);
        Assert.Equal(50 + 450, center.Y);
    }

    [Fact]
    public void ToScreenPoint_ClampsOutOfRangeCanonicalCoordinatesInsideClientBounds()
    {
        var clientOnScreen = new Rect2D(X: 200, Y: 120, Width: 1280, Height: 720);

        var negative = CoordinateMapper.ToScreenPoint(new Point2D(-50, -20), 1280, 720, clientOnScreen);
        Assert.Equal(200, negative.X);
        Assert.Equal(120, negative.Y);

        var overflow = CoordinateMapper.ToScreenPoint(new Point2D(5000, 3000), 1280, 720, clientOnScreen);
        Assert.Equal(200 + 1279, overflow.X);
        Assert.Equal(120 + 719, overflow.Y);
    }
}
