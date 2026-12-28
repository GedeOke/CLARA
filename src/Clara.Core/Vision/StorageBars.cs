using OpenCvSharp;

namespace Clara.Core.Vision;

public static class StorageBars
{
    // At 720p the last pixel can represent ~100k. Reject non-round amounts
    // even when a nearly full bar renders identically to a capped one.
    public static bool BothFull(Mat gold, Mat elixir, long g, long e) =>
        g > 0 && e > 0 && g % 50_000 == 0 && e % 50_000 == 0 &&
        Filled(gold, true) && Filled(elixir, false);

    public static bool Full(Mat bar, bool gold, long? amount) =>
        amount > 0 && amount % 50_000 == 0 && Filled(bar, gold);

    public static bool DarkFull(Mat bar, long? amount)
    {
        if (amount is not > 0 || amount % 1000 != 0 || bar.Width < 24 ||
            bar.Height < 22 || bar.Type() != MatType.CV_8UC3) return false;
        using var edge = new Mat(bar, new Rect(1, 14, 20, 6));
        using var mask = new Mat();
        Cv2.InRange(edge, new Scalar(43, 5, 31), new Scalar(59, 21, 47), mask);
        return Cv2.CountNonZero(mask) >= 114;
    }

    private static bool Filled(Mat bar, bool gold)
    {
        if (bar.Width < 40 || bar.Height < 24 || bar.Type() != MatType.CV_8UC3) return false;
        // Bars fill from right to left. Sample the end opposite the resource icon.
        using var edge = new Mat(bar, new Rect(0, 13, 36, 10));
        using var mask = new Mat();
        if (gold)
            Cv2.InRange(edge, new Scalar(0, 155, 190), new Scalar(145, 255, 255), mask);
        else
            Cv2.InRange(edge, new Scalar(145, 0, 145), new Scalar(255, 130, 255), mask);
        return Cv2.CountNonZero(mask) >= 340;
    }
}
