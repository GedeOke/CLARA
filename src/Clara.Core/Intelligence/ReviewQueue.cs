using System.Text.Json;
using Clara.Core.Logging;
using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class ReviewQueue(string logs)
{
    private readonly Dictionary<string, long> _last = [];
    private int _count;

    public void Save(string reason, Mat frame, Rect2D? region = null, Mat? after = null)
    {
        long now = Environment.TickCount64;
        if (_count >= 120 || (_last.TryGetValue(reason, out var last) && now - last < 10000)) return;
        _last[reason] = now;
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
