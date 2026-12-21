using Clara.Core.Logging;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class HomeVision : IDisposable
{
    private readonly VillageDetector _model;
    private bool _disabled;

    private HomeVision(string path)
    {
        _model = new VillageDetector(path);
        if (_model.IsHomeModel) return;
        _model.Dispose();
        throw new InvalidDataException("Expected CLARA home-grid model.");
    }

    public static HomeVision? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try { return new HomeVision(path); }
        catch (Exception ex)
        {
            ClaraLog.Error("HomeVision", "ModelUnavailable", ex);
            return null;
        }
    }

    public IReadOnlyList<Detection> Inspect(Mat frame)
    {
        if (_disabled) return [];
        try
        {
            var hits = _model.Detect(frame).Where(d => d.Confidence >= .8f).ToList();
            ClaraLog.Info("HomeVision", "Detected", ("counts", string.Join(",",
                hits.GroupBy(d => d.Label).Select(g => $"{g.Key}={g.Count()}"))));
            return hits;
        }
        catch (Exception ex)
        {
            _disabled = true;
            ClaraLog.Error("HomeVision", "InferenceDisabled", ex);
            return [];
        }
    }

    // Predictions can only reorder independently verified template matches.
    public static TemplateMatchResult Choose(IEnumerable<TemplateMatchResult> matches,
        IReadOnlyList<Detection> objects, string label) =>
        matches.Where(m => m.Found).OrderByDescending(m => objects.Any(d =>
            d.Label == label && d.Confidence >= .8f &&
            d.Box.Contains(new Point(m.Bounds.Center.X, m.Bounds.Center.Y))))
            .ThenByDescending(m => m.Confidence).FirstOrDefault();

    public void Dispose() => _model.Dispose();
}
