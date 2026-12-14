using AutoFarmCoc.Core.Primitives;
using OpenCvSharp;

namespace AutoFarmCoc.Core.Drivers;

public interface IDeviceDriver
{
    Mat CaptureFrame();
    Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default);
    Task SwipeAsync(Point2D fromCanonical, Point2D toCanonical, int durationMs, CancellationToken cancellationToken = default);
    Task ZoomOutAsync(CancellationToken cancellationToken = default);
    Task SendEscapeAsync(CancellationToken cancellationToken = default);
    Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default);
}
