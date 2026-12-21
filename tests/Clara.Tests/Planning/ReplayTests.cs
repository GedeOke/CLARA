using Clara.Core.Planning;

namespace Clara.Tests.Planning;

public class ReplayTests
{
    [Fact]
    public void ReplayDistinguishesChangesFromOriginal()
    {
        using var db = new VillageStore(":memory:");
        var f = db.Save(PlannerTests.Sample);
        Assert.True(db.Replay(f.Id).MatchesOriginal);
        var comparison = db.Replay(f.Id, f.Inputs with { IncomePerHour = 1000000 });
        Assert.False(comparison.MatchesOriginal);
        Assert.Equal(-7200L, comparison.ChangeInDelaySeconds);
        Assert.Equal(14400L, db.Explain(f.Id).Result.DelaySeconds);
        Assert.Throws<InvalidDataException>(() => db.Replay(f.Id, f.Inputs with { VillageId = "other" }));
    }

    [Fact]
    public void RangeReportsBothCasesAndAbstainsOnTieChange()
    {
        var r = Planner.Compare(PlannerTests.Sample with { Balance = 11000000, LowIncomePerHour = 0, HighIncomePerHour = 3000000 });
        Assert.Equal("save", r.Low!.Winner);
        Assert.Equal("tie", r.High!.Winner);
        Assert.Null(r.Winner);
    }
}
