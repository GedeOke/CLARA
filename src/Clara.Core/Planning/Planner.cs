namespace Clara.Core.Planning;

public record Schedule(string Status, string Reason, long? Gap = null, DateTimeOffset? StartUtc = null,
    DateTimeOffset? FinishUtc = null, long? FinalBalance = null);
public record Comparison(Schedule Save, Schedule Wall, long? DelaySeconds, string? Winner,
    string Explanation, Comparison? Low = null, Comparison? High = null);

public static class Planner
{
    public const string Revision = "1";

    public static Comparison Compare(Scenario s)
    {
        s.Validate();
        var save = Calculate(s, false);
        var wall = Calculate(s, true);
        long? delay = (wall.FinishUtc - save.FinishUtc)?.Ticks / TimeSpan.TicksPerSecond;
        string? winner = (save.Status, wall.Status) switch
        {
            ("unknown", _) or (_, "unknown") => null,
            ("feasible", "feasible") when delay == 0 && (save.FinalBalance == null || wall.FinalBalance == null) => null,
            ("feasible", "feasible") when delay == 0 && save.FinalBalance == wall.FinalBalance => "tie",
            ("feasible", "feasible") when delay < 0 || (delay == 0 && wall.FinalBalance > save.FinalBalance) => "wall",
            ("feasible", _) => "save",
            (_, "feasible") => "wall",
            _ => null
        };
        var explanation = delay switch
        {
            > 0 => $"Buying the wall delays completion by {TimeSpan.FromSeconds(delay.Value)}. " +
                $"The {wall.Gap} {s.Currency} shortfall must be covered by {save.StartUtc:O} to avoid delay.",
            0 when winner == null => "Same finish time. Supply income to compare completion balances.",
            0 => "Same finish time. Compare balances at completion.",
            _ => $"Save: {save.Reason}. Wall: {wall.Reason}."
        };
        var result = new Comparison(save, wall, delay, winner, explanation);
        if (s.LowIncomePerHour == null) return result;
        var single = s with { LowIncomePerHour = null, HighIncomePerHour = null };
        var low = Compare(single with { IncomePerHour = s.LowIncomePerHour });
        var high = Compare(single with { IncomePerHour = s.HighIncomePerHour });
        return result with { Low = low, High = high,
            Winner = low.Winner == high.Winner && high.Winner == winner ? winner : null };
    }

    private static Schedule Calculate(Scenario s, bool buyWall)
    {
        if (s.Builders == null) return new("unknown", "Provide builders");
        if (s.Balance is not long balance || s.Reserve is not long reserve || s.Capacity is not long capacity)
            return new("unknown", "Confirm balance, capacity and reserve");
        if (buyWall)
        {
            if (s.Wall?.Eligible == false || !s.Builders.Any(b => b.BusySeconds == 0))
                return new("blocked", "Wall needs eligibility and a free builder now");
            if (s.Wall?.Eligible != true || s.Wall.Cost is not long price)
                return new("unknown", "Confirm wall eligibility and price");
            balance -= price;
            if (balance < reserve) return new("blocked", "Wall would breach reserve");
        }
        var builder = s.Builders.Where(b => !b.WallsOnly).Min(b => (long?)b.BusySeconds);
        if (builder == null) return new("blocked", "No builder available for buildings");
        if (s.Target?.Cost is not long cost) return new("unknown", "Provide building cost");
        var required = checked(cost + reserve);
        if (required > capacity) return new("blocked", "Increase capacity", required - capacity);
        var gap = Math.Max(0, required - balance);
        if (gap > 0 && s.IncomePerHour == 0) return new("blocked", "No income", gap);
        if (gap > 0 && s.IncomePerHour == null) return new("unknown", "Provide incomePerHour", gap);
        if (s.Target.PrerequisiteWaitSeconds is not long prerequisite || s.Target.DurationSeconds is not long duration)
            return new("unknown", "Confirm prerequisites and duration", gap);

        // Keep fractional units as currency-seconds until capacity discards overflow.
        var rate = (Int128)s.IncomePerHour.GetValueOrDefault();
        var wait = gap == 0 ? 0 : checked((long)((gap * (Int128)3600 + rate - 1) / rate));
        var start = Math.Max(wait, Math.Max(builder.Value, prerequisite));
        var end = checked(start + duration);
        Int128 Accrue(Int128 units, long seconds) =>
            Int128.Min(capacity * (Int128)3600, units + seconds * rate);
        var after = Accrue(balance * (Int128)3600, start) - cost * (Int128)3600;
        if (after < reserve * (Int128)3600) throw new InvalidOperationException("Reserve violation");
        long? final = s.IncomePerHour == null && end > 0 ? null : (long)(Accrue(after, duration) / 3600);
        var reason = end > s.HorizonSeconds ? "Finish beyond horizon" :
            start == 0 ? "Ready now" : start == wait ? "Income" : start == builder ? "Builder" : "Prerequisite";
        return new(end > s.HorizonSeconds ? "late" : "feasible", reason, gap,
            s.AsOfUtc.AddSeconds(start), s.AsOfUtc.AddSeconds(end), final);
    }
}
