using Clara.Core.Config;
using Clara.Core.Drivers;
using Clara.Core.Economy;
using Clara.Core.Humanizer;
using Clara.Core.Logging;
using Clara.Core.Matchmaking;
using Clara.Core.Primitives;
using Clara.Core.Scheduling;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Automation;

public enum EngineStepOutcome
{
    OnScheduledBreak,
    RecoveredFromPopup,
    PausedStorageFull,
    OpeningBuilderMenu,
    CompletedWallDump,
    CompletedBuildingUpgrade,
    ClosedBuilderMenu,
    OpeningAttackMenu,
    StartingMatchmaking,
    ConfirmingArmyAttack,
    WaitingInClouds,
    SkippedEnemyBase,
    AbortedMatchmaking,
    DeployedArmy,
    MonitoringCombat,
    SurrenderedEarlyForEfficiency,
    ReturnedHome,
    UnknownScreenWaiting,
    WatchdogRecoveryTriggered
}

public readonly record struct EngineStepReport(
    EngineStepOutcome Outcome,
    GameScreen DetectedScreen,
    string Detail);

public sealed class AutoFarmEngine
{
    private const int CombatPollIntervalSeconds = 2;
    private const int MaxCloudWaitSteps = 25;

    private readonly BotConfig _config;
    private readonly IDeviceDriver _driver;
    private readonly ScreenDetector _detector;
    private readonly CocDigitReader _digitReader;
    private readonly InputHumanizer _humanizer;
    private readonly SessionScheduler _scheduler;
    private readonly Func<DateTimeOffset> _clock;

    private EconomyDecision _pendingEconomyDecision = new(EconomyActionKind.None, ResourceCurrency.None, string.Empty);
    private EnemyLoot? _activeRaidInitialLoot;
    private long _lastObservedRemainingLoot;
    private int _stalledCombatChecks;
    private DateTimeOffset _combatStartedAt;
    private bool _raidLootCredited;
    private int _currentNextCount;
    private int _consecutiveUnknownScreens;
    private int _consecutiveCloudSteps;
    private int _stepSequence;

    public AutoFarmEngine(
        BotConfig config,
        IDeviceDriver driver,
        ScreenDetector detector,
        CocDigitReader digitReader,
        InputHumanizer humanizer,
        SessionScheduler scheduler,
        Func<DateTimeOffset>? clock = null)
    {
        _config = config;
        _driver = driver;
        _detector = detector;
        _digitReader = digitReader;
        _humanizer = humanizer;
        _scheduler = scheduler;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Stats = new SessionStats { StartedAt = _clock() };
    }

    public SessionStats Stats { get; }

    public SessionStatus GetSessionStatus() => _scheduler.Evaluate(_clock());

