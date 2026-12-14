using Clara.Core.Planning;

namespace Clara.Tests.Planning;

public class OutcomeBoundaryTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [Theory]
    [InlineData("wall",0)]
    [InlineData("save",1)]
    public void RejectsImpossibleAndFractionalObservation(string option, int milliseconds)
    {
        var sample = PlannerTests.Sample with { Wall = new(false, 1) };
        var clock = new Clock(sample.AsOfUtc);
        using var db = new VillageStore(":memory:", clock);
        var saved = db.Save(sample);
        clock.Current = clock.Current.AddHours(3);
        var outcome = new Outcome(saved.Id,"demo","building-1",2,option,
            sample.AsOfUtc.AddHours(2).AddMilliseconds(milliseconds));
        Assert.Throws<InvalidDataException>(() => db.Record(outcome));
    }
}
