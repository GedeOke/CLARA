using OpenCvSharp;

namespace Clara.Core.Intelligence;

public record Recommendation(string Spell, int X, int Y, double Score, string Evidence, int? TrackId = null);
public record TacticalState(Track[] Tracks, int[][] Clusters, Recommendation[] Recommendations);

public sealed class SpatialMaps
{
    public const int Side = 64;
    public float[] Density { get; } = new float[Side * Side];
    public float[] Movement { get; } = new float[Side * Side];
    public float[] Confidence { get; } = new float[Side * Side];
    public float[] Change { get; } = new float[Side * Side];

    public static int Cell(Point p) => Math.Clamp(p.Y * Side / 720, 0, 63) * Side +
                                       Math.Clamp(p.X * Side / 1280, 0, 63);

    public void Update(Track[] tracks)
    {
        Density.CopyTo(Change, 0);
        Array.Clear(Density);
        Array.Clear(Movement);
        Array.Clear(Confidence);
        foreach (var t in tracks)
        {
            var center = Cell(t.Item.Center);
            int cx = center % Side, cy = center / Side;
            for (int y = Math.Max(cy-5, 0); y <= Math.Min(cy+5, Side-1); y++)
            for (int x = Math.Max(cx-3, 0); x <= Math.Min(cx+3, Side-1); x++)
            {
                var weight = (float)Math.Exp(-.5 * (Math.Pow((x-cx)/1.6, 2) + Math.Pow((y-cy)/2.8, 2)));
                var k = y * Side + x;
                Density[k] += weight;
                Confidence[k] += weight * t.Item.Confidence;
                Movement[k] += weight * (float)Math.Sqrt(t.Dx*t.Dx + t.Dy*t.Dy);
            }
        }
        for (int k = 0; k < Density.Length; k++)
        {
            Change[k] = Math.Abs(Density[k] - Change[k]);
            if (Density[k] > 0) Confidence[k] /= Density[k];
        }
    }
}

public static class Dbscan
{
    public static int[][] Group(Track[] tracks, int epsilon = 95, int minPoints = 3)
    {
        var visited = new HashSet<int>();
        var assigned = new HashSet<int>();
        var groups = new List<int[]>();
        int[] Neighbors(int index) => Enumerable.Range(0, tracks.Length)
            .Where(j => tracks[index].Item.Center.DistanceTo(tracks[j].Item.Center) <= epsilon).ToArray();

        for (int i = 0; i < tracks.Length; i++)
        {
            if (!visited.Add(i)) continue;
            var near = Neighbors(i);
            if (near.Length < minPoints) continue;
            var queue = new Queue<int>(near);
            var group = new List<int>();
            while (queue.TryDequeue(out int j))
            {
                if (!assigned.Add(j)) continue;
                group.Add(tracks[j].Id);
                if (!visited.Add(j)) continue;
                var next = Neighbors(j);
                if (next.Length >= minPoints)
                    foreach (var k in next) queue.Enqueue(k);
            }
            groups.Add(group.ToArray());
        }
        return groups.ToArray();
    }
}

public sealed class TacticalPipeline(long maxGapMs = 3000)
{
    public static bool KnownBuilding(string label) => label is
        "ad" or "airsweeper" or "bombtower" or "canon" or "clancastle" or "eagle" or "inferno" or
        "kingpad" or "mortar" or "queenpad" or "rcpad" or "scattershot" or "th13" or "wardenpad" or "wizztower" or "xbow";

    private ByteTracker _tracker = new();
    private long? _last;
    public SpatialMaps Maps { get; private set; } = new();

    public void Reset()
    {
        _tracker = new ByteTracker();
        Maps = new SpatialMaps();
        _last = null;
    }

    public TacticalState Observe(IReadOnlyList<Detection> detections, long milliseconds,
        Func<string, Point, bool>? canTarget = null, Point[]? troops = null)
    {
        if (_last is long last && (milliseconds <= last || milliseconds - last > maxGapMs)) Reset();
        _last = milliseconds;
        // Discard HUD detections in canonical 1280 x 720 frames.
        var tracks = _tracker.Update(detections.Where(d => d.Center is { X: >= 200 and <= 1110, Y: >= 105 and <= 570 })
            .ToArray());
        Maps.Update(tracks);
        var stable = tracks.Where(t => KnownBuilding(t.Item.Label) && t.StrongHits >= 2 && t.Item.Confidence >= .55).ToArray();
        var groups = Dbscan.Group(stable);
        var clustered = groups.SelectMany(g => g).ToHashSet();
        var options = new List<Recommendation>();
        foreach (var t in stable)
        {
            var p = t.Item.Center;
            int cell = SpatialMaps.Cell(p);
            double density = Math.Min(Maps.Density[cell] / 3, 1);
            double quality = .55 * t.Item.Confidence + .2 * Maps.Confidence[cell] + .25 * density;
            quality -= Math.Min(.3, Maps.Movement[cell] / 50 + Maps.Change[cell] / 10);
            void Offer(string name, double affinity)
            {
                if (p.X is < 240 or > 1040 || p.Y is < 130 or > 510) return;
                if (canTarget != null && !canTarget(name, p)) return;
                double utility = quality * affinity;
                if (troops is { Length: > 0 })
                {
                    double distance = troops.Min(h => p.DistanceTo(h));
                    utility += (name == "Freeze" ? .18 : .08) * Math.Max(0, 1 - distance / 180);
                }
                if (utility >= .45)
                    options.Add(new Recommendation(name, p.X, p.Y, Math.Round(utility, 3),
                        $"{t.Item.Label} #{t.Id}, confidence {t.Item.Confidence:F2}, consecutive {t.StrongHits}", t.Id));
            }
            if (t.Item.Label == "ad")
            {
                Offer("Earthquake", 1.02);
                Offer("Lightning", 1);
            }
            if (t.Item.Label is "inferno" or "scattershot" or "eagle") Offer("Freeze", .95);
            if (clustered.Contains(t.Id)) Offer("Earthquake", .85);
        }
        return new TacticalState(tracks, groups, options.OrderByDescending(o => o.Score)
            .DistinctBy(o => o.Spell).ToArray());
    }
}