    public async Task<EngineStepReport> RunStepAsync(CancellationToken cancellationToken = default)
    {
        var stepId = ++_stepSequence;
        var now = _clock();
        var sessionStatus = _scheduler.Evaluate(now);
        if (sessionStatus.IsOnBreak)
        {
            ClaraLog.Info(
                "AutoFarmEngine",
                "ScheduledBreak",
                ("step", stepId),
                ("remainingMin", sessionStatus.RemainingInPhase.TotalMinutes));
            await _driver.DelayAsync(_humanizer.NextDelayMs(2500, 4500), cancellationToken);
            return new EngineStepReport(
                EngineStepOutcome.OnScheduledBreak,
                GameScreen.Unknown,
                $"Break active for {sessionStatus.RemainingInPhase.TotalMinutes:F1} min.");
        }

        using var frame = _driver.CaptureFrame();
        var detection = _detector.Detect(frame);

        if (detection.Screen != GameScreen.Unknown)
        {
            _consecutiveUnknownScreens = 0;
        }

        if (detection.Screen != GameScreen.CloudSearching)
        {
            _consecutiveCloudSteps = 0;
        }

        var report = detection.Screen switch
        {
            GameScreen.DisconnectPopup or GameScreen.MaintenancePopup or GameScreen.UnderAttackPopup =>
                await HandlePopupAsync(detection, cancellationToken),
            GameScreen.HomeVillage =>
                await HandleHomeVillageAsync(frame, detection, cancellationToken),
            GameScreen.BuilderSuggestionMenu =>
                await HandleBuilderMenuAsync(frame, cancellationToken),
            GameScreen.AttackMenu =>
                await HandleAttackMenuAsync(detection, cancellationToken),
            GameScreen.ArmyConfirmMenu =>
                await HandleArmyConfirmMenuAsync(detection, cancellationToken),
            GameScreen.CloudSearching =>
                await HandleCloudsAsync(detection, cancellationToken),
            GameScreen.EnemyBaseScout =>
                await HandleEnemyScoutAsync(frame, detection, now, cancellationToken),
            GameScreen.ActiveCombat =>
                await HandleActiveCombatAsync(frame, detection, now, cancellationToken),
            GameScreen.BattleEndSummary =>
                await HandleBattleEndSummaryAsync(detection, cancellationToken),
            _ =>
                await HandleUnknownScreenAsync(frame, now, cancellationToken)
        };

        ClaraLog.Info(
            "AutoFarmEngine",
            "StepComplete",
            ("step", stepId),
            ("screen", report.DetectedScreen),
            ("outcome", report.Outcome),
            ("detail", report.Detail));
        return report;
    }

    private async Task<EngineStepReport> HandlePopupAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        await TapInsideAsync(detection.MatchedBounds, ct);
        Stats.PopupsRecovered++;

        var delayMs = detection.Screen == GameScreen.DisconnectPopup
            ? _humanizer.NextDelayMs(1800, 3200)
            : _humanizer.NextDelayMs(8000, 14000);
        await _driver.DelayAsync(delayMs, ct);

