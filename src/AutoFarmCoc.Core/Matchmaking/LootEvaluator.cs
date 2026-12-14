using AutoFarmCoc.Core.Config;

namespace AutoFarmCoc.Core.Matchmaking;

public readonly record struct EnemyLoot(long Gold, long Elixir, long DarkElixir)
{
    public long CombinedGoldElixir => Gold + Elixir;
}

public enum MatchDecisionKind
{
    Attack,
    NextBase,
    AbortMaxNextReached
}

public readonly record struct MatchDecision(MatchDecisionKind Kind, string Reason);

public static class LootEvaluator
{
    public static MatchDecision Evaluate(EnemyLoot loot, int nextCount, LootFilterConfig filter)
    {
        var meetsCriteria = filter.Mode switch
        {
            LootFilterMode.GoldAndElixir =>
                loot.Gold >= filter.MinGold && loot.Elixir >= filter.MinElixir,
            _ =>
                loot.CombinedGoldElixir >= filter.MinCombinedGoldElixir ||
                (loot.Gold >= filter.MinGold && loot.Elixir >= filter.MinElixir) ||
                (filter.MinDarkElixir > 0 && loot.DarkElixir >= filter.MinDarkElixir)
        };

        if (meetsCriteria)
        {
            return new MatchDecision(
                MatchDecisionKind.Attack,
                $"Target matched (G:{loot.Gold:N0}, E:{loot.Elixir:N0}, DE:{loot.DarkElixir:N0}).");
        }

        if (nextCount >= filter.MaxNextCount)
        {
            return new MatchDecision(
                MatchDecisionKind.AbortMaxNextReached,
                $"Reached MaxNextCount ({filter.MaxNextCount}).");
        }

        return new MatchDecision(
            MatchDecisionKind.NextBase,
            $"Below threshold (G:{loot.Gold:N0}, E:{loot.Elixir:N0}, DE:{loot.DarkElixir:N0}).");
    }
}
