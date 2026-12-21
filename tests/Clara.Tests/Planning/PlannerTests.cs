using Clara.Core.Planning;

namespace Clara.Tests.Planning;

public class PlannerTests
{
    public static Scenario Sample => Scenario.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "../../../../../docs/examples/plan.json")));

    [Fact]
    public void ComparesSavingsAtCompletion()
    {
        var result = Planner.Compare(Sample);
        Assert.Equal(14400L, result.DelaySeconds);
        Assert.Equal(18, result.Save.FinishUtc!.Value.Hour);
        Assert.Equal(22, result.Wall.FinishUtc!.Value.Hour);
        var concurrent = Planner.Compare(Sample with { Builders = [new(0,true),new(18000,false)] });
        Assert.Equal(0L, concurrent.DelaySeconds);
        Assert.Equal(6500000L, concurrent.Save.FinalBalance);
        Assert.Equal(4500000L, concurrent.Wall.FinalBalance);
    }

    [Fact]
    public void DistinguishesUnknownBlockedAndLate()
    {
        var missing = Planner.Compare(Sample with { IncomePerHour = null });
        Assert.Equal("unknown", missing.Wall.Status);
        Assert.Equal(2000000L, missing.Wall.Gap);
        Assert.Null(missing.Winner);
        Assert.Equal("blocked", Planner.Compare(Sample with { IncomePerHour = 0 }).Wall.Status);
        Assert.Equal("blocked", Planner.Compare(Sample with { Reserve = 8000000 }).Wall.Status);
        Assert.Equal("blocked", Planner.Compare(Sample with { Builders = [new(0,true)] }).Save.Status);
        Assert.Equal("late", Planner.Compare(Sample with { HorizonSeconds = 21599 }).Save.Status);
        Assert.Equal("feasible", Planner.Compare(Sample with { HorizonSeconds = 21600 }).Save.Status);
    }

    [Theory]
    [InlineData("{\"schema\":1,\"schema\":1}")]
    [InlineData("{\"schema\":2}")]
    [InlineData("{\"schema\":1,\"balance\":-2}")]
    public void RejectsInvalidInputs(string json) => Assert.ThrowsAny<Exception>(() => Scenario.Parse(json));
}
