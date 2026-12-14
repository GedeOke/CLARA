using AutoFarmCoc.Core.Config;
using AutoFarmCoc.Core.Economy;

namespace AutoFarmCoc.Tests.Economy;

public sealed class EconomyPlannerTests
{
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
