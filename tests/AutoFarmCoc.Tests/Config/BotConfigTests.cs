using AutoFarmCoc.Core.Config;

namespace AutoFarmCoc.Tests.Config;

public sealed class BotConfigTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"autofarm-cfg-{Guid.NewGuid():N}");

    public BotConfigTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void LoadOrCreateDefault_CreatesFileWithExpectedDefaults_WhenMissing()
    {
        var path = Path.Combine(_tempDir, "appsettings.json");

        var config = BotConfigLoader.LoadOrCreateDefault(path);

        Assert.True(File.Exists(path));
        Assert.Equal("Clash of Clans", config.WindowTitle);
        Assert.Equal(1280, config.CanonicalWidth);
        Assert.Equal(720, config.CanonicalHeight);
        Assert.True(config.Economy.EnableWallDump);
        Assert.True(config.Economy.ReserveBuilderForWalls);
        Assert.True(config.Economy.WallDumpGoldThreshold > config.Economy.MinimumReserveGold);
        Assert.Equal(CombatStrategy.CollectorRing, config.Combat.Strategy);
    }

    [Fact]
    public void LoadOrCreateDefault_RoundTripsCustomValues()
    {
        var path = Path.Combine(_tempDir, "custom.json");
        var custom = new BotConfig
        {
            WindowTitle = "Clash of Clans - GPG",
            LootFilter = new LootFilterConfig
            {
                MinGold = 750_000,
                MinElixir = 800_000,
                MinDarkElixir = 7_500,
                MinCombinedGoldElixir = 1_600_000,
                Mode = LootFilterMode.GoldAndElixir,
                MaxNextCount = 25
            }
        };

        BotConfigLoader.Save(path, custom);
        var loaded = BotConfigLoader.LoadOrCreateDefault(path);

        Assert.Equal("Clash of Clans - GPG", loaded.WindowTitle);
        Assert.Equal(750_000, loaded.LootFilter.MinGold);
        Assert.Equal(LootFilterMode.GoldAndElixir, loaded.LootFilter.Mode);
        Assert.Equal(25, loaded.LootFilter.MaxNextCount);
    }

    [Fact]
    public void Validate_Throws_WhenSessionRangeOrReserveIsInvalid()
    {
        var invalidSession = new BotConfig
        {
            Session = new SessionConfig { MinActiveMinutes = 80, MaxActiveMinutes = 40 }
        };
        Assert.Throws<ArgumentException>(() => invalidSession.Validate());

        var invalidReserve = new BotConfig
        {
            Economy = new EconomyConfig
            {
                MinimumReserveGold = 5_000_000,
                WallDumpGoldThreshold = 4_000_000
            }
        };
        Assert.Throws<ArgumentException>(() => invalidReserve.Validate());

        var invalidNextCap = new BotConfig
        {
            LootFilter = new LootFilterConfig { MaxNextCount = 0 }
        };
        Assert.Throws<ArgumentException>(() => invalidNextCap.Validate());
    }
}
