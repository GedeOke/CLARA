using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Vision;

public class VillageHudTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    private static Mat Crop(string name) => Cv2.ImRead(Path.Combine(Root, "tests/Clara.Tests/Vision/Fixtures", name + ".png"));

    [Theory]
    [InlineData("elixir-background", 9369942)]
    [InlineData("elixir-builder", 2381958)]
    [InlineData("gold", 17175366)]
    [InlineData("gold-dec17", 4307845)]
    [InlineData("home-three", 7163918)]
    [InlineData("elixir", 11711536)]
    [InlineData("dark", 212107)]
    [InlineData("dark-return", 217391)]
    [InlineData("gold-chain", 17832210)]
    [InlineData("dark-chain", 218051)]
    [InlineData("gold-full", 18000000)]
    [InlineData("elixir-after", 13581770)]
    [InlineData("dark-after", 223282)]
    [InlineData("elixir-resume", 14208951)]
    [InlineData("dark-resume", 232865)]
    [InlineData("dark-wall-return", 267199)]
    [InlineData("elixir-cycle1", 15143300)]
    [InlineData("elixir-cycle2", 15604841)]
    public void ActualVillageHudMatchesBothReaders(string name, long expected)
    {
        using var crop = Crop(name);
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        Assert.Equal(expected, reader.ReadNumber(crop));
        var result = reader.Inspect(crop);
        Assert.Equal(expected, result.Value);
        Assert.Equal(expected.ToString().Length, result.Glyphs);
    }

    [Fact]
    public void BuilderBalanceRejectsUnconfirmedDigitsBehindScenery()
    {
        using var crop = Crop("wall-elixir-scenery");
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        Assert.Null(reader.Inspect(crop).Value);
        Assert.Equal(10_000_000L, reader.ReadWallBalance(crop, 10_000_000));
        Assert.Null(reader.ReadWallBalance(crop, 8_000_000));
        Assert.Null(reader.ReadWallBalance(crop, null));
    }

    [Fact]
    public void ReadsRemainingEventTroopOnLiftedCard()
    {
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        using var crop = Crop("count-bg-six");
        using var area = new Mat(frame, new Rect(328,618,crop.Width,crop.Height));
        crop.CopyTo(area);
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        Assert.Equal(6,DeploymentVision.Count(frame,new(328,626,70,86),reader));
    }

    [Fact]
    public void FullBarsRequireColorAndCapacityEvidence()
    {
        using var gold = Crop("gold-full");
        using var elixir = Crop("elixir-full");
        using var partial = Crop("elixir-cycle2");
        using var near = Crop("gold-chain");
        Assert.True(StorageBars.BothFull(gold, elixir, 18000000, 18000000));
        Assert.True(StorageBars.BothFull(gold, elixir, 20000000, 21500000));
        Assert.True(StorageBars.BothFull(gold, elixir, 1750000, 2250000));
        Assert.False(StorageBars.BothFull(gold, elixir, 1749999, 2250000));
        Assert.False(StorageBars.BothFull(near, elixir, 17832210, 18000000));
        Assert.False(StorageBars.BothFull(gold, partial, 18000000, 16000000));
        Assert.False(StorageBars.BothFull(elixir, gold, 18000000, 18000000));
    }

    [Fact]
    public void BuilderSlashMustNotBeReadAsSeven()
    {
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        using var crop = Crop("builder-four");
        Assert.Equal(new BuilderCounterReading(4, 5), reader.ReadBuilderCounter(crop));
    }

    [Theory]
    [InlineData("475")]
    [InlineData("4/0")]
    [InlineData("6/5")]
    [InlineData("4/55")]
    public void MalformedBuilderReadingsStayUnknown(string text)
    {
        using var reader = new CocDigitReader();
        using var roi = CocDigitReader.RenderOutlinedLabelForTest(text, Scalar.Black);
        Assert.Null(reader.ReadBuilderCounter(roi));
    }

    [Fact]
    public void ActualBuilderCountIsPreserved()
    {
        using var crop = Crop("builder");
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        Assert.Equal(new BuilderCounterReading(1, 5), reader.ReadBuilderCounter(crop));
    }

    [Fact]
    public void ReadBuilderCounter_AcceptsSevenBuildersForGoblinBuilder()
    {
        using var reader = new CocDigitReader();
        using var roi = CocDigitReader.RenderOutlinedLabelForTest("6/7", Scalar.Black);
        Assert.Equal(new BuilderCounterReading(6, 7), reader.ReadBuilderCounter(roi));
    }
}
