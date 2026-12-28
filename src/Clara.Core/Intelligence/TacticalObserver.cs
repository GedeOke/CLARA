using System.Text.RegularExpressions;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class TacticalObserver(Func<Mat, IReadOnlyList<Detection>> detect, long maxGapMs = 3000)
{
    private readonly TacticalPipeline _pipeline = new(maxGapMs);
    private GameScreen _previous;
    public void Reset() => _pipeline.Reset();
    public SpatialMaps Maps => _pipeline.Maps;

    public TacticalState Analyze(Mat frame, GameScreen screen, long milliseconds,
        Func<string, Point, bool>? canTarget = null, Point[]? troops = null)
    {
        var battle = screen is GameScreen.ActiveCombat or GameScreen.EnemyBaseScout;
        if (!battle || screen == GameScreen.EnemyBaseScout && _previous != screen)
            _pipeline.Reset();
        _previous = screen;
        if (!battle) return new TacticalState([], [], []);
        if (frame.Width != 1280 || frame.Height != 720)
            throw new ArgumentException("Expected a canonical 1280 x 720 capture.");
        return _pipeline.Observe(detect(frame), milliseconds, canTarget, troops);
    }

    public static GameScreen Classify(Mat frame, ScreenDetector screens)
    {
        // Only accelerate the two battle screens. Retain the normal classifier for transitions.
        bool Has(string name, int x, int y, int width, int height) =>
            screens.TryFindTemplate(frame, name, out _, new(x, y, width, height));
        bool scout = Has(ScreenTemplateNames.NextBaseButton, 1050, 465, 230, 155);
        bool combat = Has(ScreenTemplateNames.SurrenderButton, 70, 500, 200, 125);
        if (!combat && !scout && Has(ScreenTemplateNames.EndBattleButton, 70, 500, 200, 125))
        {
            var mean = Cv2.Mean(frame);
            combat = mean.Val0 + mean.Val1 + mean.Val2 <= 440;
        }
        if (scout || combat)
        {
            if (Has(ScreenTemplateNames.DisconnectPopup, 0, 0, 1280, 720) ||
                Has(ScreenTemplateNames.MaintenancePopup, 0, 0, 1280, 720) ||
                Has(ScreenTemplateNames.UnderAttackPopup, 0, 0, 1280, 720))
                return screens.Detect(frame).Screen;
            if (Has(ScreenTemplateNames.PickRewardBanner, 350, 55, 660, 270) ||
                Has(ScreenTemplateNames.VictoryRewardBanner, 350, 55, 660, 270))
                return GameScreen.PickRewardPopup;
            if (Has(ScreenTemplateNames.ReturnHomeButton, 465, 490, 430, 230))
                return GameScreen.BattleEndSummary;
            if (!combat || !scout)
                return scout ? GameScreen.EnemyBaseScout : GameScreen.ActiveCombat;
        }
        return screens.Detect(frame).Screen;
    }

    public static string[] OrderFrames(IEnumerable<string> paths)
    {
        var files = paths.ToArray();
        var raw = files.Where(f => Regex.IsMatch(Path.GetFileName(f), @"^raw\d+\.png$", RegexOptions.IgnoreCase)).ToArray();
        return (raw.Length > 0 ? raw : files)
            .OrderBy(f => Regex.Replace(Path.GetFileName(f), @"\d+", m => m.Value.PadLeft(16,'0')),
                StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void Render(Mat frame, TacticalState state, string folder, int index)
    {
        using var overlay = frame.Clone();
        foreach (var track in state.Tracks)
        {
            var item = track.Item;
            var color = track.StrongHits >= 2 ? Scalar.LimeGreen : Scalar.Orange;
            Cv2.Rectangle(overlay, item.Box, color, 2);
            Cv2.PutText(overlay, $"{track.Id} {item.Label} {item.Confidence:F2}", item.Box.TopLeft,
                HersheyFonts.HersheySimplex, .4, Scalar.White);
        }
        foreach (var option in state.Recommendations)
        {
            var point = new Point(option.X, option.Y);
            Cv2.DrawMarker(overlay, point, Scalar.Cyan, MarkerTypes.Cross, 25, 2);
            Cv2.PutText(overlay, option.Spell, point, HersheyFonts.HersheySimplex, .55, Scalar.Cyan, 2);
        }
        Save("objects", overlay);
        foreach (var (name, layer) in new[] { ("density",Maps.Density), ("movement",Maps.Movement),
                     ("confidence",Maps.Confidence), ("change",Maps.Change) })
        {
            using var grid = Mat.FromPixelData(64,64,MatType.CV_32FC1,layer);
            using var pixels = new Mat();
            grid.ConvertTo(pixels, MatType.CV_8UC1, 255 / Math.Max(1,layer.Max()));
            Cv2.Resize(pixels,pixels,frame.Size());
            using var heat = new Mat();
            Cv2.ApplyColorMap(pixels,heat,ColormapTypes.Turbo);
            Cv2.AddWeighted(frame,.55,heat,.45,0,heat);
            Save(name,heat);
        }
        void Save(string layer, Mat image)
        {
            if (!Cv2.ImWrite(Path.Combine(folder,$"{index:D5}-{layer}.png"),image))
                throw new IOException("Could not save replay image.");
        }
    }
}
