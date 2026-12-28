using System.Text;
using Clara.Core.Logging;
using OpenCvSharp;

namespace Clara.Core.Vision;

public readonly record struct BuilderCounterReading(int FreeBuilders, int TotalBuilders);

public sealed class CocDigitReader : IDisposable
{
    private const int GlyphWidth = 20;
    private const int GlyphHeight = 28;

    private readonly Dictionary<char, Mat> _glyphTemplates = new();
    private readonly Dictionary<char, List<Mat>> _hudVariants = new();
    private readonly Dictionary<char, List<Mat>> _enemyVariants = new();
    private readonly Mat? _bonusIcon;
    private bool _disposed;

    public CocDigitReader(string? digitsDirectory = null)
    {
        LoadDefaultGlyphs();
        var customLoaded = 0;

        if (!string.IsNullOrWhiteSpace(digitsDirectory) && Directory.Exists(digitsDirectory))
        {
            customLoaded = LoadCustomGlyphOverrides(digitsDirectory);
            var icon = Path.Combine(digitsDirectory, "enemy", "loot-bonus.png");
            if (File.Exists(icon)) _bonusIcon = Cv2.ImRead(icon);
        }

        ClaraLog.Debug(
            "CocDigitReader",
            "Initialized",
            ("digitsDir", digitsDirectory ?? "built-in"),
            ("totalGlyphs", _glyphTemplates.Count),
            ("customOverrides", customLoaded));
    }

    public record Inspection(string Status, long? Value, double MinimumScore, int Glyphs);

    public Inspection InspectCounter(Mat crop, GameScreen screen, bool enemy, bool tinted = false)
    {
        var visible = enemy
            ? screen is GameScreen.EnemyBaseScout or GameScreen.ActiveCombat
            : screen == GameScreen.HomeVillage;
        return visible ? Inspect(crop, tinted, enemy) : new("unavailable", null, 0, 0);
    }

    private Mat CounterMask(Mat crop, bool tinted, bool enemy)
    {
        // The bonus icon sits between the already adjusted amount and the 2x badge.
        // Its presence also changes dark elixir from white to yellow.
        if (enemy && crop.Channels() == 3 && _bonusIcon != null && crop.Width >= 100 &&
            TemplateMatcher.FindBest(crop, _bonusIcon, .70) is { Found: true } bonus &&
            bonus.Bounds.X > 18 && bonus.Bounds.Y is >= 5 and <= 12)
        {
            using var amount = new Mat(crop, new Rect(0, 0, bonus.Bounds.X - 2, crop.Height));
            var yellow = new Mat();
            Cv2.InRange(amount, new Scalar(0, 205, 205), new Scalar(155, 255, 255), yellow);
            // The left edge of the loot ROI includes part of the gold coin.
            Cv2.Rectangle(yellow, new Rect(0, 0, 7, yellow.Height), Scalar.Black, -1);
            using var leadingDigit = new Mat(yellow, new Rect(8, 0, 8, yellow.Height));
            if (Cv2.CountNonZero(leadingDigit) >= 12) return yellow;
            yellow.Dispose();
        }
        return ExtractWhiteGlyphMask(crop, tinted);
    }

    public Inspection Inspect(Mat crop, bool tinted = false, bool enemy = false)
    {
        if (crop.Empty()) return new("missing", null, 0, 0);
        using var mask = CounterMask(crop, tinted, enemy);
        var boxes = SegmentGlyphBoxes(mask);
        if (boxes.Count == 0) return new("missing", null, 0, 0);
        if (enemy && _enemyVariants.Count > 0)
        {
            // Loot is left-aligned. Stop before detached scenery beyond the last group.
            // The spaces between thousands are narrower than one digit height.
            for (var i = 1; i < boxes.Count; i++)
            {
                if (boxes[i].X - boxes[i - 1].Right <= boxes[i - 1].Height) continue;
                boxes.RemoveRange(i, boxes.Count - i);
                break;
            }
        }
        var text = new StringBuilder();
        var minimum = 1.0;
        foreach (var box in boxes)
        {
            if (box.X == 0 || box.Y == 0 || box.Right == mask.Width || box.Bottom == mask.Height)
                return new("clipped", null, 0, boxes.Count);
            using var glyph = new Mat(mask, box);
            using var normalized = NormalizeBinaryGlyph(glyph);
            var best = _glyphTemplates.Where(g => char.IsAsciiDigit(g.Key))
                .Select(g => (Digit: g.Key, Score: Score(normalized, g.Key, g.Value, enemy)))
                .OrderByDescending(g => g.Score).Take(2).ToArray();
            minimum = Math.Min(minimum, best[0].Score);
            if (minimum < 0.5 || best[0].Score - best[1].Score < 0.05)
                return new("ambiguous", null, minimum, boxes.Count);
            text.Append(best[0].Digit);
        }
        return long.TryParse(text.ToString(), out var number)
            ? new("candidate", number, minimum, boxes.Count)
            : new("overflow", null, minimum, boxes.Count);
    }

