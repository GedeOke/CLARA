using AutoFarmCoc.Core.Config;

namespace AutoFarmCoc.Core.Economy;

public enum EconomyActionKind
{
    None,
    DumpToWall,
    UpgradeSuggestedBuilding,
    PauseStorageFull
}

public readonly record struct EconomyDecision(
    EconomyActionKind Kind,
    ResourceCurrency Currency,
    string Reason);

public static class EconomyPlanner
{
    public static EconomyDecision Decide(VillageResources resources, EconomyConfig config)
    {
        if (resources.Gold <= 0 && resources.Elixir <= 0)
        {
            return new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, "Resources unreadable or zero.");
        }

        if (resources.FreeBuilders <= 0)
        {
            var bothStoragesFull =
                resources.Gold >= config.StorageFullGoldThreshold &&
                resources.Elixir >= config.StorageFullElixirThreshold;

            return bothStoragesFull
                ? new EconomyDecision(EconomyActionKind.PauseStorageFull, ResourceCurrency.None, "All builders busy and storages full.")
                : new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, "No free builders available.");
        }

        if (config.EnableWallDump)
        {
            var goldReadyForWall = resources.Gold >= config.WallDumpGoldThreshold &&
                                   resources.Gold > config.MinimumReserveGold;
            var elixirReadyForWall = resources.Elixir >= config.WallDumpElixirThreshold &&
                                     resources.Elixir > config.MinimumReserveElixir;

            if (goldReadyForWall || elixirReadyForWall)
            {
                var goldSurplus = goldReadyForWall ? resources.Gold - config.MinimumReserveGold : -1;
                var elixirSurplus = elixirReadyForWall ? resources.Elixir - config.MinimumReserveElixir : -1;
                var currency = goldSurplus >= elixirSurplus ? ResourceCurrency.Gold : ResourceCurrency.Elixir;

                return new EconomyDecision(
                    EconomyActionKind.DumpToWall,
                    currency,
                    $"Surplus {currency} above wall dump threshold.");
            }
        }

        if (config.EnableAutoBuildingUpgrade)
        {
            // Keep one builder dedicated to walls whenever wall reservation is enabled.
            var requiredBuilders = config.EnableWallDump && config.ReserveBuilderForWalls ? 2 : 1;
            if (resources.FreeBuilders >= requiredBuilders)
            {
                var goldReady = resources.Gold >= config.BuildingUpgradeMinGold &&
                                resources.Gold > config.MinimumReserveGold;
                var elixirReady = resources.Elixir >= config.BuildingUpgradeMinElixir &&
                                  resources.Elixir > config.MinimumReserveElixir;

                if (goldReady || elixirReady)
                {
                    var currency = resources.Gold >= resources.Elixir && goldReady
                        ? ResourceCurrency.Gold
                        : (elixirReady ? ResourceCurrency.Elixir : ResourceCurrency.Gold);

                    return new EconomyDecision(
                        EconomyActionKind.UpgradeSuggestedBuilding,
                        currency,
                        $"Free builders ({resources.FreeBuilders}) meet reserve requirement ({requiredBuilders}).");
                }
            }
        }

        return new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, "Below spend thresholds.");
    }
}
