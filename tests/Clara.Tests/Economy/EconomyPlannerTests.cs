using Clara.Core.Config;
using Clara.Core.Economy;

namespace Clara.Tests.Economy;

public sealed class EconomyPlannerTests
{
    [Theory]
    [InlineData(11000000, 10999999, false, false)]
    [InlineData(10999999, 11000000, false, false)]
    [InlineData(11000000, 11000000, false, true)]
    [InlineData(10500000, 11000000, true, true)]
    public void BothStoragesMustBeFullToStartButNotToContinue(long gold, long elixir, bool draining, bool allowed)
    {
        var config = DefaultConfig() with { RequireBothStoragesFullForWalls = true, EnableWallDrainMode = true, EnableAutoBuildingUpgrade = false };
        bool full = gold == 11000000 && elixir == 11000000;
        var decision = EconomyPlanner.Decide(new VillageResources(gold, elixir, 100, 3, 5, full), config, draining);
        Assert.Equal(allowed ? EconomyActionKind.DumpToWall : EconomyActionKind.None, decision.Kind);
        Assert.Equal(allowed, EconomyPlanner.WallPayment(gold, elixir, 500000, config, draining, full) != ResourceCurrency.None);
    }

    [Fact]
    public void Decide_UpgradesBuildingWhileSavingForFullStorageWalls_WhenAutoUpgradeEnabled()
    {
        var config = DefaultConfig() with { RequireBothStoragesFullForWalls = true, EnableAutoBuildingUpgrade = true };
        var resources = new VillageResources(6_000_000, 5_000_000, 50_000, FreeBuilders: 3, TotalBuilders: 5, BothStoragesFull: false);
        var decision = EconomyPlanner.Decide(resources, config);
        Assert.Equal(EconomyActionKind.UpgradeSuggestedBuilding, decision.Kind);
        Assert.Equal(ResourceCurrency.Gold, decision.Currency);
    }

    private static EconomyConfig DefaultConfig() => new()
    {
        EnableWallDump = true,
        ReserveBuilderForWalls = true,
        WallDumpGoldThreshold = 8_000_000,
        WallDumpElixirThreshold = 8_000_000,
        MinimumReserveGold = 1_000_000,
        MinimumReserveElixir = 1_000_000,
        EnableAutoBuildingUpgrade = true,
        BuildingUpgradeMinGold = 4_000_000,
        BuildingUpgradeMinElixir = 4_000_000,
        StorageFullGoldThreshold = 11_000_000,
        StorageFullElixirThreshold = 11_000_000
    };

    [Fact]
    public void FirstWallRespectsDrainReserveEvenWithFullBars()
    {
        var config = DefaultConfig() with { RequireBothStoragesFullForWalls = true,
            EnableWallDrainMode = true, WallDrainStopElixir = 2000000, WallDrainStopGold = 2000000 };
        Assert.Equal(ResourceCurrency.None, EconomyPlanner.WallPayment(11000000, 11000000, 9500000, config, false, true));
    }

    [Fact]
    public void Decide_DumpsToWallAndBlocksBuildingUpgrade_WhenOnlyReservedWallBuilderIsFree()
    {
        var config = DefaultConfig();
        var resources = new VillageResources(
            Gold: 9_200_000,
            Elixir: 6_000_000,
            DarkElixir: 50_000,
            FreeBuilders: 1,
            TotalBuilders: 5);

        var decision = EconomyPlanner.Decide(resources, config);

        Assert.Equal(EconomyActionKind.DumpToWall, decision.Kind);
        Assert.Equal(ResourceCurrency.Gold, decision.Currency);

        var belowWallThreshold = resources with { Gold = 6_500_000, Elixir = 6_500_000 };
        var noUpgradeWithLastBuilder = EconomyPlanner.Decide(belowWallThreshold, config);
        Assert.Equal(EconomyActionKind.None, noUpgradeWithLastBuilder.Kind);
    }

    [Fact]
    public void Decide_UpgradesBuilding_WhenTwoOrMoreBuildersAreFreeAndResourcesSuffice()
    {
        var config = DefaultConfig();
        var resources = new VillageResources(
            Gold: 5_000_000,
            Elixir: 6_200_000,
            DarkElixir: 40_000,
            FreeBuilders: 2,
            TotalBuilders: 5);

        var decision = EconomyPlanner.Decide(resources, config);

        Assert.Equal(EconomyActionKind.UpgradeSuggestedBuilding, decision.Kind);
        Assert.Equal(ResourceCurrency.Elixir, decision.Currency);
    }

    [Fact]
    public void Decide_PausesFarming_WhenZeroBuildersFreeAndBothStoragesAreFull()
    {
        var config = DefaultConfig();
        var resources = new VillageResources(
            Gold: 11_500_000,
            Elixir: 11_200_000,
            DarkElixir: 120_000,
            FreeBuilders: 0,
            TotalBuilders: 5);

        var decision = EconomyPlanner.Decide(resources, config);

        Assert.Equal(EconomyActionKind.PauseStorageFull, decision.Kind);
    }

    [Fact]
    public void Decide_NeverSpendsWhenResourcesAreZeroOrUnreadable()
    {
        var config = DefaultConfig();
        var misread = new VillageResources(0, 0, 0, FreeBuilders: 3, TotalBuilders: 5);

        var decision = EconomyPlanner.Decide(misread, config);

        Assert.Equal(EconomyActionKind.None, decision.Kind);
    }
}