        return new EngineStepReport(
            EngineStepOutcome.RecoveredFromPopup,
            detection.Screen,
            $"Dismissed {detection.Screen}.");
    }

    private async Task<EngineStepReport> HandleHomeVillageAsync(
        Mat frame,
        ScreenDetectionResult detection,
        CancellationToken ct)
    {
        _currentNextCount = 0;
        _activeRaidInitialLoot = null;

        await CollectResourceBubblesAsync(frame, ct);

        var resources = ReadVillageResources(frame);
        Stats.LastVillageResources = resources;

        var economyDecision = EconomyPlanner.Decide(resources, _config.Economy);
        ClaraLog.Info(
            "EconomyPlanner",
            "VillageEvaluated",
            ("gold", resources.Gold),
            ("elixir", resources.Elixir),
            ("dark", resources.DarkElixir),
            ("freeBuilders", resources.FreeBuilders),
            ("totalBuilders", resources.TotalBuilders),
            ("decision", economyDecision.Kind),
            ("currency", economyDecision.Currency),
            ("reason", economyDecision.Reason));
        if (economyDecision.Kind == EconomyActionKind.PauseStorageFull)
        {
            Stats.StorageFullPauses++;
            await _driver.DelayAsync(_humanizer.NextDelayMs(5000, 9000), ct);
            return new EngineStepReport(
                EngineStepOutcome.PausedStorageFull,
                GameScreen.HomeVillage,
                economyDecision.Reason);
        }

        if (economyDecision.Kind is EconomyActionKind.DumpToWall or EconomyActionKind.UpgradeSuggestedBuilding)
        {
            _pendingEconomyDecision = economyDecision;
            await TapInsideAsync(_config.Rois.BuilderIconButton, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(550, 950), ct);
            return new EngineStepReport(
                EngineStepOutcome.OpeningBuilderMenu,
                GameScreen.HomeVillage,
                economyDecision.Reason);
        }

        await TapInsideAsync(detection.MatchedBounds, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(500, 850), ct);
        return new EngineStepReport(
            EngineStepOutcome.OpeningAttackMenu,
            GameScreen.HomeVillage,
            "Opening attack menu.");
    }

    private async Task<EngineStepReport> HandleBuilderMenuAsync(Mat frame, CancellationToken ct)
    {
        var decision = _pendingEconomyDecision;
        _pendingEconomyDecision = new EconomyDecision(EconomyActionKind.None, ResourceCurrency.None, string.Empty);

        if (decision.Kind == EconomyActionKind.DumpToWall &&
            _detector.TryFindTemplate(frame, ScreenTemplateNames.WallUpgradeRow, out var wallRow))
        {
            await TapInsideAsync(wallRow.Bounds, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(450, 750), ct);

            // Re-capture after tapping Wall x so the newly opened bottom-bar upgrade buttons are visible.
            using var postWallFrame = _driver.CaptureFrame();
            if (await TryTapCurrencyConfirmAsync(postWallFrame, decision.Currency, ct))
            {
                // Confirm the "Upgrade Wall to Level X?" dialog that opens after tapping the bottom-bar button.
                await _driver.DelayAsync(_humanizer.NextDelayMs(450, 750), ct);
                await TapInsideAsync(_config.Rois.UpgradeConfirmButton, ct);
                Stats.WallsUpgraded++;
                await _driver.DelayAsync(_humanizer.NextDelayMs(450, 800), ct);
                return new EngineStepReport(
                    EngineStepOutcome.CompletedWallDump,
                    GameScreen.BuilderSuggestionMenu,
                    $"Upgraded wall using {decision.Currency}.");
            }

            ClaraLog.Warn(
                "Engine",
                "WallUpgradeButtonNotFound",
                ("currency", decision.Currency));
        }
        else if (decision.Kind == EconomyActionKind.UpgradeSuggestedBuilding)
        {
            if (await TryTapCurrencyConfirmAsync(frame, decision.Currency, ct))
            {
                await _driver.DelayAsync(_humanizer.NextDelayMs(450, 750), ct);
                await TapInsideAsync(_config.Rois.UpgradeConfirmButton, ct);
                Stats.BuildingsUpgraded++;
                await _driver.DelayAsync(_humanizer.NextDelayMs(500, 850), ct);
                return new EngineStepReport(
                    EngineStepOutcome.CompletedBuildingUpgrade,
                    GameScreen.BuilderSuggestionMenu,
                    $"Started building upgrade using {decision.Currency}.");
            }
        }

        // Google Play Games PC does not close the Buildings & Heroes drawer on VK_ESCAPE; tap its red X button.
        await TapInsideAsync(_config.Rois.BuilderMenuCloseButton, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(350, 600), ct);
        return new EngineStepReport(
            EngineStepOutcome.ClosedBuilderMenu,
            GameScreen.BuilderSuggestionMenu,
            "Closed builder menu.");
    }

    private async Task<bool> TryTapCurrencyConfirmAsync(Mat frame, ResourceCurrency currency, CancellationToken ct)
    {
        var preferredTemplate = currency == ResourceCurrency.Elixir
            ? ScreenTemplateNames.UpgradeElixirButton
            : ScreenTemplateNames.UpgradeGoldButton;

        if (_detector.TryFindTemplate(frame, preferredTemplate, out var confirmMatch))
        {
            await TapInsideAsync(confirmMatch.Bounds, ct);
            return true;
        }

        var fallbackTemplate = currency == ResourceCurrency.Elixir
            ? ScreenTemplateNames.UpgradeGoldButton
            : ScreenTemplateNames.UpgradeElixirButton;

        if (_detector.TryFindTemplate(frame, fallbackTemplate, out var fallbackMatch))
        {
            await TapInsideAsync(fallbackMatch.Bounds, ct);
            return true;
        }

        return false;
    }

    private async Task<EngineStepReport> HandleAttackMenuAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        await TapInsideAsync(detection.MatchedBounds, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(900, 1500), ct);
        return new EngineStepReport(
            EngineStepOutcome.StartingMatchmaking,
            GameScreen.AttackMenu,
            "Tapped Find a Match.");
    }

    private async Task<EngineStepReport> HandleArmyConfirmMenuAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        await TapInsideAsync(detection.MatchedBounds, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(1000, 1700), ct);
        return new EngineStepReport(
            EngineStepOutcome.ConfirmingArmyAttack,
            GameScreen.ArmyConfirmMenu,
            "Tapped Attack! on My Army modal.");
    }

    private async Task<EngineStepReport> HandleCloudsAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        _consecutiveCloudSteps++;
        if (_consecutiveCloudSteps >= MaxCloudWaitSteps)
        {
            _consecutiveCloudSteps = 0;
            await TapInsideAsync(detection.MatchedBounds, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(700, 1100), ct);
            return new EngineStepReport(
                EngineStepOutcome.AbortedMatchmaking,
                GameScreen.CloudSearching,
                "Cloud wait exceeded limit; returning home.");
        }

        await _driver.DelayAsync(_humanizer.NextDelayMs(850, 1300), ct);
        return new EngineStepReport(
            EngineStepOutcome.WaitingInClouds,
            GameScreen.CloudSearching,
            $"Searching opponent (step {_consecutiveCloudSteps}).");
    }

    private async Task<EngineStepReport> HandleEnemyScoutAsync(
        Mat frame,
        ScreenDetectionResult detection,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var enemyLoot = ReadEnemyLoot(frame);
        var decision = LootEvaluator.Evaluate(enemyLoot, _currentNextCount, _config.LootFilter);
        ClaraLog.Info(
            "LootEvaluator",
            "ScoutEvaluated",
            ("enemyGold", enemyLoot.Gold),
            ("enemyElixir", enemyLoot.Elixir),
            ("enemyDark", enemyLoot.DarkElixir),
            ("nextCount", _currentNextCount),
            ("decision", decision.Kind),
            ("reason", decision.Reason));

        if (decision.Kind == MatchDecisionKind.NextBase)
        {
            _currentNextCount++;
            Stats.BasesSkipped++;
            await TapInsideAsync(detection.MatchedBounds, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(1150, 2100), ct);
            return new EngineStepReport(
                EngineStepOutcome.SkippedEnemyBase,
                GameScreen.EnemyBaseScout,
                decision.Reason);
        }

        if (decision.Kind == MatchDecisionKind.AbortMaxNextReached)
        {
            _currentNextCount = 0;
            await TapInsideAsync(_config.Rois.EndBattleButton, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(700, 1100), ct);
            return new EngineStepReport(
                EngineStepOutcome.AbortedMatchmaking,
                GameScreen.EnemyBaseScout,
                decision.Reason);
        }

        _currentNextCount = 0;
        _activeRaidInitialLoot = enemyLoot;
        _lastObservedRemainingLoot = enemyLoot.CombinedGoldElixir;
        _stalledCombatChecks = 0;
        _combatStartedAt = now;
        _raidLootCredited = false;

        await DeployFarmingArmyAsync(ct);
        Stats.RaidsStarted++;

        return new EngineStepReport(
            EngineStepOutcome.DeployedArmy,
            GameScreen.EnemyBaseScout,
            decision.Reason);
    }

    private async Task DeployFarmingArmyAsync(CancellationToken ct)
    {
        await _driver.ZoomOutAsync(ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(250, 450), ct);

        var dropPoints = _config.Combat.Strategy == CombatStrategy.FourSideSpam
            ? _humanizer.GenerateFourSideSpamPoints(Math.Max(1, _config.Combat.DropsPerRound / 4))
            : _humanizer.GenerateIsometricRingPoints(_config.Combat.DropsPerRound);

        var slotCount = Math.Max(1, _config.Combat.TroopSlotCount);
        var dropsPerSlot = Math.Max(1, dropPoints.Count / slotCount);

        for (var slotIndex = 0; slotIndex < slotCount; slotIndex++)
        {
            var slotRect = GetArmySlotRect(slotIndex);
            await TapInsideAsync(slotRect, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(110, 220), ct);

            var startIdx = slotIndex * dropsPerSlot;
            var endIdx = slotIndex == slotCount - 1
                ? dropPoints.Count
                : Math.Min(dropPoints.Count, startIdx + dropsPerSlot);

            for (var i = startIdx; i < endIdx; i++)
            {
                await _driver.TapAsync(dropPoints[i], ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(45, 95), ct);
            }
        }

        if (_config.Combat.DeployHeroes && dropPoints.Count > 0)
        {
            // Drop up to 4 hero slots following the troop slots near the top-right collector flank.
            for (var heroOffset = 0; heroOffset < 4; heroOffset++)
            {
                var heroSlot = GetArmySlotRect(slotCount + heroOffset);
                await TapInsideAsync(heroSlot, ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(70, 130), ct);
                await _driver.TapAsync(dropPoints[heroOffset % dropPoints.Count], ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(80, 150), ct);
            }
        }
    }

    private async Task<EngineStepReport> HandleActiveCombatAsync(
        Mat frame,
        ScreenDetectionResult detection,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var remaining = ReadEnemyLoot(frame);
        var remainingCombined = remaining.CombinedGoldElixir;

        if (remainingCombined < _lastObservedRemainingLoot)
        {
            _lastObservedRemainingLoot = remainingCombined;
            _stalledCombatChecks = 0;
        }
        else
        {
            _stalledCombatChecks++;
        }

        var requiredStallChecks = Math.Max(1, _config.Combat.EarlyEndBattleIdleSeconds / CombatPollIntervalSeconds);
        var timedOut = (now - _combatStartedAt).TotalSeconds >= _config.Combat.MaxBattleDurationSeconds;

        if (remainingCombined == 0 || _stalledCombatChecks >= requiredStallChecks || timedOut)
        {
            CreditLootDelta(remaining);
            await TapInsideAsync(detection.MatchedBounds, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(350, 650), ct);
            await TapInsideAsync(_config.Rois.ConfirmSurrenderButton, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(900, 1400), ct);

            return new EngineStepReport(
                EngineStepOutcome.SurrenderedEarlyForEfficiency,
                GameScreen.ActiveCombat,
                $"Ended battle after loot stalled at G:{remaining.Gold:N0} E:{remaining.Elixir:N0}.");
        }

        await _driver.DelayAsync(CombatPollIntervalSeconds * 1000, ct);
        return new EngineStepReport(
            EngineStepOutcome.MonitoringCombat,
            GameScreen.ActiveCombat,
            $"Remaining enemy loot G:{remaining.Gold:N0} E:{remaining.Elixir:N0}.");
    }

    private async Task<EngineStepReport> HandleBattleEndSummaryAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        CreditLootDelta(new EnemyLoot(0, 0, 0));
        await TapInsideAsync(detection.MatchedBounds, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(1000, 1600), ct);

        return new EngineStepReport(
            EngineStepOutcome.ReturnedHome,
            GameScreen.BattleEndSummary,
            "Returned to Home Village.");
    }

    private async Task<EngineStepReport> HandleUnknownScreenAsync(Mat frame, DateTimeOffset now, CancellationToken ct)
    {
        _consecutiveUnknownScreens++;
        if (_consecutiveUnknownScreens < _config.MaxConsecutiveUnknownScreens)
        {
            await _driver.DelayAsync(_humanizer.NextDelayMs(900, 1400), ct);
            return new EngineStepReport(
                EngineStepOutcome.UnknownScreenWaiting,
                GameScreen.Unknown,
                $"Unrecognized screen ({_consecutiveUnknownScreens}/{_config.MaxConsecutiveUnknownScreens}).");
        }

        _consecutiveUnknownScreens = 0;
        Directory.CreateDirectory(_config.LogsDirectory);
        var snapshotPath = Path.Combine(
            _config.LogsDirectory,
            $"stuck_{now:yyyyMMdd_HHmmss_fff}.png");
        Cv2.ImWrite(snapshotPath, frame);

        ClaraLog.Warn(
            "Watchdog",
            "StuckScreenRecovery",
            ("snapshot", snapshotPath),
            ("maxUnknownLimit", _config.MaxConsecutiveUnknownScreens));

        await _driver.SendEscapeAsync(ct);
        Stats.WatchdogRecoveries++;
        await _driver.DelayAsync(_humanizer.NextDelayMs(1200, 2000), ct);

        return new EngineStepReport(
            EngineStepOutcome.WatchdogRecoveryTriggered,
            GameScreen.Unknown,
            $"Saved diagnostic capture '{snapshotPath}' and sent Escape.");
    }

    private async Task CollectResourceBubblesAsync(Mat frame, CancellationToken ct)
    {
        string[] bubbleTemplates =
        [
            ScreenTemplateNames.CollectorGoldBubble,
            ScreenTemplateNames.CollectorElixirBubble,
            ScreenTemplateNames.CollectorDarkBubble
        ];

        foreach (var bubbleTemplate in bubbleTemplates)
        {
            var bubbles = _detector.FindAllTemplates(frame, bubbleTemplate, maxResults: 8);
            foreach (var bubble in bubbles)
            {
                await TapInsideAsync(bubble.Bounds, ct);
                Stats.CollectorsTapped++;
                await _driver.DelayAsync(_humanizer.NextDelayMs(110, 220), ct);
            }
        }
    }

    private VillageResources ReadVillageResources(Mat frame)
    {
        using var goldMat = CropSafe(frame, _config.Rois.VillageGold);
        using var elixirMat = CropSafe(frame, _config.Rois.VillageElixir);
        using var darkMat = CropSafe(frame, _config.Rois.VillageDarkElixir);
        using var builderMat = CropSafe(frame, _config.Rois.VillageBuilderCount);

        var gold = _digitReader.ReadNumber(goldMat);
        var elixir = _digitReader.ReadNumber(elixirMat);
        var dark = _digitReader.ReadNumber(darkMat);
        var builders = _digitReader.ReadBuilderCounter(builderMat);

        return new VillageResources(
            gold,
            elixir,
            dark,
            builders?.FreeBuilders ?? 0,
            builders?.TotalBuilders ?? 5);
    }

    private EnemyLoot ReadEnemyLoot(Mat frame)
    {
        using var goldMat = CropSafe(frame, _config.Rois.EnemyGold);
        using var elixirMat = CropSafe(frame, _config.Rois.EnemyElixir);
        using var darkMat = CropSafe(frame, _config.Rois.EnemyDarkElixir);

        return new EnemyLoot(
            _digitReader.ReadNumber(goldMat),
            _digitReader.ReadNumber(elixirMat),
            _digitReader.ReadNumber(darkMat));
    }

    private void CreditLootDelta(EnemyLoot remaining)
    {
        if (_raidLootCredited)
        {
            return;
        }

        if (_activeRaidInitialLoot is { } initial)
        {
            Stats.TotalGoldLooted += Math.Max(0, initial.Gold - remaining.Gold);
            Stats.TotalElixirLooted += Math.Max(0, initial.Elixir - remaining.Elixir);
            Stats.TotalDarkElixirLooted += Math.Max(0, initial.DarkElixir - remaining.DarkElixir);
        }

        Stats.RaidsCompleted++;
        _raidLootCredited = true;
    }

    private Rect2D GetArmySlotRect(int slotIndex)
    {
        var first = _config.Rois.ArmyBarFirstSlot;
        var x = Math.Clamp(first.X + (slotIndex * _config.Rois.ArmySlotStepX), 0, _config.CanonicalWidth - first.Width);
        return first with { X = x };
    }

    private Task TapInsideAsync(Rect2D bounds, CancellationToken ct) =>
        _driver.TapAsync(_humanizer.JitterInside(bounds), ct);

    private static Mat CropSafe(Mat frame, Rect2D roi)
    {
        var x = Math.Clamp(roi.X, 0, frame.Cols);
        var y = Math.Clamp(roi.Y, 0, frame.Rows);
        var w = Math.Clamp(roi.Width, 0, frame.Cols - x);
        var h = Math.Clamp(roi.Height, 0, frame.Rows - y);
        return w > 0 && h > 0
            ? new Mat(frame, new Rect(x, y, w, h))
            : new Mat();
    }
}
