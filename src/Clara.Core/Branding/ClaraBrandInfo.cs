using System.Reflection;
using OpenCvSharp;

namespace Clara.Core.Branding;

public readonly record struct RgbPixel(byte R, byte G, byte B);

public static class ClaraBrandInfo
{
    public const string Acronym = "CLARA";
    public const string Expansion = "Clash Loot & Automated Resource Assistant";
    public const string CliCommand = "clara";
    public const string Tagline = "Unattended resource farming, wall dumping, and builder automation for Google Play Games PC";

    public static string InformationalVersion
    {
        get
        {
            var assembly = typeof(ClaraBrandInfo).Assembly;
            var attr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(attr))
            {
                return attr;
            }

            var ver = assembly.GetName().Version;
            return ver is null ? "1.0.0" : $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }
    }

    public static string ShortInformationalVersion
    {
        get
        {
            var info = InformationalVersion;
            var plusIndex = info.IndexOf('+');
            if (plusIndex <= 0 || info.Length <= plusIndex + 8)
            {
                return info;
            }

            return info[..(plusIndex + 8)];
        }
    }

    public static string SemVer
    {
        get
        {
            var info = InformationalVersion;
            var plusIndex = info.IndexOf('+');
            return plusIndex > 0 ? info[..plusIndex] : info;
        }
    }

    public static RgbPixel[,] DecodeLogoGrid(ReadOnlySpan<byte> imageBytes, int width = 28, int height = 28)
    {
        if (imageBytes.IsEmpty || width <= 0 || height <= 0)
        {
            return new RgbPixel[Math.Max(1, height), Math.Max(1, width)];
        }

        using var decoded = Cv2.ImDecode(imageBytes.ToArray(), ImreadModes.Color);
        if (decoded.Empty())
        {
            return new RgbPixel[height, width];
        }

        using var resized = new Mat();
        Cv2.Resize(decoded, resized, new Size(width, height), 0, 0, InterpolationFlags.Area);

        var grid = new RgbPixel[height, width];
        var indexer = resized.AsRows<Vec3b>();
        for (var y = 0; y < height; y++)
        {
            var row = indexer[y];
            for (var x = 0; x < width; x++)
            {
                var bgr = row[x];
                grid[y, x] = new RgbPixel(bgr.Item2, bgr.Item1, bgr.Item0);
            }
        }

        return grid;
    }
}