    public long? ReadWallBalance(Mat crop, long? expected)
    {
        var primary = Inspect(crop).Value;
        if (primary.HasValue || expected is null || crop.Width != 170 || crop.Height != 32)
            return primary;

        // Scenery can show through the empty left end of the Builder bar.
        // A narrower reading may only corroborate a previously known balance.
        using var right = new Mat(crop, new Rect(36, 0, 134, 32));
        var value = Inspect(right).Value;
        return value == expected ? value : null;
    }

    public long ReadNumber(Mat bgrRoi, bool allowTintedLoot = false)
    {
        var text = ReadTokens(bgrRoi, allowSlash: false, allowTintedLoot, out var boxCount);
        if (text.Length == 0)
        {
            ClaraLog.Debug("CocDigitReader", "ReadNumberEmpty", ("boxes", boxCount), ("roi", $"{bgrRoi.Cols}x{bgrRoi.Rows}"));
            return 0L;
        }

        var parsed = long.TryParse(text, out var value) ? value : 0L;
        ClaraLog.Debug("CocDigitReader", "ReadNumber", ("tokens", text), ("value", parsed), ("boxes", boxCount));
        return parsed;
    }

    public BuilderCounterReading? ReadBuilderCounter(Mat bgrRoi)
    {
        if (bgrRoi.Empty()) return null;
        using var mask = ExtractWhiteGlyphMask(bgrRoi);
        var boxes = SegmentGlyphBoxes(mask);
        if (boxes.Count != 3) return null;

        using var separator = new Mat(mask, boxes[1]);
        if (!IsBuilderSeparator(separator)) return null;

        int? Digit(Rect box)
        {
            using var glyph = new Mat(mask, box);
            using var normalized = NormalizeBinaryGlyph(glyph);
            return ClassifyGlyph(normalized, allowSlash: false) - '0';
        }

        var free = Digit(boxes[0]);
        var total = Digit(boxes[2]);
        if (free == null || total is not (> 0 and <= 7) || free > total) return null;
        ClaraLog.Debug("CocDigitReader", "ReadBuilders", ("free", free), ("total", total));
        return new BuilderCounterReading(free.Value, total.Value);
    }

    private static bool IsBuilderSeparator(Mat glyph)
    {
        // A slash slopes left down the whole glyph. A seven also has a horizontal top stroke.
        if (glyph.Width >= glyph.Height || glyph.Width < 4) return false;
        int first = 0, last = 0;
        var rows = glyph.AsRows<byte>();
        var height = glyph.Height;
        for (int y = 0; y < height; y++)
        {
            var row = rows[y];
            int left = row.IndexOfAnyExcept((byte)0);
            int width = row.LastIndexOfAnyExcept((byte)0) - left + 1;
            if (left < 0 || width * 4 > row.Length * 3) return false;
            int center = left + width / 2;
            if (y == 0) first = center;
            last = center;
        }
        return first - last >= glyph.Width * .4;
    }

    public int ExportSegmentedGlyphs(Mat bgrRoi, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        using var whiteMask = ExtractWhiteGlyphMask(bgrRoi);
        var boxes = SegmentGlyphBoxes(whiteMask);

        for (var i = 0; i < boxes.Count; i++)
        {
            using var sub = new Mat(whiteMask, boxes[i]);
            using var normalized = NormalizeBinaryGlyph(sub);
            Cv2.ImWrite(Path.Combine(outputDirectory, $"glyph_{i:D2}.png"), normalized);
        }

        return boxes.Count;
    }

    public static Mat RenderOutlinedLabelForTest(string text, Scalar backgroundBgr)
    {
        var width = Math.Max(64, (text.Length * 22) + 20);
        var canvas = new Mat(40, width, MatType.CV_8UC3, backgroundBgr);
        var cursorX = 12;

        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                cursorX += 10;
                continue;
            }

