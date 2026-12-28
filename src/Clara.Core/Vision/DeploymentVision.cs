using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Vision;

public static class DeploymentVision
{
    public static int? ReadCard(Mat frame, Rect2D slot, CocDigitReader reader, ScreenDetector detector)
    {
        var count = Count(frame, slot, reader);
        if (count.HasValue) return count;

        return IsSiege(frame, slot, detector) ? 1 : null;
    }

    public static bool IsSiege(Mat frame, Rect2D slot, ScreenDetector detector)
    {
        // A siege machine has no multiplier. Never assume an unrecognized card is a singleton.
        foreach (var template in new[] { "siege_card.png", "siege_ready.png", "siege_transition.png" })
        {
            if (detector.TryFindTemplate(frame, template, out var hit,
                    new Rect2D(slot.X - 8, slot.Y - 8, slot.Width + 40, slot.Height)) && hit.Confidence >= 0.92)
                return true;
        }
        return false;
    }

    // Selected cards lift by six pixels. The separator before the siege card shifts subsequent slots.
    public static int? Count(Mat frame, Rect2D slot, CocDigitReader reader)
    {
        if (frame.Empty() || slot.Y < 8 || slot.X < 0 || slot.Right > frame.Width ||
            slot.Y + 19 > frame.Height || slot.Width < 50) return null;
        using var badge = new Mat(frame, new Rect(slot.X + 12, slot.Y - 8, Math.Min(slot.Width + 20, frame.Width - slot.X - 12), 27));
        using var mask = new Mat();
        Cv2.InRange(badge, new Scalar(206, 206, 206), Scalar.White, mask);
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var boxes = contours.Select(c => Cv2.BoundingRect(c))
            .Where(b => b.Height is >= 8 and <= 15 && b.Width is >= 2 and <= 14)
            .OrderBy(b => b.X).ToArray();
        for (int i = 0; i + 1 < boxes.Length; i++)
        {
            var prefix = boxes[i];
            if (prefix.Height > 11 || prefix.Width is < 7 or > 12) continue;
            // A multiplication sign has two arms on each end and a narrower, solid middle.
            int Span(int y)
            {
                using var row = new Mat(mask, new Rect(prefix.X, prefix.Y + y, prefix.Width, 1));
                return Cv2.BoundingRect(row).Width;
            }
            if (Span(1) < 7 || Span(prefix.Height - 2) < 7 || Span(prefix.Height / 2) >= prefix.Width - 1)
                continue;
            int value = 0;
            int right = prefix.Right;
            for (var j = i + 1; j < boxes.Length; j++)
            {
                var b = boxes[j];
                if (b.Left - right > 4) break;
                if (j - i > 3 || b.Height < 10 || Math.Abs(b.Bottom - prefix.Bottom) > 2 ||
                    b.Y == 0 || b.Bottom >= mask.Rows || b.Right >= mask.Cols) return null;
                using var digit = new Mat(mask, new Rect(b.X - 1, b.Y - 1, b.Width + 2, b.Height + 2));
                if (reader.Inspect(digit, enemy: true).Value is not long n || n > 9) return null;
                value = value * 10 + (int)n;
                right = b.Right;
            }
            if (right != prefix.Right && right + 12 >= slot.Width - 12) return value;
        }
        return null;
    }

    // Fit the two isometric directions, then take the outer envelope. Interior scenery,
    // holes and concave pockets cannot produce a drop inside the detected perimeter.
    public static bool CanRepeatPerimeter(int available, int sent, int? remaining, bool warning) =>
        !warning && sent > 0 && remaining > 0 && remaining == available - sent;

    public static bool RedWarning(Mat frame)
    {
        if (frame.Width != 1280 || frame.Height != 720) return false;
        using var strip = new Mat(frame, new Rect(440, 220, 490, 45));
        using var mask = new Mat();
        Cv2.InRange(strip, new Scalar(0, 0, 195), new Scalar(65, 60, 255), mask);
        using var columns = new Mat();
        Cv2.Reduce(mask, columns, ReduceDimension.Row, ReduceTypes.Max, -1);
        return Cv2.CountNonZero(mask) >= 1800 && Cv2.CountNonZero(columns) >= 300;
    }

