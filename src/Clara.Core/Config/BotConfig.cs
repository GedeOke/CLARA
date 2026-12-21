using System.Text.Json;
using System.Text.Json.Serialization;
using Clara.Core.Logging;
using Clara.Core.Primitives;

namespace Clara.Core.Config;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LootFilterMode
{
    Any,
    GoldAndElixir
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CombatStrategy
{
    CollectorRing,
    FourSideSpam
}

public sealed record BotConfig
{
    public string WindowTitle { get; init; } = "Clash of Clans";
    public string PreferredProcessName { get; init; } = "crosvm";
    public int CanonicalWidth { get; init; } = 1280;
    public int CanonicalHeight { get; init; } = 720;
    public string TemplatesDirectory { get; init; } = "assets/templates";
    public string DigitsDirectory { get; init; } = "assets/digits";
    public string LogsDirectory { get; init; } = "logs";
    public double TemplateMatchThreshold { get; init; } = 0.82;
    public int MaxConsecutiveUnknownScreens { get; init; } = 6;
    public LootFilterConfig LootFilter { get; init; } = new();
    public EconomyConfig Economy { get; init; } = new();
    public CombatConfig Combat { get; init; } = new();
    public SessionConfig Session { get; init; } = new();
    public AutoUpdateConfig AutoUpdate { get; init; } = new();
    public RoiLayoutConfig Rois { get; init; } = new();

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(WindowTitle))
        {
            throw new ArgumentException("WindowTitle cannot be empty.", nameof(WindowTitle));
        }

        if (CanonicalWidth <= 0 || CanonicalHeight <= 0)
        {
            throw new ArgumentException("Canonical dimensions must be positive.");
        }

        if (LootFilter.MaxNextCount <= 0)
        {
            throw new ArgumentException("LootFilter.MaxNextCount must be greater than zero.");
        }

        if (Session.MinActiveMinutes <= 0 || Session.MinActiveMinutes > Session.MaxActiveMinutes)
        {
            throw new ArgumentException("Session.MinActiveMinutes must be positive and not exceed MaxActiveMinutes.");
        }

        if (Session.MinBreakMinutes < 0 || Session.MinBreakMinutes > Session.MaxBreakMinutes)
        {
            throw new ArgumentException("Session.MinBreakMinutes cannot exceed MaxBreakMinutes.");
        }

        if (Economy.WallDumpGoldThreshold <= Economy.MinimumReserveGold)
        {
            throw new ArgumentException("Economy.WallDumpGoldThreshold must exceed MinimumReserveGold so matchmaking gold stays protected.");
        }

        if (Economy.WallDumpElixirThreshold <= Economy.MinimumReserveElixir)
        {
            throw new ArgumentException("Economy.WallDumpElixirThreshold must exceed MinimumReserveElixir.");
        }

        if (AutoUpdate.Enabled)
        {
            var parts = AutoUpdate.Repository.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                throw new ArgumentException("AutoUpdate.Repository must follow 'owner/repo' format.");
            }

            if (AutoUpdate.CheckTimeoutSeconds <= 0)
            {
                throw new ArgumentException("AutoUpdate.CheckTimeoutSeconds must be positive.");
            }
        }
    }
}

public sealed record LootFilterConfig
{
    public long MinGold { get; init; } = 600_000;
    public long MinElixir { get; init; } = 600_000;
    public long MinDarkElixir { get; init; } = 5_000;
    public long MinCombinedGoldElixir { get; init; } = 1_300_000;
    public LootFilterMode Mode { get; init; } = LootFilterMode.Any;
    public int MaxNextCount { get; init; } = 40;
}

public sealed record EconomyConfig
{
    public bool EnableWallDump { get; init; } = true;
    public bool RequireBothStoragesFullForWalls { get; init; }
    public bool EnableWallDrainMode { get; init; } = false;
    public bool ReserveBuilderForWalls { get; init; } = true;
    public long WallDumpGoldThreshold { get; init; } = 8_000_000;
    public long WallDumpElixirThreshold { get; init; } = 8_000_000;
    public long WallDrainStopGold { get; init; } = 2_000_000;
    public long WallDrainStopElixir { get; init; } = 2_000_000;
    public int MaxWallsPerDrainSession { get; init; } = 12;
    // Matchmaking Next costs gold per skip; never drain below this floor.
    public long MinimumReserveGold { get; init; } = 1_000_000;
    public long MinimumReserveElixir { get; init; } = 1_000_000;
    public bool EnableAutoBuildingUpgrade { get; init; } = true;
    public long BuildingUpgradeMinGold { get; init; } = 4_000_000;
    public long BuildingUpgradeMinElixir { get; init; } = 4_000_000;
    public long StorageFullGoldThreshold { get; init; } = 11_000_000;
    public long StorageFullElixirThreshold { get; init; } = 11_000_000;
}

