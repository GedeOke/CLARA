using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Vision;

public readonly record struct TemplateMatchResult(bool Found, double Confidence, Rect2D Bounds);

public static class TemplateMatcher
{
    public static TemplateMatchResult FindBest(
        Mat frame,
        Mat template,
        double threshold = 0.82,
        Rect2D? searchRoi = null)
    {
        if (frame.Empty() || template.Empty())
        {
            return new TemplateMatchResult(false, 0.0, default);
        }

        var region = ResolveSearchRect(frame, searchRoi);
        if (region.Width < template.Cols || region.Height < template.Rows)
        {
            return new TemplateMatchResult(false, 0.0, default);
        }

        using var cropped = new Mat(frame, region);
        using var result = new Mat();
        Cv2.MatchTemplate(cropped, template, result, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(result, out _, out var maxVal, out _, out var maxLoc);

        if (maxVal < threshold)
        {
            return new TemplateMatchResult(false, maxVal, default);
        }

        var bounds = new Rect2D(
            region.X + maxLoc.X,
            region.Y + maxLoc.Y,
            template.Cols,
            template.Rows);

        return new TemplateMatchResult(true, maxVal, bounds);
    }

    public static IReadOnlyList<TemplateMatchResult> FindAll(
        Mat frame,
        Mat template,
        double threshold = 0.82,
        int maxResults = 16,
        Rect2D? searchRoi = null)
    {
        if (frame.Empty() || template.Empty() || maxResults <= 0)
        {
            return [];
        }

        var region = ResolveSearchRect(frame, searchRoi);
        if (region.Width < template.Cols || region.Height < template.Rows)
        {
            return [];
        }

        using var cropped = new Mat(frame, region);
        using var scoreMap = new Mat();
        Cv2.MatchTemplate(cropped, template, scoreMap, TemplateMatchModes.CCoeffNormed);

        var candidates = new List<(double Score, int X, int Y)>();
        var indexer = scoreMap.AsRows<float>();
        var height = scoreMap.Rows;
        for (var y = 0; y < height; y++)
        {
            var row = indexer[y];
            for (var x = 0; x < row.Length; x++)
            {
                var score = row[x];
                if (score >= threshold)
                {
                    candidates.Add((score, x, y));
                }
            }
        }

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

        var minDistX = Math.Max(4, template.Cols / 2);
        var minDistY = Math.Max(4, template.Rows / 2);
        var accepted = new List<TemplateMatchResult>();

        foreach (var candidate in candidates)
        {
            var absX = region.X + candidate.X;
            var absY = region.Y + candidate.Y;

            var overlapsExisting = false;
            foreach (var existing in accepted)
            {
                if (Math.Abs(absX - existing.Bounds.X) < minDistX &&
                    Math.Abs(absY - existing.Bounds.Y) < minDistY)
                {
                    overlapsExisting = true;
                    break;
                }
            }

            if (!overlapsExisting)
            {
                accepted.Add(new TemplateMatchResult(
                    true,
                    candidate.Score,
                    new Rect2D(absX, absY, template.Cols, template.Rows)));

                if (accepted.Count >= maxResults)
                {
                    break;
                }
            }
        }

        return accepted;
    }

    private static Rect ResolveSearchRect(Mat frame, Rect2D? searchRoi)
    {
        if (searchRoi is null)
        {
            return new Rect(0, 0, frame.Cols, frame.Rows);
        }

        var r = searchRoi.Value;
        var x = Math.Clamp(r.X, 0, frame.Cols);
        var y = Math.Clamp(r.Y, 0, frame.Rows);
        var w = Math.Clamp(r.Width, 0, frame.Cols - x);
        var h = Math.Clamp(r.Height, 0, frame.Rows - y);
        return new Rect(x, y, w, h);
    }
}
