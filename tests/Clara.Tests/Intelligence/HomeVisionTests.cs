using Clara.Core.Intelligence;
using Clara.Core.Primitives;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Intelligence;

public class HomeVisionTests
{
    [Fact]
    public void PackagedNetworkLocatesWallRowAndBothPaymentButtons()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        using var model = HomeVision.Load(Path.Combine(root, "assets/home.onnx"));
        Assert.NotNull(model);
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        using var crop = Cv2.ImRead(Path.Combine(root, "tests/Clara.Tests/Vision/Fixtures/home-actions.png"));
        using var target = new Mat(frame, new Rect(552, 536, crop.Width, crop.Height));
        crop.CopyTo(target);
        var hits = model.Inspect(frame);
        Assert.Contains(hits, h => h.Label == "wall_row" && h.Box.Contains(new Point(1040, 610)));
        foreach (int x in new[] { 616, 712 })
            Assert.Contains(hits, h => h.Label == "upgrade" && h.Box.Contains(new Point(x, 596)));
        frame.SetTo(Scalar.Black);
        Assert.DoesNotContain(model.Inspect(frame), h => h.Label is "upgrade" or "wall_row");
    }

    [Fact]
    public void PredictionsCanRankButNeverCreateATap()
    {
        var weak = new TemplateMatchResult(true, .85, new Rect2D(1016, 472, 48, 22));
        var strong = new TemplateMatchResult(true, .93, new Rect2D(1016, 314, 48, 22));
        var row = new Detection("wall_row", new Rect(1011, 469, 80, 26), .96f);
        Assert.False(HomeVision.Choose([], [row], "wall_row").Found);
        Assert.Equal(weak, HomeVision.Choose([strong, weak], [row], "wall_row"));
        Assert.Equal(strong, HomeVision.Choose([strong, weak], [row], "upgrade"));
        Assert.Equal(strong, HomeVision.Choose([strong, weak], [row with { Confidence = .42f }], "wall_row"));
        Assert.False(HomeVision.Choose([weak with { Found = false }], [row], "wall_row").Found);
    }
}