public sealed record CombatConfig
{
    public CombatStrategy Strategy { get; init; } = CombatStrategy.CollectorRing;
    public int TroopSlotCount { get; init; } = 2;
    public int DropsPerRound { get; init; } = 24;
    public int MaxDeployWaves { get; init; } = 3;
    public bool DeployHeroes { get; init; } = true;
    public bool TriggerHeroAbilities { get; init; } = true;
    public int PickRewardCardIndex { get; init; } = 1;
    public int EarlyEndBattleIdleSeconds { get; init; } = 10;
    public int MaxBattleDurationSeconds { get; init; } = 150;
    public string AiModelPath { get; init; } = "assets/village.onnx";
    public bool CastSpells { get; init; } = true;
}

public sealed record SessionConfig
{
    public int MinActiveMinutes { get; init; } = 42;
    public int MaxActiveMinutes { get; init; } = 68;
    public int MinBreakMinutes { get; init; } = 15;
    public int MaxBreakMinutes { get; init; } = 28;
}

public sealed record AutoUpdateConfig
{
    public bool Enabled { get; init; } = true;
    public string Repository { get; init; } = "GedeOke/CLARA";
    public int CheckTimeoutSeconds { get; init; } = 5;
}

// Regions of interest normalized to a 1280x720 Google Play Games PC Clash of Clans viewport.
public sealed record RoiLayoutConfig
{
    public Rect2D VillageBuilderCount { get; init; } = new(1174, 585, 50, 22);
    public Rect2D VillageGold { get; init; } = new(1065, 56, 173, 32);
    public Rect2D VillageElixir { get; init; } = new(1065, 99, 173, 32);
    public Rect2D VillageDarkElixir { get; init; } = new(1115, 141, 123, 32);

    public Rect2D EnemyGold { get; init; } = new(122, 110, 140, 26);
    public Rect2D EnemyElixir { get; init; } = new(122, 142, 140, 26);
    public Rect2D EnemyDarkElixir { get; init; } = new(122, 174, 120, 26);

    public Rect2D AttackButton { get; init; } = new(94, 606, 102, 104);
    public Rect2D FindMatchButton { get; init; } = new(118, 486, 230, 70);
    public Rect2D ArmyAttackButton { get; init; } = new(994, 600, 206, 48);
    public Rect2D NextBaseButton { get; init; } = new(1116, 524, 154, 72);
    public Rect2D EndBattleButton { get; init; } = new(92, 558, 116, 40);
    public Rect2D ConfirmSurrenderButton { get; init; } = new(698, 424, 186, 80);
    public Rect2D ReturnHomeButton { get; init; } = new(604, 594, 156, 66);
    public Rect2D BuilderIconButton { get; init; } = new(1168, 608, 102, 102);
    public Rect2D BuilderMenuCloseButton { get; init; } = new(1248, 58, 22, 22);
    public Rect2D UpgradeConfirmButton { get; init; } = new(844, 606, 160, 62);
    public Rect2D UpgradeModalCloseButton { get; init; } = new(1124, 74, 40, 40);
    public Rect2D PickRewardLeftCard { get; init; } = new(345, 280, 140, 200);
    public Rect2D PickRewardMiddleCard { get; init; } = new(610, 280, 140, 200);
    public Rect2D PickRewardRightCard { get; init; } = new(875, 280, 140, 200);
    public Rect2D ArmyBarFirstSlot { get; init; } = new(252, 626, 70, 86);
    public int ArmySlotStepX { get; init; } = 76;
}

public static class BotConfigLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static BotConfig LoadOrCreateDefault(string path)
    {
        if (!File.Exists(path))
        {
            var defaultConfig = new BotConfig();
            defaultConfig.Validate();
            Save(path, defaultConfig);
            ClaraLog.Info("Config", "CreatedDefault", ("path", path), ("windowTitle", defaultConfig.WindowTitle));
            return defaultConfig;
        }

        var json = File.ReadAllText(path);
        var config = JsonSerializer.Deserialize<BotConfig>(json, SerializerOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize BotConfig from '{path}'.");

        config.Validate();
        ClaraLog.Info(
            "Config",
            "Loaded",
            ("path", path),
            ("windowTitle", config.WindowTitle),
            ("lootMode", config.LootFilter.Mode),
            ("minCombined", config.LootFilter.MinCombinedGoldElixir),
            ("wallDump", config.Economy.EnableWallDump),
            ("reserveWallBuilder", config.Economy.ReserveBuilderForWalls),
            ("autoBuildingUpgrade", config.Economy.EnableAutoBuildingUpgrade));
        return config;
    }

    public static void Save(string path, BotConfig config)
    {
        config.Validate();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(config, SerializerOptions);
        File.WriteAllText(path, json);
    }
}
