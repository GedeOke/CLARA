using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public readonly record struct Detection(string Label, Rect Box, float Confidence)
{
    public Point Center => new(Box.X + Box.Width / 2, Box.Y + Box.Height / 2);

    public static double IoU(Rect a, Rect b)
    {
        var intersection = a.Intersect(b);
        var area = (double)intersection.Width * intersection.Height;
        return area / Math.Max(1, (double)a.Width * a.Height + (double)b.Width * b.Height - area);
    }
}

public readonly record struct ImageTransform(int Width, int Height, int Size)
{
    public double Scale => (double)Size / Math.Max(Width, Height);
    public int W => (int)Math.Round(Width * Scale);
    public int H => (int)Math.Round(Height * Scale);
    public int Left => (Size - W) / 2;
    public int Top => (Size - H) / 2;

    public Rect Restore(float x, float y, float w, float h)
    {
        int x1 = (int)Math.Clamp(Math.Round((x - w / 2 - Left) / Scale), 0, Width);
        int y1 = (int)Math.Clamp(Math.Round((y - h / 2 - Top) / Scale), 0, Height);
        int x2 = (int)Math.Clamp(Math.Round((x + w / 2 - Left) / Scale), 0, Width);
        int y2 = (int)Math.Clamp(Math.Round((y + h / 2 - Top) / Scale), 0, Height);
        return new Rect(x1, y1, x2 - x1, y2 - y1);
    }
}

public static class YoloDecoder
{
    public static List<Detection> Decode(ReadOnlySpan<float> data, string[] labels, ImageTransform map, bool rawX)
    {
        int columns = labels.Length + 5;
        if (labels.Length == 0 || data.Length % columns != 0)
            throw new InvalidDataException("Expected rows of cx, cy, width, height, objectness and class scores.");
        var candidates = new List<Detection>();
        for (int i = 0; i < data.Length; i += columns)
        {
            var row = data.Slice(i, columns);
            if (row[4] < .1f) continue;
            int best = 5;
            for (int j = 6; j < columns; j++)
                if (row[j] > row[best]) best = j;
            float score = row[4] * row[best];
            if (!float.IsFinite(score) || score < .1f || score > 1) continue;
            float x = row[0], y = row[1], w = row[2], h = row[3];
            if (rawX)
            {
                int cell = i / columns;
                int stride = 8;
                while (stride < 32 && cell >= (map.Size / stride) * (map.Size / stride))
                {
                    cell -= (map.Size / stride) * (map.Size / stride);
                    stride *= 2;
                }
                x = (x + cell % (map.Size / stride)) * stride;
                y = (y + cell / (map.Size / stride)) * stride;
                w = MathF.Exp(w) * stride;
                h = MathF.Exp(h) * stride;
            }
            if (!float.IsFinite(x + y + w + h) || w <= 0 || h <= 0) continue;
            var box = map.Restore(x, y, w, h);
            if (box.Width >= 3 && box.Height >= 3)
                candidates.Add(new Detection(labels[best - 5], box, score));
        }
        var result = new List<Detection>();
        foreach (var item in candidates.OrderByDescending(d => d.Confidence).Take(1000))
        {
            if (!result.Any(d => d.Label == item.Label && Detection.IoU(d.Box, item.Box) > .45))
                result.Add(item);
            if (result.Count == 150) break;
        }
        return result;
    }
}

public sealed class VillageDetector : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string[] _labels;
    public bool IsHomeModel { get; }
    private readonly bool _rawX;
    private readonly int _side;
    private readonly DenseTensor<float> _input;
    private readonly NamedOnnxValue[] _feeds;

    public VillageDetector(string path)
    {
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _session = new InferenceSession(path, options);
        try
        {
            var metadata = _session.ModelMetadata.CustomMetadataMap;
            _labels = JsonSerializer.Deserialize<string[]>(metadata["clara.labels"]) ?? [];
            IsHomeModel = metadata["clara.format"] == "home-grid";
            _rawX = metadata["clara.format"] switch
            {
                "yolov5" or "home-grid" => false,
                "yolox-raw" => true,
                _ => throw new InvalidDataException("Unsupported detection format")
            };
            var input = _session.InputMetadata.Single();
            var output = _session.OutputMetadata.Single().Value;
            if (input.Value.Dimensions is not [1, 3, var h, var w] || w != h || w is < 32 or > 1280 ||
                w % 32 != 0 || _labels.Length == 0 || _labels.Any(string.IsNullOrWhiteSpace) ||
                output.Dimensions is not [1, var rows, var columns] || columns != _labels.Length + 5 ||
                (_rawX && rows != 21 * (w / 32) * (w / 32)) ||
                input.Value.ElementType != typeof(float) || output.ElementType != typeof(float))
                throw new InvalidDataException("Invalid YOLO input or output dimensions.");
            _side = w;
            _input = new DenseTensor<float>([1, 3, h, w]);
            _feeds = [NamedOnnxValue.CreateFromTensor(input.Key, _input)];
        }
        catch
        {
            _session.Dispose();
            throw;
        }
    }

    public List<Detection> Detect(Mat frame)
    {
        if (frame.Empty() || frame.Type() != MatType.CV_8UC3) throw new ArgumentException("Expected BGR image");
        var map = new ImageTransform(frame.Width, frame.Height, _side);
        using var padded = new Mat(_side, _side, MatType.CV_8UC3, Scalar.All(114));
        using var target = new Mat(padded, new Rect(map.Left, map.Top, map.W, map.H));
        Cv2.Resize(frame, target, target.Size());
        using var blob = OpenCvSharp.Dnn.CvDnn.BlobFromImage(padded, _rawX ? 1 : 1.0 / 255,
            new Size(_side, _side), default, !_rawX);
        unsafe
        {
            new ReadOnlySpan<float>(blob.DataPointer, _input.Buffer.Length).CopyTo(_input.Buffer.Span);
        }
        using var results = _session.Run(_feeds);
        var tensor = (DenseTensor<float>)results.Single().AsTensor<float>();
        return YoloDecoder.Decode(tensor.Buffer.Span, _labels, map, _rawX);
    }

    public void Dispose() => _session.Dispose();
}
