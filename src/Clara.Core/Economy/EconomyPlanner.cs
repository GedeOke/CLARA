using Clara.Core.Config;

namespace Clara.Core.Economy;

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
    public static ResourceCurrency WallPayment(long gold, long elixir, long price, EconomyConfig config, bool draining, bool bothFull = false)
    {
        if (!config.EnableWallDump || price <= 0) return ResourceCurrency.None;
        if (config.RequireBothStoragesFullForWalls && !bothFull && !(draining && config.EnableWallDrainMode))
            return ResourceCurrency.None;
        var protectDrainReserve = draining || config.EnableWallDrainMode;
        var goldFloor = Math.Max(0, Math.Max(config.MinimumReserveGold, protectDrainReserve ? config.WallDrainStopGold : 0));
        var elixirFloor = Math.Max(0, Math.Max(config.MinimumReserveElixir, protectDrainReserve ? config.WallDrainStopElixir : 0));
        var unlocked = draining || config.RequireBothStoragesFullForWalls;
        var canGold = gold >= price && gold - price >= goldFloor && (unlocked || gold >= config.WallDumpGoldThreshold);
        var canElixir = elixir >= price && elixir - price >= elixirFloor && (unlocked || elixir >= config.WallDumpElixirThreshold);
        if (canGold && (!canElixir || gold - goldFloor >= elixir - elixirFloor)) return ResourceCurrency.Gold;
        return canElixir ? ResourceCurrency.Elixir : ResourceCurrency.None;
    }

    public static EconomyDecision Decide(VillageResources resources, EconomyConfig config, bool wallDrainActive = false)
    {
        if (resources.Gold <= 0 && resources.Elixir <= 0)
        {
            return new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, "Resources unreadable or zero.");
        }

        if (resources.FreeBuilders <= 0)
        {
            var bothStoragesFull = config.RequireBothStoragesFullForWalls ? resources.BothStoragesFull :
                resources.Gold >= config.StorageFullGoldThreshold &&
                resources.Elixir >= config.StorageFullElixirThreshold;

            return bothStoragesFull
                ? new EconomyDecision(EconomyActionKind.PauseStorageFull, ResourceCurrency.None, "All builders busy and storages full.")
                : new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, "No free builders available.");
        }

        var waitingForFullWallStorages = false;
        if (config.EnableWallDump)
        {
            var continuing = wallDrainActive && config.EnableWallDrainMode;
            if (config.RequireBothStoragesFullForWalls && !continuing && !resources.BothStoragesFull)
            {
                waitingForFullWallStorages = true;
            }
            else
            {
                var useFloor = continuing || config.RequireBothStoragesFullForWalls;
                var goldTrigger = useFloor
                    ? Math.Max(config.WallDrainStopGold, config.MinimumReserveGold)
                    : config.WallDumpGoldThreshold;
                var elixirTrigger = useFloor
                    ? Math.Max(config.WallDrainStopElixir, config.MinimumReserveElixir)
                    : config.WallDumpElixirThreshold;

                var goldReadyForWall = resources.Gold >= goldTrigger &&
                                       resources.Gold > config.MinimumReserveGold;
                var elixirReadyForWall = resources.Elixir >= elixirTrigger &&
                                         resources.Elixir > config.MinimumReserveElixir;

                if (goldReadyForWall || elixirReadyForWall)
                {
                    var goldSurplus = goldReadyForWall ? resources.Gold - config.MinimumReserveGold : -1;
                    var elixirSurplus = elixirReadyForWall ? resources.Elixir - config.MinimumReserveElixir : -1;
                    var currency = goldSurplus >= elixirSurplus ? ResourceCurrency.Gold : ResourceCurrency.Elixir;

                    var reason = wallDrainActive && config.EnableWallDrainMode
                        ? $"Draining {currency} into walls until below reserve floor."
                        : config.RequireBothStoragesFullForWalls ? "Gold and Elixir bars full. Checking wall price."
                        : $"Surplus {currency} above wall dump threshold.";

                    return new EconomyDecision(
                        EconomyActionKind.DumpToWall,
                        currency,
                        reason);
                }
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

        return new EconomyDecision(
            EconomyActionKind.None,
            ResourceCurrency.None,
            waitingForFullWallStorages
                ? "Saving for walls until both Gold and Elixir bars are full."
                : "Below spend thresholds.");
    }
}