            var token = ch.ToString();
            var origin = new Point(cursorX, 30);
            Cv2.PutText(canvas, token, origin, HersheyFonts.HersheySimplex, 0.78, new Scalar(0, 0, 0), 5, LineTypes.Link8);
            Cv2.PutText(canvas, token, origin, HersheyFonts.HersheySimplex, 0.78, new Scalar(255, 255, 255), 2, LineTypes.Link8);
            cursorX += ch == '/' ? 18 : 20;
        }

        return canvas;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var mat in _glyphTemplates.Values)
        {
            mat.Dispose();
        }

        _bonusIcon?.Dispose();
        _glyphTemplates.Clear();
        foreach (var variants in _hudVariants.Values.Concat(_enemyVariants.Values))
            foreach (var glyph in variants) glyph.Dispose();
        _hudVariants.Clear();
        _enemyVariants.Clear();
        _disposed = true;
    }

    private string ReadTokens(Mat bgrRoi, bool allowSlash, bool allowTintedLoot, out int segmentedBoxes)
    {
        segmentedBoxes = 0;
        if (bgrRoi.Empty())
        {
            return string.Empty;
        }

        using var whiteMask = ExtractWhiteGlyphMask(bgrRoi, allowTintedLoot);
        var boxes = SegmentGlyphBoxes(whiteMask);
        segmentedBoxes = boxes.Count;
        if (boxes.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(boxes.Count);
        foreach (var box in boxes)
        {
            using var glyph = new Mat(whiteMask, box);
            using var normalized = NormalizeBinaryGlyph(glyph);
            var matched = ClassifyGlyph(normalized, allowSlash);
            if (matched.HasValue)
            {
                sb.Append(matched.Value);
            }
        }

        return sb.ToString();
    }

    private char? ClassifyGlyph(Mat normalizedGlyph, bool allowSlash)
    {
        char? bestChar = null;
        var bestScore = -1.0;

        foreach (var (symbol, template) in _glyphTemplates)
        {
            if (!allowSlash && symbol == '/')
            {
                continue;
            }

            var score = Score(normalizedGlyph, symbol, template);
            if (score > bestScore)
            {
                bestScore = score;
                bestChar = symbol;
            }
        }

        return bestScore >= 0.32 ? bestChar : null;
    }

    private double Score(Mat glyph, char symbol, Mat template, bool enemy = false)
    {
        var score = ComputeBinaryIoU(glyph, template);
        var samples = enemy ? _enemyVariants : _hudVariants;
        if (samples.TryGetValue(symbol, out var variants))
            foreach (var candidate in variants)
                score = Math.Max(score, ComputeBinaryIoU(glyph, candidate));
        return score;
    }

    private static double ComputeBinaryIoU(Mat a, Mat b)
    {
        using var intersection = new Mat();
        using var union = new Mat();
        Cv2.BitwiseAnd(a, b, intersection);
        Cv2.BitwiseOr(a, b, union);

        var unionPixels = Cv2.CountNonZero(union);
        if (unionPixels == 0)
        {
            return 0.0;
        }

        return (double)Cv2.CountNonZero(intersection) / unionPixels;
    }

    private static Mat ExtractWhiteGlyphMask(Mat bgrOrGray, bool allowTintedLoot = false)
    {
        var mask = new Mat();
        if (bgrOrGray.Channels() == 1)
        {
            Cv2.Threshold(bgrOrGray, mask, 195, 255, ThresholdTypes.Binary);
            return mask;
        }

        // Village HUD bars use pure white fills (S<=38), while enemy loot Gold/Elixir digits are bright pale yellow/pink (S<=135).
        using var hsv = new Mat();
        Cv2.CvtColor(bgrOrGray, hsv, ColorConversionCodes.BGR2HSV);
        var maxSat = allowTintedLoot ? 135 : 38;
        Cv2.InRange(hsv, new Scalar(0, 0, 215), new Scalar(180, maxSat, 255), mask);
        return mask;
    }

    private static List<Rect> SegmentGlyphBoxes(Mat binaryMask)
    {
        Cv2.FindContours(
            binaryMask,
            out var contours,
            out _,
            RetrievalModes.External,
            ContourApproximationModes.ApproxSimple);

        var rawBoxes = new List<Rect>();
        foreach (var contour in contours)
        {
            var box = Cv2.BoundingRect(contour);
            if (box.Height >= 7 && box.Width >= 2)
            {
                rawBoxes.Add(box);
            }
        }

        rawBoxes.Sort((a, b) => a.X.CompareTo(b.X));

        // Merge vertically split fragments whose horizontal spans overlap by more than half.
        var merged = new List<Rect>();
        foreach (var box in rawBoxes)
        {
            if (merged.Count == 0)
            {
                merged.Add(box);
                continue;
            }

            var prev = merged[^1];
            var overlapStart = Math.Max(prev.X, box.X);
            var overlapEnd = Math.Min(prev.Right, box.Right);
            var overlapWidth = overlapEnd - overlapStart;
            var minWidth = Math.Min(prev.Width, box.Width);

            if (minWidth > 0 && overlapWidth > minWidth * 0.5)
            {
                var left = Math.Min(prev.X, box.X);
                var top = Math.Min(prev.Y, box.Y);
                var right = Math.Max(prev.Right, box.Right);
                var bottom = Math.Max(prev.Bottom, box.Bottom);
                merged[^1] = new Rect(left, top, right - left, bottom - top);
            }
            else
            {
                merged.Add(box);
            }
        }

        // A reflection on the left of the storage bar can form a thin diagonal.
        // Only discard an isolated leading streak, never a wide digit within the number.
        if (merged.Count > 1 && merged[0].Width >= 2 * merged[0].Height &&
            merged[1].Left - merged[0].Right > merged[0].Height)
        {
            using var streak = new Mat(binaryMask, merged[0]);
            if (Cv2.CountNonZero(streak) < streak.Total() * 0.35)
                merged.RemoveAt(0);
        }
        return merged;
    }

    private static Mat NormalizeBinaryGlyph(Mat tightBinaryCrop)
    {
        var canvas = new Mat(GlyphHeight, GlyphWidth, MatType.CV_8UC1, Scalar.Black);
        if (tightBinaryCrop.Empty() || tightBinaryCrop.Cols <= 0 || tightBinaryCrop.Rows <= 0)
        {
            return canvas;
        }

        // Preserve aspect ratio inside the 20x28 box so narrow digits like '1' never stretch into blocks.
        var scale = Math.Min(
            (GlyphWidth - 2.0) / tightBinaryCrop.Cols,
            (GlyphHeight - 2.0) / tightBinaryCrop.Rows);

        var scaledW = Math.Clamp((int)Math.Round(tightBinaryCrop.Cols * scale), 1, GlyphWidth);
        var scaledH = Math.Clamp((int)Math.Round(tightBinaryCrop.Rows * scale), 1, GlyphHeight);

        using var resized = new Mat();
        Cv2.Resize(tightBinaryCrop, resized, new Size(scaledW, scaledH), 0, 0, InterpolationFlags.Linear);
        Cv2.Threshold(resized, resized, 110, 255, ThresholdTypes.Binary);

        var offsetX = (GlyphWidth - scaledW) / 2;
        var offsetY = (GlyphHeight - scaledH) / 2;
        using var target = new Mat(canvas, new Rect(offsetX, offsetY, scaledW, scaledH));
        resized.CopyTo(target);
        return canvas;
    }

    private void LoadDefaultGlyphs()
    {
        char[] symbols = ['0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '/'];
        foreach (var symbol in symbols)
        {
            using var rendered = RenderOutlinedLabelForTest(symbol.ToString(), new Scalar(30, 30, 30));
            using var mask = ExtractWhiteGlyphMask(rendered);
            var boxes = SegmentGlyphBoxes(mask);
            if (boxes.Count > 0)
            {
                using var crop = new Mat(mask, boxes[0]);
                _glyphTemplates[symbol] = NormalizeBinaryGlyph(crop);
            }
        }
    }

    private static void LoadVariants(string path, char digit, Dictionary<char, List<Mat>> samples)
    {
        if (!File.Exists(path)) return;
        using var strip = Cv2.ImRead(path, ImreadModes.Grayscale);
        if (strip.Height != GlyphHeight || strip.Width % GlyphWidth != 0) return;

        var variants = new List<Mat>();
        var width = strip.Width;
        for (var x = 0; x < width; x += GlyphWidth)
            variants.Add(new Mat(strip, new Rect(x, 0, GlyphWidth, GlyphHeight)));
        samples[digit] = variants;
    }

    private int LoadCustomGlyphOverrides(string digitsDirectory)
    {
        var loadedCount = 0;
        for (var digit = 0; digit <= 9; digit++)
        {
            var symbol = (char)('0' + digit);
            LoadVariants(Path.Combine(digitsDirectory, "enemy", $"{digit}.png"), symbol, _enemyVariants);
            LoadVariants(Path.Combine(digitsDirectory, $"{digit}.hud.png"), symbol, _hudVariants);
            if (TryOverrideGlyph(symbol, Path.Combine(digitsDirectory, $"{digit}.png")))
            {
                loadedCount++;
            }
        }

        if (TryOverrideGlyph('/', Path.Combine(digitsDirectory, "slash.png")))
        {
            loadedCount++;
        }

        return loadedCount;
    }

    private bool TryOverrideGlyph(char symbol, string filePath)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        using var loaded = Cv2.ImRead(filePath, ImreadModes.Color);
        if (loaded.Empty())
        {
            return false;
        }

        using var mask = ExtractWhiteGlyphMask(loaded);
        var boxes = SegmentGlyphBoxes(mask);
        using var sourceCrop = boxes.Count > 0 ? new Mat(mask, boxes[0]) : mask.Clone();

        if (_glyphTemplates.Remove(symbol, out var previous))
        {
            previous.Dispose();
        }

        _glyphTemplates[symbol] = NormalizeBinaryGlyph(sourceCrop);
        return true;
    }
}
