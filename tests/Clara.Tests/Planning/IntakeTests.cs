using Clara.Core.Planning;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Planning;

public class IntakeTests
{
    private const string Export = """{"tag":"#D","timestamp":1759777929,"buildings":[{"data":1000021,"lvl":7,"timer":16783},{"data":1000010,"lvl":12,"cnt":236}]}""";

    [Fact]
    public void ImportIsStableAndConflictsRequireCorrection()
    {
        using var db = new VillageStore(":memory:");
        var first = db.Import(Export);
        Assert.Equal(first.Id, db.Import(Export).Id);
        Assert.Equal(1759794712L, first.Buildings[0].ExpectedFinish);
        db.Import(Export.Replace("1759777929","1759777928"));
        Assert.Equal(first.Id, db.Snapshot("#D").Selected!.Id);
        var other = db.Import(Export.Replace("236","235"));
        Assert.Equal("conflict", db.Snapshot("#D").Status);
        db.Resolve("#D", other.Id);
        Assert.Equal(235, db.Snapshot("#D").Selected!.Buildings[1].Count);
        Assert.Equal("unknown", db.Snapshot("#D", 1).Status);
        Assert.Throws<InvalidDataException>(() => db.Import(Export.Replace("236","-1")));
        Assert.Throws<InvalidDataException>(() => db.Import(Export.Replace("buildings","other")));
    }

    [Fact]
    public void BlankZeroAndClippedCropAreDifferent()
    {
        using var reader = new CocDigitReader();
        using var empty = new Mat(48,120,MatType.CV_8UC3,Scalar.Black);
        using var zero = CocDigitReader.RenderOutlinedLabelForTest("0", Scalar.Black);
        Assert.Null(reader.Inspect(empty).Value);
        Assert.Equal(0L, reader.Inspect(zero).Value);
        using var clipped = new Mat(zero, new Rect(zero.Width / 2,0,zero.Width/2,zero.Height));
        Assert.Null(reader.Inspect(clipped).Value);
    }
}