    public static Point2D NearEdge(Point2D point, int radius)
    {
        int distance = (int)Math.Ceiling(radius - Math.Abs(point.Y - 360) * 1.3);
        return point with { X = 680 + Math.Sign(point.X - 680) * Math.Max(Math.Abs(point.X - 680), distance) };
    }

    public static IReadOnlyList<Point2D> OutsideBoundary(Mat frame)
    {
        if (frame.Empty() || frame.Width < 1100 || frame.Height < 600) return [];
        using var red = new Mat();
        using var green = new Mat();
        using var blue = new Mat();
        using var mask = new Mat();
        Cv2.ExtractChannel(frame, red, 2);
        Cv2.ExtractChannel(frame, green, 1);
        Cv2.ExtractChannel(frame, blue, 0);
        // Grass can tint a one-pixel boundary nearly yellow. Measure the local peak
        // in red minus green as well as the absolute colour.
        using var peak = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, 7));
        Cv2.AddWeighted(red, 0.5, green, -0.5, 128, peak);
        Cv2.MorphologyEx(peak, peak, MorphTypes.TopHat, kernel);
        Cv2.Threshold(peak, peak, 15, 255, ThresholdTypes.Binary);
        Cv2.Subtract(red, green, green);
        Cv2.Subtract(red, blue, blue);
        Cv2.Threshold(green, green, 4, 255, ThresholdTypes.Binary);
        Cv2.Threshold(blue, blue, 55, 255, ThresholdTypes.Binary);
        Cv2.Threshold(red, mask, 108, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(mask, peak, mask);
        Cv2.BitwiseAnd(mask, green, mask);
        Cv2.BitwiseAnd(mask, blue, mask);
        var cx = frame.Width == 1280 ? 680 : frame.Width / 2;
        var cy = frame.Height / 2;
        using var field = new Mat(mask, new Rect(cx - 480, cy - 220, 960, 410));
        var lines = Cv2.HoughLinesP(field, 1, Math.PI / 180, 15, 21, 3)
            .Where(l => Math.Abs(l.P2.X - l.P1.X) >= 16 &&
                Math.Abs((double)(l.P2.Y - l.P1.Y) / (l.P2.X - l.P1.X)) is > 0.62 and < 0.88)
            .Where(l => Math.Abs(l.P1.X - 480) + Math.Abs(l.P1.Y - 220) > 230)
            .ToArray();
        var endpoints = lines.SelectMany(l => new[] { l.P1, l.P2 }).ToArray();
        if (!endpoints.Any(p => p.X < 300) || !endpoints.Any(p => p.X > 660)) return [];

        // A single long diagonal may be the only evidence of a flank. In that case
        // its corner can be missing, so keep drops beyond the entire visible extent.
        var sparse = !lines.Any(l => Math.Max(l.P1.X, l.P2.X) < 300) ||
                     !lines.Any(l => Math.Min(l.P1.X, l.P2.X) > 660);

        var hull = Cv2.ConvexHull(endpoints);
        var points = new List<Point2D>();
        foreach (var side in new[] { -1, 1 })
        {
            var limit = sparse ? hull.Max(p => side * (p.X - 480)) + 80 : 0;
            for (var index = -15; index <= 15; index++)
            {
                int dy = index * side * 10;
                int y = dy + 220;
                double outer = 0;
                for (int i = 0; i < hull.Length; i++)
                {
                    var a = hull[i];
                    var b = hull[(i + 1) % hull.Length];
                    if (a.Y == b.Y || y < Math.Min(a.Y, b.Y) || y > Math.Max(a.Y, b.Y)) continue;
                    var x = a.X + (double)(y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                    outer = Math.Max(outer, side * (x - 480));
                }
                var distance = Math.Max(limit, (int)Math.Ceiling(outer) + 38);
                if (outer < 160 || distance + Math.Abs(dy) * 1.3 > 510) continue;
                // Decorations may conceal a corner, leaving only interior diagonals.
                // Retain the detected exclusion hull and a minimum isometric radius.
                if (frame.Width == 1280 && frame.Height == 720)
                    distance = Math.Max(distance, (int)Math.Ceiling(465 - Math.Abs(dy) * 1.3));
                var px = cx + side * distance;
                var py = cy + dy;
                if (px < 270 && py < 240 || px > 1030 && py < 195 || px > 1030 && py > 480) continue;
                points.Add(new Point2D(px, py));
            }
        }
        return points;
    }
}
