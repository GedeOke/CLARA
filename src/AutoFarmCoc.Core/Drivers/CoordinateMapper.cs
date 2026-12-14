using AutoFarmCoc.Core.Primitives;

namespace AutoFarmCoc.Core.Drivers;

public static class CoordinateMapper
{
    public static Point2D ToScreenPoint(
        Point2D canonicalPoint,
        int canonicalWidth,
        int canonicalHeight,
        Rect2D clientScreenBounds)
    {
        if (canonicalWidth <= 0 || canonicalHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(canonicalWidth), "Canonical dimensions must be positive.");
        }

        if (clientScreenBounds.Width <= 0 || clientScreenBounds.Height <= 0)
        {
            return new Point2D(clientScreenBounds.X, clientScreenBounds.Y);
        }

        var clampedCanonicalX = Math.Clamp(canonicalPoint.X, 0, canonicalWidth - 1);
        var clampedCanonicalY = Math.Clamp(canonicalPoint.Y, 0, canonicalHeight - 1);

        var scaledX = (int)Math.Round((double)clampedCanonicalX / canonicalWidth * clientScreenBounds.Width);
        var scaledY = (int)Math.Round((double)clampedCanonicalY / canonicalHeight * clientScreenBounds.Height);

        var screenX = Math.Clamp(
            clientScreenBounds.X + scaledX,
            clientScreenBounds.X,
            clientScreenBounds.Right - 1);
        var screenY = Math.Clamp(
            clientScreenBounds.Y + scaledY,
            clientScreenBounds.Y,
            clientScreenBounds.Bottom - 1);

        return new Point2D(screenX, screenY);
    }
}
