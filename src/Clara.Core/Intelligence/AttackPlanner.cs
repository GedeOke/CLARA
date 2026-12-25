using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class VillageMemory
{
    private Detection[] _anchors = [];

    public bool Update(IEnumerable<Detection> hits)
    {
        var current = hits.Where(d => d.Confidence >= .9f && d.Label is "storage" or "wall").ToArray();
        if (current.Length < 3) return false;
        int matches = current.Count(h => _anchors.Any(a =>
            a.Label == h.Label && a.Center.DistanceTo(h.Center) <= 16));
        bool changed = _anchors.Length >= 3 && matches * 2 < Math.Min(_anchors.Length, current.Length);
        _anchors = current;
        return changed;
    }
}

public static class AttackPlanner
{
    public static string Side(Point2D point) =>
        (point.Y < 360 ? "N" : "S") + (point.X < 680 ? "W" : "E");

    public static string? Choose(IEnumerable<Point2D> points, IEnumerable<Detection> defenses,
        IEnumerable<Detection> buildings)
    {
        var threats = defenses.Where(d => d.Confidence >= .6 && TacticalPipeline.KnownBuilding(d.Label)).ToArray();
        if (threats.Length < 2) return null;
        var loot = buildings.Where(d => d.Label == "storage" && d.Confidence >= .92f &&
            d.Center is { X: >= 210 and <= 1100, Y: >= 110 and <= 550 }).ToArray();
        double Score(Point2D point)
        {
            double Weight(Detection d) => d.Confidence * Math.Exp(-d.Center.DistanceTo(new Point(point.X, point.Y)) / 150);
            return loot.Sum(Weight) - threats.Sum(d => Weight(d) *
                (d.Label is "ad" or "inferno" or "scattershot" ? 2 : 1));
        }
        return points.GroupBy(Side).Where(g => g.Count() >= 2).MaxBy(g => g.Average(Score))?.Key;
    }

    // Short horizontal green health bars are approximate troop positions, never tap targets.
    public static Point[] HealthBars(Mat frame)
    {
        using var arena = new Mat(frame, new Rect(220,120,840,410));
        using var mask = new Mat();
        Cv2.InRange(arena, new Scalar(0,175,0), new Scalar(105,255,155), mask);
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        return contours.Select(c => Cv2.BoundingRect(c))
            .Where(r => r.Width is >= 12 and <= 55 && r.Height is >= 2 and <= 5 && r.Width >= r.Height * 4)
            .Select(r => new Point(220 + r.X + r.Width/2, 120 + r.Y + 25)).ToArray();
    }
}
