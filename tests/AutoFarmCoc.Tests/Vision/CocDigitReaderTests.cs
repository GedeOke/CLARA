using AutoFarmCoc.Core.Vision;
using OpenCvSharp;

namespace AutoFarmCoc.Tests.Vision;

public sealed class CocDigitReaderTests
{
    [Theory]
    [InlineData("742 500", 742_500L)]
    [InlineData("1 250 000", 1_250_000L)]
    [InlineData("6 489", 6_489L)]
    [InlineData("903 120", 903_120L)]
    public void ReadNumber_ParsesWhiteOutlinedResourceCountersOverColoredBackground(string label, long expected)
    {
        using var reader = new CocDigitReader();
        using var roi = CocDigitReader.RenderOutlinedLabelForTest(label, new Scalar(48, 115, 62));

        var actual = reader.ReadNumber(roi);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("2/5", 2, 5)]
    [InlineData("1/6", 1, 6)]
    [InlineData("0/5", 0, 5)]
    public void ReadBuilderCounter_ParsesFreeAndTotalBuilders(string label, int expectedFree, int expectedTotal)
    {
        using var reader = new CocDigitReader();
        using var roi = CocDigitReader.RenderOutlinedLabelForTest(label, new Scalar(55, 70, 95));

        var parsed = reader.ReadBuilderCounter(roi);

        Assert.NotNull(parsed);
        Assert.Equal(expectedFree, parsed.Value.FreeBuilders);
        Assert.Equal(expectedTotal, parsed.Value.TotalBuilders);
    }

    [Fact]
    public void ReadNumber_ReturnsZero_OnBlankRoi()
    {
        using var reader = new CocDigitReader();
        using var blank = new Mat(34, 180, MatType.CV_8UC3, new Scalar(40, 80, 40));

        Assert.Equal(0L, reader.ReadNumber(blank));
    }
}
