using AutoFarmCoc.Core.Primitives;
using AutoFarmCoc.Core.Vision;
using OpenCvSharp;

namespace AutoFarmCoc.Tests.Vision;

public sealed class TemplateMatcherTests
{
    [Fact]
    public void FindBest_LocatesEmbeddedTemplateWithinFrameAndRoi()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(35, 90, 45));
        using var template = CreateDistinctBadgeTemplate();

        using (var targetRegion = new Mat(frame, new Rect(1115, 510, template.Cols, template.Rows)))
        {
            template.CopyTo(targetRegion);
        }

        var fullSearch = TemplateMatcher.FindBest(frame, template, threshold: 0.85);
        Assert.True(fullSearch.Found);
        Assert.Equal(1115, fullSearch.Bounds.X);
        Assert.Equal(510, fullSearch.Bounds.Y);

        var roiSearch = TemplateMatcher.FindBest(
            frame,
            template,
            threshold: 0.85,
            searchRoi: new Rect2D(1080, 480, 180, 120));
        Assert.True(roiSearch.Found);
        Assert.Equal(1115, roiSearch.Bounds.X);
        Assert.Equal(510, roiSearch.Bounds.Y);
    }

    [Fact]
    public void FindAll_ReturnsDistinctInstancesUsingNonMaximumSuppression()
    {
        using var frame = new Mat(400, 600, MatType.CV_8UC3, new Scalar(25, 60, 30));
        using var badge = CreateDistinctBadgeTemplate();

        Point[] placements = [new(60, 80), new(240, 140), new(430, 260)];
        foreach (var p in placements)
        {
            using var dst = new Mat(frame, new Rect(p.X, p.Y, badge.Cols, badge.Rows));
            badge.CopyTo(dst);
        }

        var matches = TemplateMatcher.FindAll(frame, badge, threshold: 0.85, maxResults: 10);

        Assert.Equal(3, matches.Count);
    }

    private static Mat CreateDistinctBadgeTemplate()
    {
        var mat = new Mat(36, 48, MatType.CV_8UC3, new Scalar(20, 20, 180));
        Cv2.Rectangle(mat, new Rect(4, 4, 40, 28), new Scalar(240, 220, 50), thickness: 2);
        Cv2.Circle(mat, new Point(16, 18), 7, new Scalar(255, 255, 255), thickness: -1);
        Cv2.Line(mat, new Point(28, 8), new Point(42, 28), new Scalar(30, 240, 120), thickness: 3);
        return mat;
    }
}
