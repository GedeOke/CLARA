using Clara.Core.Automation;
using Clara.Core.Intelligence;
using Clara.Core.Config;
using Clara.Core.Drivers;
using Clara.Core.Humanizer;
using Clara.Core.Primitives;
using Clara.Core.Scheduling;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Automation;

public sealed class AutoFarmEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"clara-fsm-{Guid.NewGuid():N}");
    private readonly string _templatesDir;
    private readonly string _logsDir;
    private readonly Dictionary<string, Mat> _markers = new();

    public AutoFarmEngineTests()
    {
        _templatesDir = Path.Combine(_tempDir, "templates");
        _logsDir = Path.Combine(_tempDir, "logs");
        Directory.CreateDirectory(_templatesDir);
        Directory.CreateDirectory(_logsDir);

        string[] names =
        [
            ScreenTemplateNames.AttackButton,
            ScreenTemplateNames.FindMatchButton,
            ScreenTemplateNames.NextBaseButton,
            ScreenTemplateNames.EndBattleButton,
            ScreenTemplateNames.SurrenderButton,
            ScreenTemplateNames.PickRewardBanner,
            ScreenTemplateNames.ReturnHomeButton,
            ScreenTemplateNames.DisconnectPopup,
            ScreenTemplateNames.BuilderMenuHeader,
            ScreenTemplateNames.WallUpgradeRow,
            ScreenTemplateNames.UpgradeGoldButton,
            ScreenTemplateNames.UpgradeElixirButton,
            ScreenTemplateNames.WallTitle, ScreenTemplateNames.WallConfirm, ScreenTemplateNames.WallGold, ScreenTemplateNames.WallElixir,
            "chest_left.png", "chest_right.png", "star_bonus.png", "star_claim.png", "chest_tap.png", "chest_key.png",
            "chest_continue.png", "chest_table.png", "chest_opening.png", "siege_transition.png", "wall_close.png", ScreenTemplateNames.CollectorGoldBubble
        ];

        for (var i = 0; i < names.Length; i++)
        {
            var marker = CreateMarker(i + 1);
            _markers[names[i]] = marker;
            Cv2.ImWrite(Path.Combine(_templatesDir, names[i]), marker);
        }
    }

    public void Dispose()
    {
        foreach (var mat in _markers.Values)
        {
            mat.Dispose();
        }

        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunStepAsync_ExecutesFullCycle_WallDump_SkipLowLoot_DeployRing_AndEarlySurrender()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();

        // 1. Disconnect popup -> engine taps popup to recover.
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.DisconnectPopup, 560, 320)));

        // 2. Home Village with 9.5M Gold and 1/5 builders -> engine opens Builder Menu for Wall Dump.
        fakeDriver.EnqueueFrame(BuildHomeFrame(gold: "9 500 000", elixir: "5 000 000", dark: "40 000", builders: "1/5"));

        QueueWall(fakeDriver, true, "9500000", "5000000", "9495000", "5000000");

        // 4. Back in Home Village with 5.5M Gold and 1/5 builders -> reserved builder stays free, opens Attack Menu.
        fakeDriver.EnqueueFrame(BuildHomeFrame(gold: "5 500 000", elixir: "5 000 000", dark: "40 000", builders: "1/5"));

        // 5. Attack Menu -> engine taps Find a Match.
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.FindMatchButton, 920, 485)));

        // 6. First Enemy Scout has poor loot (180k / 210k / 400) -> engine taps Next.
        fakeDriver.EnqueueFrame(BuildEnemyScoutFrame(gold: "180 000", elixir: "210 000", dark: "400"));

        // 7. Second Enemy Scout is loaded (900k / 850k / 6200) -> engine zooms out & deploys 12 ring drops.
        for (int i = 0; i < 2; i++) fakeDriver.EnqueueFrame(BuildEnemyScoutFrame("900 000", "850 000", "6 200"));

        // 8. Active Combat with collectors drained to 20k/10k and stalled across two checks -> engine surrenders early.
        fakeDriver.EnqueueFrame(BuildActiveCombatFrame(gold: "20 000", elixir: "10 000", dark: "200"));
        fakeDriver.EnqueueFrame(BuildActiveCombatFrame(gold: "20 000", elixir: "10 000", dark: "200"));

        fakeDriver.EnqueueFrame(BuildActiveCombatFrame("20 000", "10 000", "200"));
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(11)),
            new SessionScheduler(config.Session, new Random(11), now),
            () => now);

        Assert.Equal(EngineStepOutcome.RecoveredFromPopup, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.CompletedWallDump, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.StartingMatchmaking, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.SkippedEnemyBase, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.DeployedArmy, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.MonitoringCombat, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.SurrenderedEarlyForEfficiency, (await engine.RunStepAsync()).Outcome);

        var inputs = fakeDriver.Taps.Count;
        Assert.Equal(EngineStepOutcome.MonitoringCombat, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(inputs, fakeDriver.Taps.Count);
        Assert.Equal(1, engine.Stats.PopupsRecovered);
        Assert.Equal(1, engine.Stats.WallsUpgraded);
        Assert.Equal(1, engine.Stats.BasesSkipped);
        Assert.Equal(1, engine.Stats.RaidsStarted);
        Assert.Equal(1, engine.Stats.RaidsCompleted);
        Assert.Equal(1, fakeDriver.ZoomOutCalls);
        Assert.Single(fakeDriver.Taps, config.Rois.ArmyBarFirstSlot.Contains);
        Assert.Equal(880_000, engine.Stats.TotalGoldLooted);
        Assert.Equal(840_000, engine.Stats.TotalElixirLooted);
    }

    [Fact]
    public async Task RunStepAsync_TriggersWatchdogEscapeAndDiagnosticCapture_OnRepeatedUnknownScreens()
    {
        var config = CreateTestConfig() with { MaxConsecutiveUnknownScreens = 2 };
        var fakeDriver = new ScriptedFakeDriver();
        fakeDriver.EnqueueFrame(new Mat(720, 1280, MatType.CV_8UC3, new Scalar(10, 10, 10)));
        fakeDriver.EnqueueFrame(new Mat(720, 1280, MatType.CV_8UC3, new Scalar(10, 10, 10)));

        var now = DateTimeOffset.UtcNow;
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(5)),
            new SessionScheduler(config.Session, new Random(5), now),
            () => now);

        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.WatchdogRecoveryTriggered, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(1, fakeDriver.EscapeCalls);
        Assert.Equal(1, engine.Stats.WatchdogRecoveries);
        Assert.Single(Directory.GetFiles(_logsDir, "stuck_*.png"));
        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, (await engine.RunStepAsync()).Outcome);
        var stopped = await engine.RunStepAsync();
        Assert.True(stopped.StopRun);
        Assert.Equal(1, fakeDriver.EscapeCalls);
    }

    [Fact]
    public async Task RunStepAsync_WallDump_RecapturesFreshFrameAfterTappingWallRow()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();

        // Home Village above the Elixir threshold.
        fakeDriver.EnqueueFrame(BuildHomeFrame(gold: "4 600 000", elixir: "9 500 000", dark: "46 000", builders: "2/5"));

        QueueWall(fakeDriver, false, "4600000", "9500000", "4600000", "9495000");

        var now = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(21)),
            new SessionScheduler(config.Session, new Random(21), now),
            () => now);

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        var wallReport = await engine.RunStepAsync();

        Assert.True(wallReport.Outcome == EngineStepOutcome.CompletedWallDump, wallReport.Detail);
        Assert.Equal(1, engine.Stats.WallsUpgraded);
        Assert.Equal(0, fakeDriver.EscapeCalls);
        Assert.Equal(4, fakeDriver.Taps.Count);

        var confirmTap = fakeDriver.Taps[^1];
        var confirmRoi = config.Rois.UpgradeConfirmButton;
        Assert.InRange(confirmTap.X, confirmRoi.X, confirmRoi.X + confirmRoi.Width);
        Assert.InRange(confirmTap.Y, confirmRoi.Y, confirmRoi.Y + confirmRoi.Height);
    }

    [Fact]
    public async Task RunStepAsync_BuilderMenu_TapsCloseButtonInsteadOfEscape_WhenClosingDrawer()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();

        // Drawer visible with no pending economy decision -> engine should tap red X close button, not SendEscape.
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56)));

        var now = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(31)),
            new SessionScheduler(config.Session, new Random(31), now),
            () => now);

        var report = await engine.RunStepAsync();

        Assert.Equal(EngineStepOutcome.ClosedBuilderMenu, report.Outcome);
        Assert.Equal(0, fakeDriver.EscapeCalls);
        Assert.Single(fakeDriver.Taps);

        var tap = fakeDriver.Taps[0];
        var closeRoi = config.Rois.BuilderMenuCloseButton;
        Assert.InRange(tap.X, closeRoi.X, closeRoi.X + closeRoi.Width);
        Assert.InRange(tap.Y, closeRoi.Y, closeRoi.Y + closeRoi.Height);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RewardRequiresPersistentBannerAndConfirmedDismissal(bool staysOpen)
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.PickRewardBanner, 560, 120)));
        for (int i = 0; i < 2; i++)
            driver.EnqueueFrame(staysOpen
                ? BuildFrame((ScreenTemplateNames.PickRewardBanner, 560, 120))
                : BuildFrame((ScreenTemplateNames.EndBattleButton, 98, 564)));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));
        var result = await engine.RunStepAsync();
        Assert.NotEqual(EngineStepOutcome.RecoveredFromPopup, result.Outcome);
        Assert.Equal(0, engine.Stats.PopupsRecovered);
        Assert.Equal(staysOpen ? 1 : 0, driver.Taps.Count);
    }

    [Fact]
    public async Task RunStepAsync_PickRewardPopup_TakesPriorityOverCombat_AndTapsMiddleCard()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();

        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.PickRewardBanner, 560, 120)));
        // Both PickRewardBanner and EndBattleButton visible (matching real CoC event popup during battle).
        fakeDriver.EnqueueFrame(BuildFrame(
            (ScreenTemplateNames.PickRewardBanner, 560, 120),
            (ScreenTemplateNames.EndBattleButton, 98, 564)));
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.EndBattleButton, 98, 564)));

        var now = new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(41)),
            new SessionScheduler(config.Session, new Random(41), now),
            () => now);

        var report = await engine.RunStepAsync();

        Assert.Equal(GameScreen.PickRewardPopup, report.DetectedScreen);
        Assert.Equal(EngineStepOutcome.RecoveredFromPopup, report.Outcome);
        Assert.Equal(1, engine.Stats.PopupsRecovered);
        Assert.Single(fakeDriver.Taps);

        var tap = fakeDriver.Taps[0];
        var midCard = config.Rois.PickRewardMiddleCard;
        Assert.InRange(tap.X, midCard.X, midCard.X + midCard.Width);
        Assert.InRange(tap.Y, midCard.Y, midCard.Y + midCard.Height);
    }

    [Fact]
    public async Task RunStepAsync_BuilderCooldown_SkipsToAttackAfterNoAffordableBuildingFound()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();

        // 1. HomeVillage with 4.6M Gold and 2/5 builders -> chooses UpgradeSuggestedBuilding.
        fakeDriver.EnqueueFrame(BuildHomeFrame(gold: "4 600 000", elixir: "2 000 000", dark: "40 000", builders: "2/5"));

        // 2. BuilderSuggestionMenu with NO affordable building rows (initial + scrolled frame).
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56)));
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56)));

        // 3. Back on HomeVillage with same resources -> cooldown active, proceeds straight to Attack!
        fakeDriver.EnqueueFrame(BuildHomeFrame(gold: "4 600 000", elixir: "2 000 000", dark: "40 000", builders: "2/5"));

        var now = new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(51)),
            new SessionScheduler(config.Session, new Random(51), now),
            () => now);

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.ClosedBuilderMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
    }

    [Fact]
    public void FindFirstAffordableBuildingRow_SkipsGreenProgressAndRedCost_SelectsWhiteCostRow()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(60, 60, 60));

        // Row 1 (y=130..170): green active-upgrade progress bar on left + white timer on right -> must skip.
        Cv2.Rectangle(frame, new Rect(975, 130, 150, 35), new Scalar(40, 210, 80), -1);
        Cv2.Rectangle(frame, new Rect(1160, 138, 80, 20), new Scalar(250, 250, 250), -1);

        // Row 2 (y=240..280): unaffordable red cost on right -> must skip.
        Cv2.Rectangle(frame, new Rect(1160, 248, 80, 20), new Scalar(80, 80, 245), -1);

        // Row 3 (y=360..400): affordable white cost on right -> must select!
        Cv2.Rectangle(frame, new Rect(1160, 368, 80, 20), new Scalar(250, 250, 250), -1);

        var found = AutoFarmEngine.FindFirstAffordableBuildingRow(frame);

        Assert.NotNull(found);
        Assert.InRange(found.Value.Y, 340, 405);
    }

    [Fact]
    public async Task WallDrainRechecksCurrencyAndResumesAtVisitLimit()
    {
        var config = CreateTestConfig() with
        {
            Economy = new EconomyConfig
            {
                EnableWallDump = true,
                EnableWallDrainMode = true,
                WallDumpGoldThreshold = 8_000_000,
                WallDumpElixirThreshold = 8_000_000,
                MaxWallsPerDrainSession = 2,
                WallDrainStopGold = 2_000_000,
                WallDrainStopElixir = 2_000_000,
                MinimumReserveGold = 1_000_000,
                MinimumReserveElixir = 1_000_000,
                EnableAutoBuildingUpgrade = false
            }
        };
        var fakeDriver = new ScriptedFakeDriver();

        fakeDriver.EnqueueFrame(BuildHomeFrame("9500000", "9500000", "40000", "2/5"));
        QueueWall(fakeDriver, true, "9500000", "9500000", "9495000", "9500000");
        QueueWall(fakeDriver, false, "9495000", "9500000", "9495000", "9495000");
        fakeDriver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56)));
        fakeDriver.EnqueueFrame(BuildHomeFrame("9495000", "9495000", "40000", "2/5"));


        var now = new DateTimeOffset(2026, 12, 14, 17, 0, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(61)),
            new SessionScheduler(config.Session, new Random(61), now),
            () => now);

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.CompletedWallDump, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.CompletedWallDump, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.ClosedBuilderMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(2, engine.Stats.WallsUpgraded);
    }

    [Fact]
    public void IsArmySlotGreyedOut_DetectsDesaturatedEmptyCardVsColoredTroopCard()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(40, 80, 40));
        var activeSlot = new Rect2D(252, 626, 70, 86);
        var greySlot = new Rect2D(328, 626, 70, 86);

        // Active Electro Dragon card: vivid blue.
        Cv2.Rectangle(frame, new Rect(activeSlot.X, activeSlot.Y, activeSlot.Width, activeSlot.Height), new Scalar(230, 120, 40), -1);
        // Exhausted / empty Siege card: greyscale.
        Cv2.Rectangle(frame, new Rect(greySlot.X, greySlot.Y, greySlot.Width, greySlot.Height), new Scalar(95, 97, 96), -1);

        Assert.False(AutoFarmEngine.IsArmySlotGreyedOut(frame, activeSlot));
        Assert.True(AutoFarmEngine.IsArmySlotGreyedOut(frame, greySlot));
    }

    [Fact]
    public void IsButtonCostUnaffordableRed_RejectsRedCostPixelsAndAllowsWhiteCostPixels()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(50, 50, 50));
        var whiteBtn = new Rect2D(675, 588, 72, 44);
        var redBtn = new Rect2D(775, 588, 72, 44);

        Cv2.Rectangle(frame, new Rect(690, 600, 40, 18), new Scalar(250, 250, 250), -1);
        Cv2.Rectangle(frame, new Rect(790, 600, 40, 18), new Scalar(102, 102, 245), -1);

        Assert.False(AutoFarmEngine.IsButtonCostUnaffordableRed(frame, whiteBtn));
        Assert.True(AutoFarmEngine.IsButtonCostUnaffordableRed(frame, redBtn));
    }

    [Fact]
    public async Task RunStepAsync_PreDeployEndBattleDuringClouds_WaitsInsteadOfSurrendering()
    {
        var config = CreateTestConfig();
        var fakeDriver = new ScriptedFakeDriver();
        fakeDriver.EnqueueFrame(BuildActiveCombatFrame(gold: "900 000", elixir: "900 000", dark: "5 000"));

        var now = new DateTimeOffset(2026, 12, 14, 17, 30, 0, TimeSpan.Zero);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var digitReader = new CocDigitReader();
        var engine = new AutoFarmEngine(
            config,
            fakeDriver,
            detector,
            digitReader,
            new InputHumanizer(new Random(71)),
            new SessionScheduler(config.Session, new Random(71), now),
            () => now);

        var report = await engine.RunStepAsync();

        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, report.Outcome);
        Assert.Empty(fakeDriver.Taps);
    }

    [Theory]
    [InlineData(ScreenTemplateNames.AttackButton)]
    [InlineData(ScreenTemplateNames.NextBaseButton)]
    public async Task MissingCountersNeverTriggerAnAction(string marker)
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildFrame((marker, 40, 605)));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        var report = await engine.RunStepAsync();

        Assert.Empty(driver.Taps);
        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, report.Outcome);
        Assert.Equal(0, engine.Stats.BasesSkipped);
    }

    [Theory]
    [InlineData(true, false, "850 000", EngineStepOutcome.OpeningAttackMenu)]
    [InlineData(true, true, "850 000", EngineStepOutcome.OpeningAttackMenu)]
    [InlineData(false, false, "850 000", EngineStepOutcome.DeployedArmy)]
    [InlineData(false, false, "100 000", EngineStepOutcome.AbortedMatchmaking)]
    public async Task PartialCountersRequireEnoughEvidenceAfterRetries(
        bool home, bool upgrades, string elixir, EngineStepOutcome expected)
    {
        var config = CreateTestConfig() with
        {
            LootFilter = new LootFilterConfig { MaxNextCount = 0 },
            Economy = new EconomyConfig { EnableWallDump = false, EnableAutoBuildingUpgrade = upgrades }
        };
        var driver = new ScriptedFakeDriver();
        for (int i = 0; i < 3; i++)
        {
            var frame = home ? BuildHomeFrame("900 000", elixir, "400", "1/5")
                             : BuildEnemyScoutFrame("900 000", elixir, "400");
            var roi = home ? config.Rois.VillageGold : config.Rois.EnemyDarkElixir;
            Cv2.Rectangle(frame, new Rect(roi.X, roi.Y, roi.Width, roi.Height), Scalar.Black, -1);
            driver.EnqueueFrame(frame);
        }
        if (expected == EngineStepOutcome.DeployedArmy)
            driver.EnqueueFrame(BuildEnemyScoutFrame("900 000", elixir, "400"));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        for (int i = 0; i < 2; i++)
            Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, (await engine.RunStepAsync()).Outcome);
        Assert.Empty(driver.Taps);
        Assert.Equal(expected, (await engine.RunStepAsync()).Outcome);
        if (upgrades) Assert.Single(driver.Taps);
    }

    [Fact]
    public async Task PartialScoutCanSkipButCannotExceedNextBudget()
    {
        var config = CreateTestConfig() with { LootFilter = new LootFilterConfig { MaxNextCount = 1 } };
        var driver = new ScriptedFakeDriver();
        for (int i = 0; i < 6; i++)
        {
            var frame = BuildEnemyScoutFrame("250 759", "49 100", "4 335");
            var roi = config.Rois.EnemyGold;
            Cv2.Rectangle(frame, new Rect(roi.X, roi.Y, roi.Width, roi.Height), Scalar.Black, -1);
            driver.EnqueueFrame(frame);
        }
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        foreach (var expected in new[] { EngineStepOutcome.SkippedEnemyBase, EngineStepOutcome.AbortedMatchmaking })
        {
            for (int i = 0; i < 2; i++)
                Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, (await engine.RunStepAsync()).Outcome);
            var report = await engine.RunStepAsync();
            Assert.Equal(expected, report.Outcome);
            Assert.Equal(expected == EngineStepOutcome.AbortedMatchmaking, report.StopRun);
        }
        Assert.Equal(1, engine.Stats.BasesSkipped);
        Assert.Equal(0, engine.Stats.RaidsStarted);
        Assert.Equal(2, driver.Taps.Count);
    }

    [Fact]
    public async Task RepeatedUnreadableScoutAbortsWithoutChargingForAnotherSearch()
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        for (int i = 0; i < 3; i++)
            driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.NextBaseButton, 1100, 520)));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        for (int i = 0; i < 2; i++)
            Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, (await engine.RunStepAsync()).Outcome);
        Assert.Empty(driver.Taps);
        var abort = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.AbortedMatchmaking, abort.Outcome);
        Assert.True(abort.StopRun);
        var tap = Assert.Single(driver.Taps);
        Assert.True(config.Rois.EndBattleButton.Contains(tap));
        Assert.Equal(0, engine.Stats.BasesSkipped);
        Assert.Equal(0, engine.Stats.RaidsStarted);
    }

    [Fact]
    public async Task CombatReadFailureCannotBypassTimeoutOrCreditAllAvailableLoot()
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        for (int i = 0; i < 2; i++) driver.EnqueueFrame(BuildEnemyScoutFrame("900 000", "850 000", "6 200"));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.EndBattleButton, 100, 560)));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.ReturnHomeButton, 565, 608)));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var now = DateTimeOffset.UtcNow;
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17), now), () => now);
        Assert.Equal(EngineStepOutcome.DeployedArmy, (await engine.RunStepAsync()).Outcome);
        now = now.AddSeconds(config.Combat.MaxBattleDurationSeconds + 1);
        Assert.Equal(EngineStepOutcome.SurrenderedEarlyForEfficiency, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.ReturnedHome, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(0, engine.Stats.TotalGoldLooted);
        Assert.Equal(1, engine.Stats.RaidsCompleted);
    }

    [Theory]
    [InlineData(4000000, 3000000, 2000000, "Gold")]
    [InlineData(3999999, 4000000, 2000000, "Elixir")]
    [InlineData(3999999, 3999999, 2000000, "None")]
    [InlineData(18000000, 18000000, 0, "None")]
    public void WallQuoteRespectsReserve(long gold, long elixir, long price, string expected)
    {
        var config = new EconomyConfig { EnableWallDrainMode = true };
        Assert.Equal(expected, Clara.Core.Economy.EconomyPlanner.WallPayment(gold, elixir, price, config, true).ToString());
    }

    [Theory]
    [InlineData("wrong currency")]
    [InlineData("missing currency")]
    [InlineData("other resource changed")]
    [InlineData("wrong price")]
    [InlineData("missing title")]
    [InlineData("unchanged balance")]
    public async Task WallRequiresMatchingDialogAndExactDebit(string failure)
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildHomeFrame("9500000", "9500000", "40000", "1/5"));
        QueueWall(driver, true, "9500000", "9500000", "9495000", "9500000", failure);
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));
        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        var result = await engine.RunStepAsync();
        Assert.True(result.StopRun);
        Assert.Equal(0, engine.Stats.WallsUpgraded);
        Assert.Equal(failure is "unchanged balance" or "other resource changed" ? 1 : 0,
            driver.Taps.Count(p => config.Rois.UpgradeConfirmButton.Contains(p)));
    }

    private void QueueWall(ScriptedFakeDriver driver, bool gold, string g, string e, string afterG, string afterE,
        string failure = "")
    {
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 544)));
        var selected = BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 544),
            (ScreenTemplateNames.UpgradeGoldButton, 610, 560),
            (ScreenTemplateNames.UpgradeElixirButton, 710, 560));
        StampLabel(selected, new Rect2D(1160, 556, 98, 25), "5000");
        StampLabel(selected, new Rect2D(745, 56, 170, 32), g);
        StampLabel(selected, new Rect2D(745, 99, 170, 32), e);
        driver.EnqueueFrame(selected);
        var useGold = failure == "wrong currency" ? !gold : gold;
        var modal = BuildFrame((failure == "missing title" ? ScreenTemplateNames.AttackButton : ScreenTemplateNames.WallTitle, 480, 74),
            (ScreenTemplateNames.WallConfirm, 880, 591), (failure == "missing currency" ? ScreenTemplateNames.AttackButton :
                useGold ? ScreenTemplateNames.WallGold : ScreenTemplateNames.WallElixir, 978, 631));
        StampLabel(modal, new Rect2D(827, 630, 149, 36), failure == "wrong price" ? "6000" : "5000");
        driver.EnqueueFrame(modal);
        var after = BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56));
        StampLabel(after, new Rect2D(745, 56, 170, 32), failure == "unchanged balance" ? g : afterG);
        StampLabel(after, new Rect2D(745, 99, 170, 32), failure == "other resource changed" ? "9495000" : afterE);
        driver.EnqueueFrame(after);
    }

    private Mat DeploymentFrame(string badge, bool boundary)
    {
        var frame = BuildFrame((ScreenTemplateNames.NextBaseButton, 1120, 515));
        var rois = new RoiLayoutConfig();
        foreach (var (resource, roi) in new[] { ("gold", rois.EnemyGold), ("elixir", rois.EnemyElixir), ("dark", rois.EnemyDarkElixir) })
        {
            using var actual = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory,
                $"../../../../../tests/Clara.Tests/Vision/Fixtures/enemy-{resource}.png"));
            using var dest = new Mat(frame, new Rect(roi.X, roi.Y, actual.Width, actual.Height));
            actual.CopyTo(dest);
        }
        var slot = rois.ArmyBarFirstSlot;
        Cv2.Rectangle(frame, new Rect(slot.X, slot.Y, slot.Width, slot.Height), new Scalar(220, 120, 40), -1);
        using var crop = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory,
            $"../../../../../tests/Clara.Tests/Vision/Fixtures/count-{badge}.png"));
        using var target = new Mat(frame, new Rect(slot.X, slot.Y - 8, crop.Width, crop.Height));
        crop.CopyTo(target);
        if (boundary)
        {
            Point[] diamond = [new(680, 40), new(1080, 340), new(680, 640), new(280, 340)];
            Cv2.Polylines(frame, new[] { diamond }, true, new Scalar(38, 69, 173), 1);
        }
        return frame;
    }

    [Theory]
    [InlineData("ten", true, 10)]
    [InlineData("live", true, 10)]
    [InlineData("two", true, 2)]
    [InlineData("empty", true, 0)]
    public async Task DeploymentUsesCardBudgetAndStaysOutsideThinBoundary(string badge, bool boundary, int count)
    {
        var config = CreateTestConfig() with { Combat = new CombatConfig { TroopSlotCount = 1, DeployHeroes = false } };
        var driver = new ScriptedFakeDriver();
        for (var i = 0; i < 5; i++) driver.EnqueueFrame(DeploymentFrame(badge, boundary));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/digits")));
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));
        var step = await engine.RunStepAsync();
        var slot = config.Rois.ArmyBarFirstSlot;
        var drops = driver.Taps.Where(p => !slot.Contains(p) && !config.Rois.EndBattleButton.Contains(p)).ToArray();
        Assert.Equal(count == 0, step.StopRun);
        Assert.Equal(count, drops.Length);
        Assert.Equal(count > 0 ? 1 : 0, driver.Taps.Count(slot.Contains));
        Assert.Equal(count > 0 ? 1 : 0, engine.Stats.RaidsStarted);
        Assert.All(drops, p => Assert.True(Math.Abs(p.X - 680) * 0.75 + Math.Abs(p.Y - 340) > 310));
        Assert.Equal(count, drops.Distinct().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeploymentRetriesOnlyTheRemainingUnitsWithoutReselecting(bool transientBoundary)
    {
        var config = CreateTestConfig() with { Combat = new CombatConfig { TroopSlotCount = 1, DeployHeroes = false } };
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(DeploymentFrame("live", true));
        if (transientBoundary) driver.EnqueueFrame(DeploymentFrame("live", false));
        foreach (var name in new[] { "live", "two", "empty" })
            driver.EnqueueFrame(DeploymentFrame(name, true));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/digits")));
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));
        Assert.Equal(EngineStepOutcome.DeployedArmy, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(13, driver.Taps.Count);
        Assert.Equal(13, driver.Taps.Distinct().Count());
        Assert.Single(driver.Taps, config.Rois.ArmyBarFirstSlot.Contains);
    }

    [Theory]
    [InlineData(30, 16, 14, false, true)]
    [InlineData(30, 16, 15, false, false)]
    [InlineData(30, 16, 14, true, false)]
    [InlineData(30, 16, 30, false, false)]
    [InlineData(30, 16, 13, false, false)]
    [InlineData(16, 16, 0, false, false)]
    [InlineData(30, 16, null, false, false)]
    public void ReusePerimeterOnlyAfterExactDebit(int available, int sent, int? remaining, bool warning, bool expected)
    {
        Assert.Equal(expected, DeploymentVision.CanRepeatPerimeter(available, sent, remaining, warning));
    }

    [Fact]
    public async Task EachTroopCardGetsItsOwnCountAndOneSelection()
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        var first = config.Rois.ArmyBarFirstSlot;
        var second = first with { X = first.X + config.Rois.ArmySlotStepX };
        foreach (var name in new[] { "ten", "ten", "empty", "empty" })
        {
            var frame = DeploymentFrame(name, true);
            using var sample = DeploymentFrame("two", true);
            using var source = new Mat(sample, new Rect(first.X, first.Y - 8, first.Width, first.Height + 8));
            using var target = new Mat(frame, new Rect(second.X + 16, second.Y - 8, second.Width, second.Height + 8));
            source.CopyTo(target);
            driver.EnqueueFrame(frame);
        }
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/digits")));
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));
        Assert.Equal(EngineStepOutcome.DeployedArmy, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(14, driver.Taps.Count);
        Assert.Equal(first.Center, driver.Taps[0]);
        Assert.Equal(second.Center, driver.Taps[11]);
        Assert.Equal(14, driver.Taps.Distinct().Count());
    }

    [Fact]
    public void ClaimRewardRequiresBattleSummaryEvidence()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/templates"));
        using var detector = new ScreenDetector(dir);
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        void Place(string name, int x, int y)
        {
            using var crop = Cv2.ImRead(Path.Combine(dir,$"event_{name}.png"));
            using var area = new Mat(frame,new Rect(x,y,crop.Width,crop.Height));
            crop.CopyTo(area);
        }
        Place("claim",619,609);
        Assert.NotEqual(GameScreen.BattleEndSummary,detector.Detect(frame).Screen);
        Place("spent",620,480);
        Assert.Equal(GameScreen.BattleEndSummary,detector.Detect(frame).Screen);
    }

    [Fact]
    public void HammerChestNeedsIndependentRoomAndActionEvidence()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/templates"));
        using var detector = new ScreenDetector(dir);
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        void Place(string name, int x, int y)
        {
            using var crop = Cv2.ImRead(Path.Combine(dir,$"hammer_{name}.png"));
            using var area = new Mat(frame,new Rect(x,y,crop.Width,crop.Height));
            crop.CopyTo(area);
        }
        Place("pillar",945,152);
        Place("pedestal",470,570);
        Assert.False(detector.HammerReady(frame));
        Place("hit",577,593);
        Assert.True(detector.HammerReady(frame));
        Assert.Equal(GameScreen.RewardChest,detector.Detect(frame).Screen);
        Cv2.Rectangle(frame,new Rect(940,150,60,120),Scalar.Black,-1);
        Assert.False(detector.HammerReady(frame));
        frame.SetTo(Scalar.Black);
        Place("continue",615,619);
        Assert.NotEqual(GameScreen.ChestResult,detector.Detect(frame).Screen);
        Place("result",1087,55);
        var result = detector.Detect(frame);
        Assert.Equal(GameScreen.ChestResult,result.Screen);
        Assert.Equal(new Point2D(687,643),result.MatchedBounds.Center);
    }

    [Fact]
    public void SiegeTransitionIsOneUnitOnlyInTheMatchingSlot()
    {
        var cfg = CreateTestConfig();
        using var detector = new ScreenDetector(_templatesDir, cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var first = cfg.Rois.ArmyBarFirstSlot;
        var second = first with { X = first.X + cfg.Rois.ArmySlotStepX };
        using var frame = BuildFrame(("siege_transition.png", second.X + 17, second.Y + 6));
        Assert.Null(DeploymentVision.ReadCard(frame, first, reader, detector));
        Assert.Equal(1, DeploymentVision.ReadCard(frame, second, reader, detector));
    }

    [Fact]
    public void LongDiagonalMayReachRightFlankOnlyAtItsSecondEndpoint()
    {
        using var frame = DeploymentFrame("ten", false);
        // Four visible segments from a live scout where decorations covered the right corner.
        foreach (var (x, y, endX, endY) in new[]
            { (331, 409, 503, 539), (439, 326, 530, 257), (819, 204, 859, 236), (760, 549, 989, 377) })
            Cv2.Line(frame, new Point(x, y), new Point(endX, endY), new Scalar(39, 130, 155));

        var points = DeploymentVision.OutsideBoundary(frame);
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(p.X < 330 || p.X > 1050));
    }

    [Fact]
    public void OccludedPerimeterKeepsDropsOutsideInnerBuildingLines()
    {
        using var frame = DeploymentFrame("ten", false);
        Point[] inner = [new(680, 130), new(960, 340), new(680, 550), new(400, 340)];
        Cv2.Polylines(frame, new[] { inner }, true, new Scalar(20, 30, 210), 1);
        var points = DeploymentVision.OutsideBoundary(frame);
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(Math.Abs(p.X - 680) + Math.Abs(p.Y - 360) * 1.3 >= 465));
        Assert.False(DeploymentVision.RedWarning(frame));
        for (int x = 440; x < 920; x += 12)
            Cv2.Rectangle(frame, new Rect(x,230,8,12), new Scalar(10,20,240), -1);
        Assert.True(DeploymentVision.RedWarning(frame));
    }

    [Fact]
    public void BoundaryRejectsScatteredRedDecorations()
    {
        using var frame = DeploymentFrame("ten", false);
        foreach (var x in new[] { 260, 350, 425, 815, 1010, 1150 })
            Cv2.Circle(frame, new Point(x, 300), 12, new Scalar(25, 40, 190), -1);
        Assert.Empty(DeploymentVision.OutsideBoundary(frame));
    }

    [Fact]
    public void FaintOuterLineTakesPriorityOverBrightInteriorEdges()
    {
        using var frame = DeploymentFrame("ten", false);
        Point[] inner = [new(680, 130), new(960, 340), new(680, 550), new(400, 340)];
        Point[] outer = [new(680, 10), new(1120, 340), new(680, 670), new(240, 340)];
        Cv2.Polylines(frame, new[] { inner }, true, new Scalar(20, 30, 210), 1);
        Cv2.Polylines(frame, new[] { outer }, true, new Scalar(39, 130, 155), 1);
        var points = DeploymentVision.OutsideBoundary(frame);
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(Math.Abs(p.X - 680) * 0.75 + Math.Abs(p.Y - 340) > 340));
    }

    [Fact]
    public void BrightContinuousRedBoundaryIsStillBlocked()
    {
        using var frame = DeploymentFrame("ten", false);
        Point[] boundary = [new(680, 40), new(1080, 340), new(680, 640), new(280, 340)];
        Cv2.Polylines(frame, new[] { boundary }, true, new Scalar(10, 20, 255), 2);
        var points = DeploymentVision.OutsideBoundary(frame);
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(Math.Abs(p.X - 680) * 0.75 + Math.Abs(p.Y - 340) > 310));
    }

    [Fact]
    public async Task RewardChestWaitsWithoutWatchdogTapsThenResumesAtHome()
    {
        var cfg = CreateTestConfig() with { MaxConsecutiveUnknownScreens = 2 };
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(cfg.Session));
        using var partial = BuildFrame(("chest_left.png", 150, 423));
        Assert.Equal(GameScreen.Unknown, detector.Detect(partial).Screen);
        for (var i = 0; i < 3; i++)
        {
            driver.EnqueueFrame(BuildFrame(("chest_left.png", 150, 423), ("chest_right.png", 1110, 318)));
            var step = await engine.RunStepAsync();
            Assert.Equal(GameScreen.RewardChest, step.DetectedScreen);
            Assert.Equal(EngineStepOutcome.WaitingForRewardChest, step.Outcome);
            Assert.False(step.StopRun);
        }
        Assert.Empty(driver.Taps);
        Assert.Equal(0, driver.EscapeCalls);
        Assert.Equal(0, engine.Stats.WatchdogRecoveries);
        driver.EnqueueFrame(BuildHomeFrame("5000000", "2000000", "20000", "1/5"));
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
    }

    [Fact]
    public async Task StarBonusWaitsForClaimBeforeStartingAnotherRaid()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(cfg.Session));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.ReturnHomeButton, 565, 608)));
        driver.EnqueueFrame(BuildHomeFrame("5000000", "2000000", "20000", "1/5"));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.AttackButton, 100, 600),
            ("star_bonus.png", 500, 165), ("star_claim.png", 650, 552)));
        driver.EnqueueFrame(BuildHomeFrame("5000000", "2000000", "20000", "1/5"));
        Assert.Equal(EngineStepOutcome.ReturnedHome, (await engine.RunStepAsync()).Outcome);
        await engine.RunStepAsync();
        Assert.Single(driver.Taps);
        Assert.Equal(EngineStepOutcome.RecoveredFromPopup, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(new Point2D(678, 570), driver.Taps[1]);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
    }

    [Fact]
    public async Task RewardChestTapsOnlyWithPromptAndStopsWhenStuck()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(cfg.Session));
        for (var i = 0; i < 6; i++)
        {
            driver.EnqueueFrame(BuildFrame(("chest_left.png", 150, 423), ("chest_right.png", 1110, 318),
                ("chest_tap.png", 630, 174), ("chest_key.png", 581, 590)));
            var step = await engine.RunStepAsync();
            Assert.Equal(i == 5, step.StopRun);
            Assert.Equal(Math.Min(i + 1, 5), driver.Taps.Count);
        }
        Assert.All(driver.Taps, p => Assert.Equal(new Point2D(680, 380), p));
    }

    [Fact]
    public async Task ChestResultRequiresTableAndContinue()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(cfg.Session));
        using var partial = BuildFrame(("chest_continue.png", 592, 603));
        Assert.Equal(GameScreen.Unknown, detector.Detect(partial).Screen);
        driver.EnqueueFrame(BuildFrame(("chest_opening.png", 374, 487)));
        Assert.Equal(EngineStepOutcome.WaitingForRewardChest, (await engine.RunStepAsync()).Outcome);
        Assert.Empty(driver.Taps);
        driver.EnqueueFrame(BuildFrame(("chest_continue.png", 592, 603), ("chest_table.png", 397, 430)));
        Assert.Equal(EngineStepOutcome.RecoveredFromPopup, (await engine.RunStepAsync()).Outcome);
        Assert.Equal(new Point2D(620, 621), Assert.Single(driver.Taps));
    }

    [Fact]
    public async Task SpellCastNeedsFreshSelectionAndConfirmedDebit()
    {
        var driver = new ScriptedFakeDriver();
        var target = new Recommendation("Lightning", 600, 360, .9, "test");
        var card = new SpellCard("Lightning", 840, 668, 6);
        var spells = new SpellCaster(driver);
        driver.EnqueueFrame(BuildFrame());
        driver.EnqueueFrame(BuildFrame());
        var readings = new Queue<SpellCard?>([card with { Y = 659, Selected = true }, card with { Count = 5 }]);
        Assert.True(await spells.TryCastAsync(card, target, _ => readings.Dequeue(), default));
        Assert.Equal(new[] { new Point2D(840,668), new Point2D(600,360) }, driver.Taps);
        Assert.False(await spells.TryCastAsync(card, target, _ => card, default));
        Assert.Equal(2, driver.Taps.Count);
    }

    [Fact]
    public async Task SpellCastStopsOnPopupOrUnchangedCount()
    {
        var driver = new ScriptedFakeDriver();
        var spells = new SpellCaster(driver);
        var card = new SpellCard("Freeze", 918, 668, 2);
        var target = new Recommendation("Freeze", 430, 350, .75, "test");
        Assert.False(await spells.TryCastAsync(card, target, _ => null, default));
        Assert.Single(driver.Taps);
        spells.Reset();
        Assert.False(await spells.TryCastAsync(card, target, _ => card with { Y = 659, Selected = true }, default));
        Assert.False(await spells.TryCastAsync(card, target, _ => card, default));
        Assert.Equal(3, driver.Taps.Count);
    }

    [Fact]
    public async Task SpellSelectionMustLiftBeforeTargetTap()
    {
        var driver = new ScriptedFakeDriver();
        var caster = new SpellCaster(driver);
        var card = new SpellCard("Rage", 1002, 665, 1);
        Assert.False(await caster.TryCastAsync(card, new Recommendation("Rage",500,300,.8,"test"),
            _ => card,default));
        Assert.Single(driver.Taps);
    }

    [Fact]
    public async Task SpellFallbackIsShadowOnly()
    {
        var driver = new ScriptedFakeDriver();
        var card = new SpellCard("Rage",1002,665,1);
        var fallback = new Recommendation("Rage",500,300,.3,"fallback");
        Assert.False(await new SpellCaster(driver).TryCastAsync(card,fallback,_ => card,default));
        Assert.Empty(driver.Taps);
    }

    [Fact]
    public void TacticalClassifierPrioritizesDisconnectOverBattle()
    {
        using var detector = new ScreenDetector(_templatesDir,.82);
        using var frame = BuildFrame((ScreenTemplateNames.SurrenderButton,100,560),
            (ScreenTemplateNames.DisconnectPopup,560,320));
        Assert.Equal(GameScreen.DisconnectPopup,TacticalObserver.Classify(frame,detector));
    }

    [Fact]
    public async Task RaidLimitStopsAtHomeAfterRewardsWithoutOpeningAnotherSearch()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        for (int i = 0; i < 2; i++) driver.EnqueueFrame(BuildEnemyScoutFrame("900 000","850 000","6 200"));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.ReturnHomeButton,565,608)));
        for (int i = 0; i < 2; i++) driver.EnqueueFrame(BuildHomeFrame("5000000","2000000","20000","1/5"));
        using var detector = new ScreenDetector(_templatesDir,cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg,driver,detector,reader,new InputHumanizer(new Random(17)),
            new SessionScheduler(cfg.Session),maxRaids:1);
        Assert.Equal(EngineStepOutcome.DeployedArmy,(await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.ReturnedHome,(await engine.RunStepAsync()).Outcome);
        Assert.Equal(EngineStepOutcome.WaitingForVillage,(await engine.RunStepAsync()).Outcome);
        var taps = driver.Taps.Count;
        var last = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.RaidLimitReached,last.Outcome);
        Assert.True(last.StopRun);
        Assert.Equal(taps,driver.Taps.Count);
    }

    [Fact]
    public async Task SpellObscuredAfterMapTapReconcilesOnceWithoutRetapping()
    {
        var driver = new ScriptedFakeDriver();
        var caster = new SpellCaster(driver);
        var card = new SpellCard("Lightning",841,665,6);
        var target = new Recommendation("Lightning",726,502,.84,"ad");
        var checks = new Queue<SpellCard?>([card with { Selected=true },null]);
        Assert.False(await caster.TryCastAsync(card,target,_ => checks.Dequeue(),default));
        Assert.False(caster.Available(card));
        Assert.Empty(caster.Reconcile([]));
        Assert.Empty(caster.Reconcile([card]));
        var lower = card with { Count=5 };
        Assert.Equal(card,Assert.Single(caster.Reconcile([lower])));
        Assert.True(caster.Available(lower));
        Assert.Empty(caster.Reconcile([lower]));
        Assert.Equal(2,driver.Taps.Count);
    }

    [Fact]
    public async Task NeverInferDebitFromSelectionAloneOrAnotherRaid()
    {
        var caster = new SpellCaster(new ScriptedFakeDriver());
        var card = new SpellCard("Freeze",917,665,2);
        var target = new Recommendation("Freeze",470,320,.84,"inferno");
        Assert.False(await caster.TryCastAsync(card,target,_ => null,default));
        Assert.Empty(caster.Reconcile([card with { Count=1 }]));
        caster.Reset();
        var checks = new Queue<SpellCard?>([card with { Selected=true },null]);
        Assert.False(await caster.TryCastAsync(card,target,_ => checks.Dequeue(),default));
        caster.Reset();
        Assert.Empty(caster.Reconcile([card with { Count=1 }]));
    }

    [Theory]
    [InlineData("5000000", "2000000", true)]
    [InlineData("18000000", "18000000", false)]
    public async Task MissingBuilderPreservesBalancesAndSkipsUpgrades(string gold, string elixir, bool canFarm)
    {
        var config = CreateTestConfig() with
        {
            Economy = new EconomyConfig { EnableAutoBuildingUpgrade = true, EnableWallDump = true,
                EnableWallDrainMode = true, WallDumpGoldThreshold = 1000000 }
        };
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader, new InputHumanizer(new Random(17)),
            new SessionScheduler(config.Session));
        for (var i = 0; i < 3; i++)
        {
            var frame = BuildHomeFrame(gold, elixir, "20000", "1/5");
            var area = config.Rois.VillageBuilderCount;
            Cv2.Rectangle(frame,new Rect(area.X,area.Y,area.Width,area.Height),Scalar.Black,-1);
            driver.EnqueueFrame(frame);
            var step = await engine.RunStepAsync();
            Assert.Equal(long.Parse(gold), engine.Stats.LastVillageResources.Gold);
            Assert.Equal(long.Parse(elixir), engine.Stats.LastVillageResources.Elixir);
            Assert.Equal(20000, engine.Stats.LastVillageResources.DarkElixir);
            Assert.Null(engine.Stats.LastVillageResources.FreeBuilders);
            Assert.Contains("Builders: ?", engine.Stats.LastVillageResources.ToString());
            Assert.Equal(i == 2 && canFarm ? EngineStepOutcome.OpeningAttackMenu : EngineStepOutcome.UnknownScreenWaiting,step.Outcome);
            Assert.Equal(i == 2 && !canFarm,step.StopRun);
        }
        Assert.Equal(canFarm ? 1 : 0,driver.Taps.Count);
        Assert.Equal(0,engine.Stats.WallsUpgraded + engine.Stats.BuildingsUpgraded);
    }

    [Fact]
    public async Task CollectorUsesOneTapThenRefreshesBeforeAttacking()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir,cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg,driver,detector,reader,new InputHumanizer(new Random(17)),
            new SessionScheduler(cfg.Session));
        var frame = BuildHomeFrame("500000","200000","20000","1/5");
        foreach (var x in new[] { 340,610 })
        {
            var marker = _markers[ScreenTemplateNames.CollectorGoldBubble];
            using var tile = new Mat(frame,new Rect(x,240,marker.Width,marker.Height));
            marker.CopyTo(tile);
        }
        driver.EnqueueFrame(frame.Clone());
        driver.EnqueueFrame(frame);
        await engine.RunStepAsync();
        Assert.Single(driver.Taps);
        Assert.Equal(1,engine.Stats.CollectorsTapped);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu,(await engine.RunStepAsync()).Outcome);
        Assert.Equal(2,driver.Taps.Count);
    }

    [Fact]
    public async Task UnexpectedWallModalClosesOnlyWithVerifiedCross()
    {
        var cfg = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir,cfg.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(cfg,driver,detector,reader,new InputHumanizer(new Random(17)),
            new SessionScheduler(cfg.Session));
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.AttackButton,108,620),
            (ScreenTemplateNames.WallTitle,480,77),(ScreenTemplateNames.WallConfirm,880,590),
            ("wall_close.png",1116,72)));
        Assert.Equal(EngineStepOutcome.RecoveredFromPopup,(await engine.RunStepAsync()).Outcome);
        Assert.Equal(new Point2D(1144,90),Assert.Single(driver.Taps));
    }

    [Fact]
    public async Task EnemyScoutWithZeroSafePointsSkipsBaseThenStopsAfterThreeConsecutiveFailures()
    {
        var config = CreateTestConfig() with { Combat = new CombatConfig { TroopSlotCount = 1, DeployHeroes = false } };
        var driver = new ScriptedFakeDriver();
        for (var i = 0; i < 15; i++) driver.EnqueueFrame(DeploymentFrame("ten", false));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/digits")));
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        var first = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.SkippedEnemyBase, first.Outcome);
        Assert.False(first.StopRun);
        Assert.Equal(1, engine.Stats.BasesSkipped);

        var second = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.SkippedEnemyBase, second.Outcome);
        Assert.False(second.StopRun);
        Assert.Equal(2, engine.Stats.BasesSkipped);

        var third = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.AbortedMatchmaking, third.Outcome);
        Assert.True(third.StopRun);
        Assert.Equal(0, engine.Stats.RaidsStarted);
    }

    [Fact]
    public async Task HomeVillageWithAllFourCountersUnreadableRoutesToWatchdogRecovery()
    {
        var config = CreateTestConfig() with { MaxConsecutiveUnknownScreens = 3 };
        var driver = new ScriptedFakeDriver();
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session));

        for (var i = 0; i < 3; i++)
            driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.AttackButton, 36, 608)));

        var s1 = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, s1.Outcome);
        Assert.False(s1.StopRun);

        var s2 = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.UnknownScreenWaiting, s2.Outcome);
        Assert.False(s2.StopRun);

        var s3 = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.WatchdogRecoveryTriggered, s3.Outcome);
        Assert.False(s3.StopRun);
        Assert.Equal(1, driver.EscapeCalls);
        Assert.Equal(1, engine.Stats.WatchdogRecoveries);
    }

    [Fact]
    public async Task MissingPaymentButtonClosesDrawerAndResumesWithoutSpending()
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildHomeFrame("9500000", "9500000", "40000", "1/5"));
        driver.EnqueueFrame(BuildFrame(
            (ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 400)));

        var selected = BuildFrame(
            (ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 400),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 612));
        StampLabel(selected, new Rect2D(1160, 412, 98, 25), "5000");
        StampLabel(selected, new Rect2D(745, 56, 170, 32), "9500000");
        StampLabel(selected, new Rect2D(745, 99, 170, 32), "9500000");
        driver.EnqueueFrame(selected);

        driver.EnqueueFrame(BuildHomeFrame("9500000", "9500000", "40000", "1/5"));
        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        var step = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.ClosedBuilderMenu, step.Outcome);
        Assert.False(step.StopRun);
        Assert.Equal(3, driver.Taps.Count);
        Assert.True(config.Rois.BuilderMenuCloseButton.Contains(driver.Taps.Last()));
        Assert.Equal(0, engine.Stats.WallsUpgraded);
        Assert.Equal(EngineStepOutcome.OpeningAttackMenu, (await engine.RunStepAsync()).Outcome);
    }

    [Theory]
    [InlineData(560)]
    [InlineData(619)] // 36px test marker ends at y=655, matching the live 50px button at y=605.
    public async Task UpgradeSelectedWallReadsPriceFromTappedRowIgnoringOutOfBoundsLowerRow(int buttonY)
    {
        var config = CreateTestConfig();
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildHomeFrame("9500000", "9500000", "40000", "1/5"));
        driver.EnqueueFrame(BuildFrame(
            (ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 400)));

        var selected = BuildFrame(
            (ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 400),
            (ScreenTemplateNames.WallUpgradeRow, 1016, 612),
            (ScreenTemplateNames.UpgradeGoldButton, 610, buttonY));
        StampLabel(selected, new Rect2D(1160, 412, 98, 25), "5000");
        StampLabel(selected, new Rect2D(745, 56, 170, 32), "9500000");
        StampLabel(selected, new Rect2D(745, 99, 170, 32), "9500000");
        driver.EnqueueFrame(selected);

        var modal = BuildFrame(
            (ScreenTemplateNames.WallTitle, 480, 74),
            (ScreenTemplateNames.WallConfirm, 880, 591),
            (ScreenTemplateNames.WallGold, 978, 631));
        StampLabel(modal, new Rect2D(827, 630, 149, 36), "5000");
        driver.EnqueueFrame(modal);

        var after = BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56));
        StampLabel(after, new Rect2D(745, 56, 170, 32), "9495000");
        StampLabel(after, new Rect2D(745, 99, 170, 32), "9500000");
        driver.EnqueueFrame(after);

        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        var wallStep = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.CompletedWallDump, wallStep.Outcome);
        Assert.False(wallStep.StopRun);
        Assert.Equal(1, engine.Stats.WallsUpgraded);
    }

    [Fact]
    public async Task TryExecuteBuildingUpgradeSkipsFalsePositiveRowAndFindsNextRow()
    {
        var config = CreateTestConfig() with
        {
            Economy = new EconomyConfig
            {
                EnableWallDump = false,
                EnableAutoBuildingUpgrade = true,
                BuildingUpgradeMinGold = 4_000_000
            }
        };
        var driver = new ScriptedFakeDriver();
        driver.EnqueueFrame(BuildHomeFrame("6000000", "2000000", "20000", "2/5"));

        var drawer = BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56));
        Cv2.Rectangle(drawer, new Rect(1160, 130, 40, 14), Scalar.White, -1);
        Cv2.Rectangle(drawer, new Rect(1160, 320, 40, 14), Scalar.White, -1);
        driver.EnqueueFrame(drawer);

        // First row tap yields no upgrade button; second row tap reveals UpgradeGoldButton.
        driver.EnqueueFrame(BuildFrame((ScreenTemplateNames.BuilderMenuHeader, 1036, 56)));
        driver.EnqueueFrame(BuildFrame(
            (ScreenTemplateNames.BuilderMenuHeader, 1036, 56),
            (ScreenTemplateNames.UpgradeGoldButton, 610, 560)));

        using var detector = new ScreenDetector(_templatesDir, config.TemplateMatchThreshold);
        using var reader = new CocDigitReader();
        var engine = new AutoFarmEngine(config, driver, detector, reader,
            new InputHumanizer(new Random(17)), new SessionScheduler(config.Session, new Random(17)));

        Assert.Equal(EngineStepOutcome.OpeningBuilderMenu, (await engine.RunStepAsync()).Outcome);
        var upgradeStep = await engine.RunStepAsync();
        Assert.Equal(EngineStepOutcome.CompletedBuildingUpgrade, upgradeStep.Outcome);
        Assert.Equal(1, engine.Stats.BuildingsUpgraded);
    }

    private BotConfig CreateTestConfig() => new()
    {
        TemplatesDirectory = _templatesDir,
        LogsDirectory = _logsDir,
        Combat = new CombatConfig
        {
            Strategy = CombatStrategy.CollectorRing,
            TroopSlotCount = 2,
            DropsPerRound = 12,
            DeployHeroes = false,
            EarlyEndBattleIdleSeconds = 2,
            MaxBattleDurationSeconds = 120
        }
    };

    private Mat BuildFrame(params (string MarkerName, int X, int Y)[] stamps)
    {
        var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(42, 92, 46));
        foreach (var (name, x, y) in stamps)
        {
            var patch = _markers[name];
            using var dst = new Mat(frame, new Rect(x, y, patch.Cols, patch.Rows));
            patch.CopyTo(dst);
        }

        return frame;
    }

    private Mat BuildHomeFrame(string gold, string elixir, string dark, string builders)
    {
        var rois = new RoiLayoutConfig();
        var frame = BuildFrame((ScreenTemplateNames.AttackButton, 36, 608));
        StampLabel(frame, rois.VillageGold, gold);
        StampLabel(frame, rois.VillageElixir, elixir);
        StampLabel(frame, rois.VillageDarkElixir, dark);
        StampLabel(frame, rois.VillageBuilderCount, builders);
        return frame;
    }

    private Mat BuildEnemyScoutFrame(string gold, string elixir, string dark)
    {
        var rois = new RoiLayoutConfig();
        var frame = BuildFrame(
            (ScreenTemplateNames.NextBaseButton, 1120, 515),
            (ScreenTemplateNames.EndBattleButton, 35, 530));
        StampLabel(frame, rois.EnemyGold, gold);
        StampLabel(frame, rois.EnemyElixir, elixir);
        StampLabel(frame, rois.EnemyDarkElixir, dark);
        SimulatedDeviceDriver.StampDeployment(frame, rois.ArmyBarFirstSlot);
        return frame;
    }

    private Mat BuildActiveCombatFrame(string gold, string elixir, string dark)
    {
        var rois = new RoiLayoutConfig();
        var frame = BuildFrame((ScreenTemplateNames.EndBattleButton, 35, 530));
        StampLabel(frame, rois.EnemyGold, gold);
        StampLabel(frame, rois.EnemyElixir, elixir);
        StampLabel(frame, rois.EnemyDarkElixir, dark);
        return frame;
    }

    private static void StampLabel(Mat frame, Rect2D roi, string text) =>
        SimulatedDeviceDriver.StampLabel(frame, roi, text);

    private static Mat CreateMarker(int seed)
    {
        var mat = new Mat(36, 56, MatType.CV_8UC3, new Scalar((seed * 37) % 255, (seed * 73) % 255, (seed * 113) % 255));
        Cv2.Rectangle(mat, new Rect(2, 2, 52, 32), new Scalar(245, 245, 245), 2);
        Cv2.Circle(mat, new Point(10 + ((seed * 4) % 34), 18), 7, new Scalar(250, 210, 30), -1);
        Cv2.Line(mat, new Point(4, (seed * 5) % 32), new Point(50, 32 - ((seed * 3) % 28)), new Scalar(20, 240, 180), 2);
        return mat;
    }

    private sealed class ScriptedFakeDriver : IDeviceDriver
    {
        private readonly Queue<Mat> _frames = new();
        public List<Point2D> Taps { get; } = [];
        public int ZoomOutCalls { get; private set; }
        public int EscapeCalls { get; private set; }

        public void EnqueueFrame(Mat frame) => _frames.Enqueue(frame);

        public Mat CaptureFrame()
        {
            if (_frames.Count == 0)
            {
                return new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
            }

            return _frames.Dequeue();
        }

        public Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default)
        {
            Taps.Add(canonicalPoint);
            return Task.CompletedTask;
        }

        public Task SwipeAsync(Point2D fromCanonical, Point2D toCanonical, int durationMs, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ZoomOutAsync(CancellationToken cancellationToken = default)
        {
            ZoomOutCalls++;
            return Task.CompletedTask;
        }

        public Task SendEscapeAsync(CancellationToken cancellationToken = default)
        {
            EscapeCalls++;
            return Task.CompletedTask;
        }

        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
