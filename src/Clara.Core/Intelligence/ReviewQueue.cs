using System.Text.Json;
using Clara.Core.Logging;
using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class ReviewQueue(string logs, Func<long>? clock = null)
{
    private readonly Dictionary<string, (long Time, int Count)> _last = [];
    private int _count;

    public void Save(string reason, Mat frame, Rect2D? region = null, Mat? after = null)
    {
        long now = clock?.Invoke() ?? Environment.TickCount64;
        var previous = _last.GetValueOrDefault(reason);
        // Frequent cloud transitions and confirmed casts must leave room for rare payment failures.
        int limit = reason.StartsWith("wall-", StringComparison.Ordinal) ? 120 : 100;
        if (_count >= limit || previous.Count >= 8 || (previous.Count > 0 && now - previous.Time < 10000)) return;
        _last[reason] = (now, previous.Count + 1);
        _count++;
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(logs, "review", Guid.NewGuid().ToString("N")));
            void Write(string name, Mat source)
            {
                if (!Cv2.ImWrite(Path.Combine(dir.FullName, name + ".png"), source))
                    throw new IOException("Could not write review frame");
            }
            Write("frame", frame);
            if (after != null) Write("after", after);
            if (region is { } r)
            {
                var box = new Rect(r.X, r.Y, r.Width, r.Height).Intersect(new Rect(0,0,frame.Width,frame.Height));
                if (box.Width > 0 && box.Height > 0)
                {
                    using var crop = new Mat(frame, box);
                    Write("crop", crop);
                }
            }
            File.WriteAllText(Path.Combine(dir.FullName, "review.json"), JsonSerializer.Serialize(new
            {
                reason, region, paired = after != null, status = "pending", time = DateTimeOffset.UtcNow
            }));
        }
        catch (Exception ex)
        {
            ClaraLog.Error("ReviewQueue", "CaptureFailed", ex);
        }
    }
}
