using Clara.Core.Planning;

namespace Clara.Tests.Planning;

public class EvaluationTests
{
    private class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [Fact]
    public void UsesOnlyEarlierConfirmedRatesForComparison()
    {
        var scenario = PlannerTests.Sample;
        var clock = new Clock(scenario.AsOfUtc);
        using var db = new VillageStore(":memory:", clock);
        var first = db.Save(scenario);
        var actual = new Outcome(first.Id, "demo", "building-1", 2, "wall", clock.Current.AddHours(2),
            Income: new IncomeWindow(0,1000000,0,0,3600,false));
        Assert.Throws<InvalidDataException>(() => db.Record(actual));
        clock.Current = clock.Current.AddHours(3);
        db.Record(actual);
        var second = db.Save(scenario with { AsOfUtc = clock.Current.AddHours(1) });
        clock.Current = clock.Current.AddHours(4);
        db.Record(actual with { ForecastId = second.Id, ActualStartUtc = clock.Current.AddHours(-1), Income = null });
        var result = db.Evaluate("demo");
        Assert.Equal(2, result.Scored);
        Assert.Equal(7200, result.MedianErrorSeconds);
        Assert.Equal(1, result.Paired);
        Assert.Equal(0, result.SuggestedErrorSeconds);
        Assert.Equal(7200, result.BaselineErrorSeconds);
        Assert.Equal(14400L, db.Explain(first.Id).Result.DelaySeconds);
        Assert.Empty(db.Evaluate("other").Rows);
    }

    [Fact]
    public void RejectsMismatchAndExcludesChangedPlans()
    {
        var scenario = PlannerTests.Sample;
        var clock = new Clock(scenario.AsOfUtc);
        using var db = new VillageStore(":memory:", clock);
        var f = db.Save(scenario);
        var actual = new Outcome(f.Id,"wrong","building-1",2,"save",clock.Current);
        Assert.Throws<InvalidDataException>(() => db.Record(actual));
        db.Record(actual with { VillageId = "demo", ChangedPlan = true });
        Assert.Equal(0, db.Evaluate("demo").Scored);
        Assert.Equal("changed plan", db.Evaluate("demo").Rows.Single().Reason);
    }
}
