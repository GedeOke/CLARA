using AutoFarmCoc.Core.Primitives;

namespace AutoFarmCoc.Core.Humanizer;

public sealed class InputHumanizer
{
    // Outer grass diamond anchors on a 1280x720 zoomed-out Clash of Clans playfield, avoiding HUD overlays.
    private static readonly Point2D TopVertex = new(640, 82);
    private static readonly Point2D RightVertex = new(1168, 330);
    private static readonly Point2D BottomVertex = new(640, 565);
    private static readonly Point2D LeftVertex = new(112, 330);

    private readonly Random _random;

    public InputHumanizer(Random? random = null)
    {
        _random = random ?? Random.Shared;
    }

    public Point2D JitterInside(Rect2D bounds)
    {
        if (bounds.Width <= 1 && bounds.Height <= 1)
        {
            return new Point2D(bounds.X, bounds.Y);
        }

        var meanX = bounds.X + (bounds.Width / 2.0);
        var meanY = bounds.Y + (bounds.Height / 2.0);
        var sigmaX = Math.Max(1.0, bounds.Width / 6.0);
        var sigmaY = Math.Max(1.0, bounds.Height / 6.0);

        var rawX = (int)Math.Round(SampleGaussian(meanX, sigmaX));
        var rawY = (int)Math.Round(SampleGaussian(meanY, sigmaY));

        var clampedX = Math.Clamp(rawX, bounds.X, Math.Max(bounds.X, bounds.Right - 1));
        var clampedY = Math.Clamp(rawY, bounds.Y, Math.Max(bounds.Y, bounds.Bottom - 1));
        return new Point2D(clampedX, clampedY);
    }

    public int NextDelayMs(int minInclusive, int maxInclusive)
    {
        if (minInclusive > maxInclusive)
        {
            throw new ArgumentOutOfRangeException(nameof(minInclusive), "minInclusive cannot exceed maxInclusive.");
        }

        return minInclusive == maxInclusive
            ? minInclusive
            : _random.Next(minInclusive, maxInclusive + 1);
    }

    public IReadOnlyList<Point2D> GenerateIsometricRingPoints(int count)
    {
        if (count <= 0)
        {
            return [];
        }

        Point2D[] edges = [TopVertex, RightVertex, BottomVertex, LeftVertex];
        var points = new List<Point2D>(count);

        for (var i = 0; i < count; i++)
        {
            var progress = (double)i / count * 4.0;
            var edgeIndex = (int)Math.Floor(progress) % 4;
            var t = progress - Math.Floor(progress);

            var start = edges[edgeIndex];
            var end = edges[(edgeIndex + 1) % 4];

            var baseX = start.X + ((end.X - start.X) * t);
            var baseY = start.Y + ((end.Y - start.Y) * t);

            var jitteredX = Math.Clamp((int)Math.Round(SampleGaussian(baseX, 5.0)), 60, 1220);
            var jitteredY = Math.Clamp((int)Math.Round(SampleGaussian(baseY, 4.0)), 65, 590);
            points.Add(new Point2D(jitteredX, jitteredY));
        }

        return points;
    }

    public IReadOnlyList<Point2D> GenerateFourSideSpamPoints(int countPerSide)
    {
        if (countPerSide <= 0)
        {
            return [];
        }

        return GenerateIsometricRingPoints(countPerSide * 4);
    }

    private double SampleGaussian(double mean, double stdDev)
    {
        // Box-Muller transform avoiding exact zero u1 so Math.Log stays finite.
        var u1 = 1.0 - _random.NextDouble();
        var u2 = 1.0 - _random.NextDouble();
        var stdNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
        return mean + (stdDev * stdNormal);
    }
}
