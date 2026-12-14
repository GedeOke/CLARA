using AutoFarmCoc.Core.Config;
using AutoFarmCoc.Core.Matchmaking;

namespace AutoFarmCoc.Tests.Matchmaking;

public sealed class LootEvaluatorTests
{
    private static LootFilterConfig DefaultFilter() => new()
    {
        MinGold = 600_000,
        MinElixir = 600_000,
        MinDarkElixir = 5_000,
        MinCombinedGoldElixir = 1_300_000,
        Mode = LootFilterMode.Any,
        MaxNextCount = 30
    };

    [Fact]
    public void Evaluate_AttacksInAnyMode_WhenCombinedOrDarkElixirMeetsThreshold()
    {
        var filter = DefaultFilter();

        var richCombined = LootEvaluator.Evaluate(new EnemyLoot(800_000, 550_000, 1_200), nextCount: 3, filter);
        Assert.Equal(MatchDecisionKind.Attack, richCombined.Kind);

        var richDark = LootEvaluator.Evaluate(new EnemyLoot(200_000, 200_000, 6_200), nextCount: 3, filter);
        Assert.Equal(MatchDecisionKind.Attack, richDark.Kind);

        var poorBase = LootEvaluator.Evaluate(new EnemyLoot(250_000, 300_000, 900), nextCount: 3, filter);
        Assert.Equal(MatchDecisionKind.NextBase, poorBase.Kind);
    }

    [Fact]
    public void Evaluate_RequiresBothGoldAndElixir_InGoldAndElixirMode()
    {
        var filter = DefaultFilter() with { Mode = LootFilterMode.GoldAndElixir };

        var oneSided = LootEvaluator.Evaluate(new EnemyLoot(1_400_000, 200_000, 8_000), nextCount: 1, filter);
        Assert.Equal(MatchDecisionKind.NextBase, oneSided.Kind);

        var balanced = LootEvaluator.Evaluate(new EnemyLoot(650_000, 700_000, 1_000), nextCount: 1, filter);
        Assert.Equal(MatchDecisionKind.Attack, balanced.Kind);
    }

    [Fact]
    public void Evaluate_AbortsSearch_WhenMaxNextCountReached()
    {
        var filter = DefaultFilter() with { MaxNextCount = 15 };

        var aborted = LootEvaluator.Evaluate(new EnemyLoot(100_000, 100_000, 200), nextCount: 15, filter);

        Assert.Equal(MatchDecisionKind.AbortMaxNextReached, aborted.Kind);
    }
}
