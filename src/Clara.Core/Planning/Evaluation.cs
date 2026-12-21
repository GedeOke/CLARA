using System.Text.Json.Serialization;

namespace Clara.Core.Planning;

public record IncomeWindow(
    [property: JsonRequired] long FromBalance,
    [property: JsonRequired] long ToBalance,
    [property: JsonRequired] long Spent,
    [property: JsonRequired] long Bonuses,
    [property: JsonRequired] long Seconds,
    [property: JsonRequired] bool Capped)
{
    internal long? Rate(long capacity)
    {
        var net = (Int128)ToBalance - FromBalance + Spent - Bonuses;
        if (FromBalance < 0 || ToBalance < 0 || FromBalance > capacity || ToBalance > capacity ||
            Spent < 0 || Bonuses < 0 || Seconds <= 0 || net < 0)
            throw new InvalidDataException("Invalid income interval. Check balances, spending, bonuses and seconds.");
        return Capped || FromBalance == capacity || ToBalance == capacity ? null :
            checked((long)(net * 3600 / Seconds));
    }
}

public record Outcome(string ForecastId, string VillageId, string TargetId, int Level, string Option,
    DateTimeOffset? ActualStartUtc, bool ChangedPlan = false, IncomeWindow? Income = null,
    DateTimeOffset? LastUnfinishedUtc = null, DateTimeOffset? FinishedByUtc = null);

public record Assessment(string Id, string Reason, long? ErrorSeconds, long? SuggestedRate,
    long? SuggestedErrorSeconds, Outcome? Observation);

public record Evaluation(int Scored, double Coverage, double? MedianErrorSeconds, int Paired,
    double? BaselineErrorSeconds, double? SuggestedErrorSeconds, List<Assessment> Rows);

public sealed partial class VillageStore
{
    public void Record(Outcome outcome)
    {
        var f = Explain(outcome.ForecastId);
        var s = f.Inputs;
        if (s.VillageId != outcome.VillageId || s.Target == null || s.Target.Id != outcome.TargetId ||
            s.Target.Level != outcome.Level || outcome.Option is not ("save" or "wall"))
            throw new InvalidDataException("Confirm the forecast, village, target instance, level and option.");
        if (!outcome.ChangedPlan && Selected(f.Result, outcome.Option).Status == "blocked")
            throw new InvalidDataException("Blocked option. Confirm that the plan changed.");
        var times = new[] { outcome.ActualStartUtc, outcome.LastUnfinishedUtc, outcome.FinishedByUtc };
        if (times.All(t => t == null) && !outcome.ChangedPlan ||
            times.OfType<DateTimeOffset>().Any(t => t.Offset != TimeSpan.Zero || t.Ticks % TimeSpan.TicksPerSecond != 0 || t < s.AsOfUtc ||
                t.ToUnixTimeSeconds() < f.SavedAt || t > _clock.GetUtcNow()) ||
            outcome.ActualStartUtc > outcome.FinishedByUtc || outcome.LastUnfinishedUtc >= outcome.FinishedByUtc)
            throw new InvalidDataException("Use observed UTC times after the forecast and no later than now.");
        if (outcome.Income != null)
        {
            if (outcome.ActualStartUtc == null || outcome.Income.Seconds > (outcome.ActualStartUtc - s.AsOfUtc).Value.TotalSeconds)
                throw new InvalidDataException("Income window must end at the observed start and fit within the scenario.");
            outcome.Income.Rate(s.Capacity ?? throw new InvalidDataException("Missing storage capacity."));
        }
        Atomic(() => Append(NewId(), s.VillageId, "outcome", Now, outcome));
    }

    private static double? Median(IEnumerable<long> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null;
        return ((double)sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static Schedule Selected(Comparison comparison, string option) =>
        option == "save" ? comparison.Save : comparison.Wall;

    public Evaluation Evaluate(string village)
    {
        var forecasts = History(village).ToDictionary(f => f.Id);
        var outcomes = Read<Outcome>(village, "outcome").DistinctBy(o => o.ForecastId).ToDictionary(o => o.ForecastId);
        var rows = new List<Assessment>();
        foreach (var f in forecasts.Values)
        {
            outcomes.TryGetValue(f.Id, out var actual);
            string? reason = actual switch
            {
                null => "pending",
                { ChangedPlan: true } => "changed plan",
                { ActualStartUtc: null } => "no confirmed start",
                _ when Selected(f.Result, actual.Option).StartUtc == null => "no forecast start",
                _ => null
            };
            if (reason != null)
            {
                rows.Add(new(f.Id, reason, null, null, null, actual));
                continue;
            }

            var observed = actual!.ActualStartUtc!.Value;
            long? Error(Comparison result) => Selected(result, actual.Option).StartUtc is { } start
                ? (long)Math.Abs((observed - start).TotalSeconds) : null;
            var candidate = PriorRate(f, forecasts);
            var alternative = candidate == null ? null : Error(Planner.Compare(f.Inputs with
            {
                IncomePerHour = candidate, LowIncomePerHour = null, HighIncomePerHour = null
            }));
            rows.Add(new(f.Id, "matched", Error(f.Result), candidate, alternative, actual));
        }

        var scored = rows.Where(r => r.ErrorSeconds.HasValue).ToArray();
        var paired = scored.Where(r => r.SuggestedErrorSeconds.HasValue).ToArray();
        return new(scored.Length, rows.Count == 0 ? 0 : (double)scored.Length / rows.Count,
            Median(scored.Select(r => r.ErrorSeconds!.Value)), paired.Length,
            Median(paired.Select(r => r.ErrorSeconds!.Value)), Median(paired.Select(r => r.SuggestedErrorSeconds!.Value)), rows);
    }

    // Row order prevents same-second submissions and later corrections leaking into earlier comparisons.
    private long? PriorRate(Forecast f, Dictionary<string, Forecast> forecasts)
    {
        using var cmd = Command("""
            SELECT payload FROM entries WHERE kind='outcome' AND village=$v
              AND rowid < (SELECT rowid FROM entries WHERE id=$id)
              AND recorded <= $cutoff ORDER BY rowid DESC
            """, ("$v", f.Inputs.VillageId), ("$id", f.Id),
            ("$cutoff", Math.Min(f.SavedAt, f.Inputs.AsOfUtc.ToUnixTimeSeconds())));
        using var reader = cmd.ExecuteReader();
        var seen = new HashSet<string>();
        var rates = new List<long>();
        while (reader.Read())
        {
            var prior = System.Text.Json.JsonSerializer.Deserialize<Outcome>(reader.GetString(0), Scenario.Json)!;
            if (!seen.Add(prior.ForecastId) || prior.ChangedPlan || prior.Income == null) continue;
            var forecast = forecasts[prior.ForecastId];
            if (Selected(forecast.Result, prior.Option).StartUtc == null) continue;
            var inputs = forecast.Inputs;
            if (inputs.Currency == f.Inputs.Currency && inputs.Capacity is long capacity &&
                prior.Income.Rate(capacity) is long rate) rates.Add(rate);
        }
        return (long?)Median(rates);
    }
}
