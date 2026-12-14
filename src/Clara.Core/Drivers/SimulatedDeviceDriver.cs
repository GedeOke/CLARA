using Clara.Core.Config;
using Clara.Core.Primitives;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Drivers;

// Offline synthetic frame generator used by 'autofarm simulate' to verify FSM and economy rules without launching the game.
public sealed class SimulatedDeviceDriver : IDeviceDriver, IDisposable
{
    private readonly RoiLayoutConfig _rois;
    private readonly Dictionary<string, Mat> _markers = new();
    private int _stepIndex;

    public SimulatedDeviceDriver(string templatesDirectory, RoiLayoutConfig rois)
    {
        _rois = rois;
        Directory.CreateDirectory(templatesDirectory);

        string[] names =
        [
            ScreenTemplateNames.AttackButton,
            ScreenTemplateNames.FindMatchButton,
            ScreenTemplateNames.NextBaseButton,
            ScreenTemplateNames.EndBattleButton,
            ScreenTemplateNames.ReturnHomeButton,
            ScreenTemplateNames.DisconnectPopup,
            ScreenTemplateNames.BuilderMenuHeader,
            ScreenTemplateNames.WallUpgradeRow,
            ScreenTemplateNames.UpgradeGoldButton,
            ScreenTemplateNames.UpgradeElixirButton
        ];

        for (var i = 0; i < names.Length; i++)
        {
            var marker = CreateMarker(i + 1);
            _markers[names[i]] = marker;
            Cv2.ImWrite(Path.Combine(templatesDirectory, names[i]), marker);
        }
    }

    public Mat CaptureFrame()
    {
        var phase = _stepIndex % 12;
        _stepIndex++;

        return phase switch
        {
            0 => BuildHome("9 400 000", "5 100 000", "45 000", "1/5"),
            1 => BuildStamps(
                (ScreenTemplateNames.BuilderMenuHeader, 520, 70),
                (ScreenTemplateNames.WallUpgradeRow, 520, 210)),
            2 => BuildStamps((ScreenTemplateNames.UpgradeGoldButton, 620, 480)),
            3 => BuildHome("5 400 000", "5 100 000", "45 000", "1/5"),
            4 => BuildStamps((ScreenTemplateNames.FindMatchButton, 920, 485)),
            5 => BuildScout("220 000", "190 000", "700"),
            6 => BuildScout("860 000", "790 000", "5 800"),
            7 => BuildCombat("40 000", "30 000", "400"),
            8 => BuildCombat("40 000", "30 000", "400"),
            9 => BuildStamps((ScreenTemplateNames.ReturnHomeButton, 565, 608)),
            10 => BuildHome("6 200 000", "5 900 000", "50 000", "2/5"),
            _ => BuildStamps(
                (ScreenTemplateNames.BuilderMenuHeader, 520, 70),
                (ScreenTemplateNames.UpgradeGoldButton, 620, 480))
        };
    }

    public Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SwipeAsync(Point2D fromCanonical, Point2D toCanonical, int durationMs, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ZoomOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SendEscapeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void Dispose()
    {
        foreach (var mat in _markers.Values)
        {
            mat.Dispose();
        }

        _markers.Clear();
    }

    private Mat BuildStamps(params (string Name, int X, int Y)[] items)
    {
        var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(42, 92, 46));
        foreach (var (name, x, y) in items)
        {
            var patch = _markers[name];
            using var dst = new Mat(frame, new Rect(x, y, patch.Cols, patch.Rows));
            patch.CopyTo(dst);
        }

        return frame;
    }

    private Mat BuildHome(string gold, string elixir, string dark, string builders)
    {
        var frame = BuildStamps((ScreenTemplateNames.AttackButton, 36, 608));
        StampLabel(frame, _rois.VillageGold, gold);
        StampLabel(frame, _rois.VillageElixir, elixir);
        StampLabel(frame, _rois.VillageDarkElixir, dark);
        StampLabel(frame, _rois.VillageBuilderCount, builders);
        return frame;
    }

    private Mat BuildScout(string gold, string elixir, string dark)
    {
        var frame = BuildStamps(
            (ScreenTemplateNames.NextBaseButton, 1120, 515),
            (ScreenTemplateNames.EndBattleButton, 35, 530));
        StampLabel(frame, _rois.EnemyGold, gold);
        StampLabel(frame, _rois.EnemyElixir, elixir);
        StampLabel(frame, _rois.EnemyDarkElixir, dark);
        return frame;
    }

    private Mat BuildCombat(string gold, string elixir, string dark)
    {
        var frame = BuildStamps((ScreenTemplateNames.EndBattleButton, 35, 530));
        StampLabel(frame, _rois.EnemyGold, gold);
        StampLabel(frame, _rois.EnemyElixir, elixir);
        StampLabel(frame, _rois.EnemyDarkElixir, dark);
        return frame;
    }

    public static void StampLabel(Mat frame, Rect2D roi, string text)
    {
        // Keep synthetic digits at native size. Scaling an entire string can change
        // the shape of the same digit depending on the number of thousands separators.
        using var rendered = CocDigitReader.RenderOutlinedLabelForTest(text.Replace(" ", ""), new Scalar(42, 92, 46));
        using var subDst = new Mat(frame, new Rect(roi.X, roi.Y, roi.Width, roi.Height));
        if (text.Contains('/') || rendered.Width > roi.Width + 12 || roi.Height < 22)
        {
            Cv2.Resize(rendered, subDst, new Size(roi.Width, roi.Height), 0, 0, InterpolationFlags.Nearest);
            return;
        }
        var width = Math.Min(rendered.Width, roi.Width);
        using var source = new Mat(rendered, new Rect((rendered.Width - width) / 2, 10, width, 22));
        using var target = new Mat(subDst, new Rect(roi.Width - width, (roi.Height - 22) / 2, width, 22));
        source.CopyTo(target);
    }

    private static Mat CreateMarker(int seed)
    {
        var mat = new Mat(36, 56, MatType.CV_8UC3, new Scalar((seed * 37) % 255, (seed * 73) % 255, (seed * 113) % 255));
        Cv2.Rectangle(mat, new Rect(2, 2, 52, 32), new Scalar(245, 245, 245), 2);
        Cv2.Circle(mat, new Point(10 + ((seed * 4) % 34), 18), 7, new Scalar(250, 210, 30), -1);
        Cv2.Line(mat, new Point(4, (seed * 5) % 32), new Point(50, 32 - ((seed * 3) % 28)), new Scalar(20, 240, 180), 2);
        return mat;
    }
}
