using Clara.Core.Config;
using Clara.Core.Intelligence;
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
    WallUpgradeStopped,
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
    WatchdogRecoveryTriggered,
    WaitingForRewardChest,
    WaitingForVillage,
    RaidLimitReached,
    CollectedResource
}

public readonly record struct EngineStepReport(
    EngineStepOutcome Outcome,
    GameScreen DetectedScreen,
    string Detail,
    bool StopRun = false);

public sealed class AutoFarmEngine
{
    private const int CombatPollIntervalSeconds = 2;
    private const int MaxCloudWaitSteps = 25;
    private const int MaxCounterRetries = 3;
    private int _readFailures;
    private GameScreen _failureScreen;
    private EnemyLoot? _lastValidLoot;

    private readonly BotConfig _config;
    private readonly IDeviceDriver _driver;
    private readonly ScreenDetector _detector;
    private readonly CocDigitReader _digitReader;
    private readonly InputHumanizer _humanizer;
    private readonly SessionScheduler _scheduler;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TacticalCombat? _tactical;
    private readonly int _maxRaids;

    private EconomyDecision _pendingEconomyDecision = new(EconomyActionKind.None, ResourceCurrency.None, string.Empty);
    private EnemyLoot? _activeRaidInitialLoot;
    private long _lastObservedRemainingLoot;
    private int _stalledCombatChecks;
    private DateTimeOffset _combatStartedAt;
    private bool _raidLootCredited;
    private bool _skipBuilderUntilNextRaid;
    private bool _wallDrainActive;
    private readonly HomeVision? _home;
    private int _wallsDrainedInVisit;
    private readonly HashSet<string> _collectedThisVisit = [];
    private int _currentNextCount;
    private int _consecutiveDeployFailures;
    private int _consecutiveUnknownScreens;
    private bool _recoveryPending;
    private int _chestChecks;
    private int _chestTaps;
    private bool _awaitVillageRewards;
    private int _consecutiveCloudSteps;
    private int _stepSequence;
    private readonly VillageMemory _memory = new();
    private readonly ReviewQueue? _reviews;
    private bool _goldFull, _elixirFull, _darkFull, _partialRaid, _missingFinalCounters;
    private string? _flank;
    private DateTimeOffset _cycleStart;
    private readonly string? _analytics;

    public AutoFarmEngine(
        BotConfig config,
        IDeviceDriver driver,
        ScreenDetector detector,
        CocDigitReader digitReader,
        InputHumanizer humanizer,
        SessionScheduler scheduler,
        Func<DateTimeOffset>? clock = null,
        TacticalCombat? tactical = null,
        int maxRaids = 0,
        HomeVision? home = null, ReviewQueue? reviews = null, string? analytics = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRaids);
        _maxRaids = maxRaids;
        _home = home;
        _reviews = reviews;
        _analytics = analytics;
        _tactical = tactical;
        _config = config;
        _driver = driver;
        _detector = detector;
        _digitReader = digitReader;
        _humanizer = humanizer;
        _scheduler = scheduler;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Stats = new SessionStats { StartedAt = _clock() };
        _cycleStart = Stats.StartedAt;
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
        _tactical?.Transition(detection.Screen);
        if (detection.Screen == GameScreen.Unknown) _reviews?.Save("unknown", frame);

        if (detection.Screen != GameScreen.Unknown && detection.Screen != GameScreen.HomeVillage)
        {
            _consecutiveUnknownScreens = 0;
        }

        if (detection.Screen != GameScreen.CloudSearching)
        {
            _consecutiveCloudSteps = 0;
        }

        if (detection.Screen != GameScreen.RewardChest && detection.Screen != GameScreen.Unknown)
        {
            _chestChecks = 0;
            _chestTaps = 0;
        }
        if (_awaitVillageRewards && detection.Screen == GameScreen.HomeVillage)
        {
            _awaitVillageRewards = false;
            await _driver.DelayAsync(1600, cancellationToken);
            return new EngineStepReport(EngineStepOutcome.WaitingForVillage, detection.Screen,
                "Waiting for post-battle rewards before opening Attack.");
        }
        var report = detection.Screen switch
        {
            GameScreen.RewardChest => await HandleRewardChestAsync(frame, cancellationToken),
            GameScreen.WallUpgradePopup or GameScreen.ChestResult or GameScreen.StarBonusPopup or GameScreen.DisconnectPopup or GameScreen.MaintenancePopup or GameScreen.UnderAttackPopup =>
                await HandlePopupAsync(detection, cancellationToken),
            GameScreen.PickRewardPopup =>
                await HandlePickRewardPopupAsync(cancellationToken),
            GameScreen.HomeVillage =>
                await HandleHomeVillageAsync(frame, detection, now, cancellationToken),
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

        if (report.Outcome is not (EngineStepOutcome.WatchdogRecoveryTriggered or EngineStepOutcome.UnknownScreenWaiting))
            _recoveryPending = false;

        ClaraLog.Info(
            "AutoFarmEngine",
            "StepComplete",
            ("step", stepId),
            ("screen", report.DetectedScreen),
            ("outcome", report.Outcome),
            ("detail", report.Detail));
        return report;
    }

    private async Task<EngineStepReport> HandleRewardChestAsync(Mat frame, CancellationToken ct)
    {
        var ready = _detector.HammerReady(frame) || _detector.TryFindTemplate(frame, "chest_tap.png", out _, new Rect2D(500, 75, 360, 190)) &&
                    _detector.TryFindTemplate(frame, "chest_key.png", out _, new Rect2D(500, 535, 360, 170));
        if (++_chestChecks >= 15 || (ready && _chestTaps >= 5))
            return new EngineStepReport(EngineStepOutcome.WaitingForRewardChest, GameScreen.RewardChest,
                "Reward chest did not clear. Stopping without further input.", true);
        if (ready)
        {
            _chestTaps++;
            await _driver.TapAsync(new Point2D(680, 380), ct);
        }
        await _driver.DelayAsync(ready ? 1200 : 750, ct);
        return new EngineStepReport(EngineStepOutcome.WaitingForRewardChest, GameScreen.RewardChest,
            ready ? $"Tapped prompted reward chest ({_chestTaps})." : "Waiting for reward chest animation.");
    }

    private async Task<EngineStepReport> HandlePopupAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        if (detection.Screen is GameScreen.StarBonusPopup or GameScreen.ChestResult or GameScreen.WallUpgradePopup)
        {
            await _driver.TapAsync(detection.MatchedBounds.Center, ct);
            _awaitVillageRewards = false;
        }
        else await TapInsideAsync(detection.MatchedBounds, ct);
        Stats.PopupsRecovered++;

        var delayMs = detection.Screen is GameScreen.DisconnectPopup or GameScreen.StarBonusPopup or GameScreen.ChestResult or GameScreen.WallUpgradePopup
            ? _humanizer.NextDelayMs(1800, 3200)
            : _humanizer.NextDelayMs(8000, 14000);
        await _driver.DelayAsync(delayMs, ct);

        return new EngineStepReport(
            EngineStepOutcome.RecoveredFromPopup,
            detection.Screen,
            $"Dismissed {detection.Screen}.");
    }

    private async Task<EngineStepReport> HandlePickRewardPopupAsync(CancellationToken ct)
    {
        // The banner can appear a second before the cards. Recheck before tapping.
        await _driver.DelayAsync(_humanizer.NextDelayMs(1100, 1400), ct);
        using var ready = _driver.CaptureFrame();
        if (_detector.Detect(ready).Screen != GameScreen.PickRewardPopup)
            return new EngineStepReport(EngineStepOutcome.UnknownScreenWaiting,
                GameScreen.PickRewardPopup, "Reward screen changed before selection.");

        var cardRoi = _config.Combat.PickRewardCardIndex switch
        {
            0 => _config.Rois.PickRewardLeftCard,
            2 => _config.Rois.PickRewardRightCard,
            _ => _config.Rois.PickRewardMiddleCard
        };

        await TapInsideAsync(cardRoi, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(850, 1200), ct);
        using var after = _driver.CaptureFrame();
        var next = _detector.Detect(after).Screen;
        if (next is not (GameScreen.ActiveCombat or GameScreen.BattleEndSummary or GameScreen.HomeVillage))
            return new EngineStepReport(EngineStepOutcome.UnknownScreenWaiting,
                GameScreen.PickRewardPopup, "Reward selection not yet confirmed.");

        Stats.PopupsRecovered++;

        return new EngineStepReport(
            EngineStepOutcome.RecoveredFromPopup,
            GameScreen.PickRewardPopup,
            $"Reward popup closed after selecting card index {_config.Combat.PickRewardCardIndex}.");
    }

    private async Task<EngineStepReport> HandleHomeVillageAsync(
        Mat frame,
        ScreenDetectionResult detection,
        DateTimeOffset now,
        CancellationToken ct)
    {
        _currentNextCount = 0;
        _consecutiveDeployFailures = 0;
        _activeRaidInitialLoot = null;
        _pendingEconomyDecision = default;

        var reading = ReadVillageResources(frame, out var attackOnly, out var allMissing);
        if (_maxRaids > 0 && Stats.RaidsCompleted >= _maxRaids)
            return new EngineStepReport(EngineStepOutcome.RaidLimitReached,GameScreen.HomeVillage,
                $"Completed {Stats.RaidsCompleted} raids and returned to the village.",true);

        if (reading is not { } resources)
        {
            if (allMissing)
                return await HandleUnknownScreenAsync(frame, now, ct);

            _consecutiveUnknownScreens = 0;
            if (!attackOnly || !LastCounterAttempt(detection.Screen))
                return await WaitForCountersAsync(detection.Screen, ct);

            _readFailures = 0;
            _wallDrainActive = false;
            var report = await OpenAttackMenuAsync(detection, ct);
            return report with { Detail = "Incomplete village HUD. Skipping upgrades and opening Attack." };
        }

        _consecutiveUnknownScreens = 0;
        _readFailures = 0;
        var objects = _home?.Inspect(frame) ?? [];
        if (_memory.Update(objects))
        {
            _reviews?.Save("layout-change", frame);
            ClaraLog.Info("HomeVision", "LayoutChanged");
        }
        if (await CollectResourceBubbleAsync(frame, objects, ct))
            return new EngineStepReport(EngineStepOutcome.CollectedResource,GameScreen.HomeVillage,
                "Collected resource. Refreshing village before further input.");


        var economyDecision = EconomyPlanner.Decide(resources, _config.Economy, _wallDrainActive);
        if (_config.Economy.EnableWallDrainMode)
        {
            if (!_skipBuilderUntilNextRaid && economyDecision.Kind == EconomyActionKind.DumpToWall)
            {
                _wallDrainActive = true;
            }
            else if (_wallDrainActive)
            {
                _wallDrainActive = false;
                ClaraLog.Info("EconomyPlanner", "WallDrainCompleted", ("gold", resources.Gold), ("elixir", resources.Elixir));
            }
        }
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
            if (_skipBuilderUntilNextRaid)
            {
                ClaraLog.Info(
                    "EconomyPlanner",
                    "BuilderSkippedCooldown",
                    ("decision", economyDecision.Kind),
                    ("reason", "Builder visit finished. Proceeding to attack."));
            }
            else
            {
                _pendingEconomyDecision = economyDecision;
                await TapInsideAsync(_config.Rois.BuilderIconButton, ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(550, 950), ct);
                return new EngineStepReport(
                    EngineStepOutcome.OpeningBuilderMenu,
                    GameScreen.HomeVillage,
                    economyDecision.Reason);
            }
        }

        var opening = await OpenAttackMenuAsync(detection, ct);
        return economyDecision.Kind == EconomyActionKind.None
            ? opening with { Detail = $"{economyDecision.Reason} Opening attack menu." }
            : opening;
    }

    private async Task<EngineStepReport> OpenAttackMenuAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        if (detection.BattleRewardChecked)
            ClaraLog.Info("Combat", "CheckedBattleChest");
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

        if (decision.Kind == EconomyActionKind.DumpToWall)
            return await UpgradeWallAsync(frame, ct);
        if (decision.Kind == EconomyActionKind.UpgradeSuggestedBuilding)
        {
            if (await TryExecuteBuildingUpgradeAsync(frame, decision.Currency, ct))
            {
                _skipBuilderUntilNextRaid = false;
                return new EngineStepReport(
                    EngineStepOutcome.CompletedBuildingUpgrade,
                    GameScreen.BuilderSuggestionMenu,
                    $"Started building upgrade using {decision.Currency}.");
            }

            _skipBuilderUntilNextRaid = true;
        }

        // Google Play Games PC does not close the Buildings & Heroes drawer on VK_ESCAPE; tap its red X button.
        await TapInsideAsync(_config.Rois.BuilderMenuCloseButton, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(350, 600), ct);
        return new EngineStepReport(
            EngineStepOutcome.ClosedBuilderMenu,
            GameScreen.BuilderSuggestionMenu,
            "Closed builder menu.");
    }

    private EngineStepReport StopWall(string reason)
    {
        _skipBuilderUntilNextRaid = true;
        _wallDrainActive = false;
        return new EngineStepReport(EngineStepOutcome.WallUpgradeStopped,
            GameScreen.BuilderSuggestionMenu, reason, true);
    }

    private async Task<EngineStepReport> UpgradeWallAsync(Mat initial, CancellationToken ct)
    {
        var policy = _config.Economy;
        if (!policy.EnableWallDump || _wallsDrainedInVisit >= policy.MaxWallsPerDrainSession)
            return await FinishWallsAsync("Wall limit reached.", ct);

        using var drawer = initial.Clone();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (_detector.Detect(drawer).Screen != GameScreen.BuilderSuggestionMenu)
                return StopWall("Builder menu disappeared.");
            var candidates = _detector.FindAllTemplates(drawer, ScreenTemplateNames.WallUpgradeRow,
                searchRoi: new Rect2D(970, 90, 250, 560)).Where(c => c.Bounds.Y <= 610).ToList();
            var row = candidates.Count > 1
                ? HomeVision.Choose(candidates, _home?.Inspect(drawer) ?? [], "wall_row")
                : candidates.FirstOrDefault();
            if (row.Found)
            {
                await TapInsideAsync(row.Bounds, ct);
                await _driver.DelayAsync(1150, ct);
                return await UpgradeSelectedWallAsync(row.Bounds.Y, ct);
            }
            _reviews?.Save("wall-row-missing", drawer, new Rect2D(970, 90, 250, 560));
            if (attempt == 3) break;
            await _driver.SwipeAsync(new Point2D(1120, 560), new Point2D(1120, 260), 320, ct);
            await _driver.DelayAsync(950, ct);
            using var next = _driver.CaptureFrame();
            next.CopyTo(drawer);
        }
        return await FinishWallsAsync("No wall available.", ct);
    }

    private async Task<EngineStepReport> FinishWallsAsync(string reason, CancellationToken ct)
    {
        _wallDrainActive = false;
        _skipBuilderUntilNextRaid = true;
        await TapInsideAsync(_config.Rois.BuilderMenuCloseButton, ct);
        await _driver.DelayAsync(700, ct);
        return new EngineStepReport(EngineStepOutcome.ClosedBuilderMenu, GameScreen.BuilderSuggestionMenu, reason);
    }

    private long? ReadWallNumber(Mat frame, Rect2D roi)
    {
        using var crop = CropSafe(frame, roi);
        return _digitReader.Inspect(crop).Value;
    }

    private (long? Gold, long? Elixir) WallBalances(Mat frame, long? expectedGold, long? expectedElixir)
    {
        using var gold = CropSafe(frame, new Rect2D(745, 56, 170, 32));
        using var elixir = CropSafe(frame, new Rect2D(745, 99, 170, 32));
        return (_digitReader.ReadWallBalance(gold, expectedGold),
            _digitReader.ReadWallBalance(elixir, expectedElixir));
    }

    private async Task<EngineStepReport> UpgradeSelectedWallAsync(int tappedRowY, CancellationToken ct)
    {
        using var selected = _driver.CaptureFrame();
        if (_detector.Detect(selected).Screen != GameScreen.BuilderSuggestionMenu)
            return StopWall("Missing wall row after selection.");
        var visibleRows = _detector.FindAllTemplates(selected, ScreenTemplateNames.WallUpgradeRow,
            searchRoi: new Rect2D(970, 90, 250, 560)).Where(c => c.Bounds.Y <= 610).ToList();
        var row = visibleRows.OrderBy(c => Math.Abs(c.Bounds.Y - tappedRowY))
            .ThenByDescending(c => c.Confidence).FirstOrDefault();
        if (!row.Found)
            return await FinishWallsAsync("Wall row disappeared before payment.", ct);

        var (g, e) = WallBalances(selected, Stats.LastVillageResources.Gold, Stats.LastVillageResources.Elixir);
        var quote = ReadWallNumber(selected, new Rect2D(1160, row.Bounds.Y + 12, 98, 25));
        if (g is not long gold || e is not long elixir || quote is not long price || price <= 0)
        {
            _reviews?.Save("wall-quote", selected, new Rect2D(1160, row.Bounds.Y + 12, 98, 25));
            return await FinishWallsAsync($"Uncertain wall quote or balance G={g} E={e} price={quote}.", ct);
        }

        var config = _config.Economy;
        bool firstWall = _wallsDrainedInVisit == 0;
        bool full = false;
        if (config.RequireBothStoragesFullForWalls && firstWall)
        {
            using var goldBar = CropSafe(selected, new Rect2D(745, 56, 170, 32));
            using var elixirBar = CropSafe(selected, new Rect2D(745, 99, 170, 32));
            full = gold == Stats.LastVillageResources.Gold && elixir == Stats.LastVillageResources.Elixir &&
                StorageBars.BothFull(goldBar, elixirBar, gold, elixir);
            if (!full) return await FinishWallsAsync("Full storage balances could not be confirmed.", ct);
        }
        var currency = EconomyPlanner.WallPayment(gold, elixir, price, config,
            _wallDrainActive && !firstWall, full);
        if (currency == ResourceCurrency.None)
            return await FinishWallsAsync("Wall price would breach reserves.", ct);

        var payGold = currency == ResourceCurrency.Gold;
        var button = payGold ? ScreenTemplateNames.UpgradeGoldButton : ScreenTemplateNames.UpgradeElixirButton;
        // The two-row action bar places the 50px payment template at y=605.
        var bar = new Rect2D(300, 530, 640, 150);
        // The hammer handle is red even on affordable walls. Inspect only the price line.
        var buttonMatches = _detector.FindAllTemplates(selected, button, searchRoi: bar);
        var match = buttonMatches.Count > 1
            ? HomeVision.Choose(buttonMatches, _home?.Inspect(selected) ?? [], "upgrade")
            : buttonMatches.FirstOrDefault();
        if (!match.Found ||
            IsButtonCostUnaffordableRed(selected, new Rect2D(match.Bounds.X - 46, match.Bounds.Y + 2, 59, 13)))
        {
            _reviews?.Save("wall-payment-unavailable", selected, bar);
            return await FinishWallsAsync($"Missing or unaffordable {currency} button. No payment sent.", ct);
        }

        await TapInsideAsync(match.Bounds, ct);
        await _driver.DelayAsync(900, ct);
        using var modal = _driver.CaptureFrame();
        var cost = new Rect2D(827, 630, 149, 36);
        var icon = payGold ? ScreenTemplateNames.WallGold : ScreenTemplateNames.WallElixir;
        bool Matches(string name, Rect2D area) =>
            _detector.TryFindTemplate(modal, name, out var hit, area) && hit.Confidence >= 0.93;
        if (!Matches(ScreenTemplateNames.WallTitle, new Rect2D(350, 68, 420, 47)) ||
            !Matches(ScreenTemplateNames.WallConfirm, new Rect2D(870, 588, 110, 41)) ||
            !Matches(icon, new Rect2D(975, 627, 64, 48)) ||
            IsButtonCostUnaffordableRed(modal, cost) || ReadWallNumber(modal, cost) != price)
        {
            _reviews?.Save("wall-confirmation", modal, cost);
            return StopWall($"Wall confirmation does not match {price} {currency}. No payment sent.");
        }

        await TapInsideAsync(new Rect2D(883, 606, 80, 48), ct);
        var expectedGold = gold - (payGold ? price : 0);
        var expectedElixir = elixir - (payGold ? 0 : price);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            await _driver.DelayAsync(attempt == 0 ? 1800 : 750, ct);
            using var after = _driver.CaptureFrame();
            var screen = _detector.Detect(after).Screen;
            if (screen != GameScreen.BuilderSuggestionMenu) continue;
            var balance = WallBalances(after, expectedGold, expectedElixir);
            if (balance.Gold != expectedGold || balance.Elixir != expectedElixir)
            {
                if (attempt == 2) _reviews?.Save("wall-debit", modal, cost, after);
                continue;
            }

            Stats.WallsUpgraded++;
            Stats.LastVillageResources = Stats.LastVillageResources with { Gold = expectedGold, Elixir = expectedElixir };
            _wallsDrainedInVisit++;
            _wallDrainActive = config.EnableWallDrainMode && _wallsDrainedInVisit < config.MaxWallsPerDrainSession;
            _skipBuilderUntilNextRaid = !_wallDrainActive;
            if (_wallDrainActive)
                _pendingEconomyDecision = new EconomyDecision(EconomyActionKind.DumpToWall, currency, "Recheck wall price.");
            return new EngineStepReport(EngineStepOutcome.CompletedWallDump, screen,
                $"Verified wall #{_wallsDrainedInVisit}: {price} {currency}. G={expectedGold} E={expectedElixir}.");
        }
        return StopWall($"Cannot verify debit of {price} {currency}. Stopping without another payment.");
    }

    private async Task<bool> TryExecuteBuildingUpgradeAsync(Mat initialFrame, ResourceCurrency currency, CancellationToken ct)
    {
        // Fast path for synthetic frames where upgrade button is already directly visible.
        if (await TryTapCurrencyConfirmAsync(initialFrame, currency, ct))
        {
            await _driver.DelayAsync(_humanizer.NextDelayMs(450, 750), ct);
            await TapInsideAsync(_config.Rois.UpgradeConfirmButton, ct);
            Stats.BuildingsUpgraded++;
            await _driver.DelayAsync(_humanizer.NextDelayMs(500, 850), ct);
            return true;
        }

        Mat? scrolledFrame = null;
        try
        {
            var currentFrame = initialFrame;
            for (var scrollAttempt = 0; scrollAttempt < 2; scrollAttempt++)
            {
                Rect2D? wallBounds = _detector.TryFindTemplate(currentFrame, ScreenTemplateNames.WallUpgradeRow, out var wallMatch)
                    ? wallMatch.Bounds
                    : null;

                var minY = 115;
                for (var rowAttempt = 0; rowAttempt < 3; rowAttempt++)
                {
                    var affordableRow = FindFirstAffordableBuildingRow(currentFrame, wallBounds, minY);
                    if (affordableRow is not { } targetRow) break;

                    await TapInsideAsync(targetRow, ct);
                    await _driver.DelayAsync(_humanizer.NextDelayMs(650, 950), ct);

                    using var postRowFrame = _driver.CaptureFrame();
                    if (await TryTapCurrencyConfirmAsync(postRowFrame, currency, ct))
                    {
                        await _driver.DelayAsync(_humanizer.NextDelayMs(450, 750), ct);
                        await TapInsideAsync(_config.Rois.UpgradeConfirmButton, ct);
                        Stats.BuildingsUpgraded++;
                        await _driver.DelayAsync(_humanizer.NextDelayMs(500, 850), ct);
                        return true;
                    }

                    ClaraLog.Warn("Engine", "BuildingUpgradeButtonNotFound", ("currency", currency), ("rowY", targetRow.Y));
                    minY = targetRow.Bottom + 4;
                }

                if (scrollAttempt == 0)
                {
                    await _driver.SwipeAsync(new Point2D(1120, 560), new Point2D(1120, 260), 320, ct);
                    await _driver.DelayAsync(_humanizer.NextDelayMs(350, 550), ct);
                    scrolledFrame?.Dispose();
                    scrolledFrame = _driver.CaptureFrame();
                    currentFrame = scrolledFrame;
                }
            }

            ClaraLog.Info("Engine", "NoAffordableBuildingRowInDrawer", ("currency", currency));
            return false;
        }
        finally
        {
            scrolledFrame?.Dispose();
        }
    }

    // Scans Suggested/Other upgrade cards in the Buildings & Heroes drawer for the first affordable (white-cost) non-wall row.
    public static Rect2D? FindFirstAffordableBuildingRow(Mat frame, Rect2D? excludeWallRow = null, int startY = 115)
    {
        if (frame.Empty() || frame.Cols < 1265 || frame.Rows < 640)
        {
            return null;
        }

        const int rowStep = 28;
        const int bandHeight = 44;

        for (var y = Math.Max(115, startY); y <= 600; y += rowStep)
        {
            var bandCenterY = y + (bandHeight / 2);
            if (excludeWallRow is { } wall &&
                bandCenterY >= wall.Y - 18 &&
                bandCenterY <= wall.Bottom + 18)
            {
                continue;
            }

            // Skip green active-upgrade progress bars at the top of the drawer.
            var greenPixels = 0;
            var whiteCostPixels = 0;
            var redCostPixels = 0;

            for (var py = y; py < y + bandHeight; py += 2)
            {
                for (var px = 980; px < 1110; px += 4)
                {
                    var p = frame.At<Vec3b>(py, px);
                    if (p.Item1 > 160 && p.Item2 < 140 && p.Item0 < 100)
                    {
                        greenPixels++;
                    }
                }

                for (var px = 1145; px < 1255; px += 2)
                {
                    var p = frame.At<Vec3b>(py, px);
                    if (p.Item2 > 220 && p.Item1 > 220 && p.Item0 > 220)
                    {
                        whiteCostPixels++;
                    }
                    else if (p.Item2 > 195 && p.Item1 < 130 && p.Item0 < 130)
                    {
                        redCostPixels++;
                    }
                }
            }

            if (greenPixels >= 20)
            {
                continue;
            }

            // Affordable upgrade cards show bright white cost digits and minimal red warning pixels.
            if (whiteCostPixels >= 18 && redCostPixels < 10)
            {
                return new Rect2D(1010, y + 6, 180, bandHeight - 12);
            }
        }

        return null;
    }

    private async Task<bool> TryTapCurrencyConfirmAsync(Mat frame, ResourceCurrency currency, CancellationToken ct)
    {
        var preferredTemplate = currency == ResourceCurrency.Elixir
            ? ScreenTemplateNames.UpgradeElixirButton
            : ScreenTemplateNames.UpgradeGoldButton;

        if (_detector.TryFindTemplate(frame, preferredTemplate, out var confirmMatch) &&
            !IsButtonCostUnaffordableRed(frame, confirmMatch.Bounds))
        {
            await TapInsideAsync(confirmMatch.Bounds, ct);
            return true;
        }

        var fallbackTemplate = currency == ResourceCurrency.Elixir
            ? ScreenTemplateNames.UpgradeGoldButton
            : ScreenTemplateNames.UpgradeElixirButton;

        if (_detector.TryFindTemplate(frame, fallbackTemplate, out var fallbackMatch) &&
            !IsButtonCostUnaffordableRed(frame, fallbackMatch.Bounds))
        {
            await TapInsideAsync(fallbackMatch.Bounds, ct);
            return true;
        }

        return false;
    }

    // Rejects bottom-bar Gold/Elixir upgrade buttons whose cost digits turned red (unaffordable -> would open Spend Gems dialog).
    public static bool IsButtonCostUnaffordableRed(Mat frame, Rect2D buttonBounds)
    {
        if (frame.Empty() || buttonBounds.Width <= 4 || buttonBounds.Height <= 4)
        {
            return false;
        }

        var x0 = Math.Clamp(buttonBounds.X, 0, frame.Cols - 1);
        var y0 = Math.Clamp(buttonBounds.Y, 0, frame.Rows - 1);
        var x1 = Math.Clamp(buttonBounds.Right, x0 + 1, frame.Cols);
        var y1 = Math.Clamp(buttonBounds.Bottom, y0 + 1, frame.Rows);

        var redPixels = 0;
        for (var y = y0; y < y1; y += 2)
        {
            for (var x = x0; x < x1; x += 2)
            {
                var p = frame.At<Vec3b>(y, x);
                // Matches CoC salmon-red unaffordable cost text inside both bottom-bar and Confirm modal buttons.
                if (p.Item2 > 190 && p.Item1 < 135 && p.Item0 < 135)
                {
                    redPixels++;
                }
            }
        }

        if (redPixels >= 10)
        {
            ClaraLog.Info("Engine", "UpgradeButtonUnaffordableRed", ("redPixels", redPixels));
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
        var (gold, elixir, dark) = ReadEnemyCounters(frame);
        // All filter predicates are monotone. Missing counters can only increase this lower bound.
        var enemyLoot = new EnemyLoot(gold ?? 0, elixir ?? 0, dark ?? 0);
        var decision = LootEvaluator.Evaluate(enemyLoot, _currentNextCount, _config.LootFilter, _goldFull, _elixirFull, _darkFull);
        var partial = gold == null || elixir == null || dark == null;
        if (partial)
        {
            var canSkip = decision.Kind == MatchDecisionKind.NextBase &&
                          (gold.HasValue && elixir.HasValue ||
                           dark.HasValue && (gold.HasValue || elixir.HasValue));
            if (!LastCounterAttempt(detection.Screen) || !(gold > 0 || elixir > 0 || dark > 0) ||
                (decision.Kind != MatchDecisionKind.Attack && !canSkip))
                return await WaitForCountersAsync(detection.Screen, ct);

            decision = decision with
            {
                Reason = canSkip
                    ? "Two counters readable after three checks. Skipping unconfirmed target within Next budget."
                    : "Visible loot alone meets the filter. Incomplete raid totals."
            };
        }
        _readFailures = 0;
        ClaraLog.Info(
            "LootEvaluator",
            "ScoutEvaluated",
            ("enemyGold", gold),
            ("enemyElixir", elixir),
            ("enemyDark", dark),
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
        _partialRaid = partial;
        _missingFinalCounters = true;
        _activeRaidInitialLoot = enemyLoot;
        _lastValidLoot = enemyLoot;
        _lastObservedRemainingLoot = gold == null || elixir == null ? long.MaxValue : enemyLoot.CombinedGoldElixir;
        _stalledCombatChecks = 0;
        _combatStartedAt = now;
        _raidLootCredited = false;

        var (deployed, boundaryMissingOnly) = await DeployFarmingArmyAsync(ct);
        if (!deployed)
        {
            _activeRaidInitialLoot = null;
            _lastValidLoot = null;
            using var current = _driver.CaptureFrame();
            if (!string.IsNullOrWhiteSpace(_config.LogsDirectory))
            {
                Directory.CreateDirectory(_config.LogsDirectory);
                Cv2.ImWrite(Path.Combine(_config.LogsDirectory, $"deploy_fail_{now:yyyyMMdd_HHmmss_fff}.png"), current);
            }
            var currentScreen = _detector.Detect(current).Screen;
            if (boundaryMissingOnly && ++_consecutiveDeployFailures < 3 &&
                _currentNextCount < _config.LootFilter.MaxNextCount &&
                currentScreen == GameScreen.EnemyBaseScout)
            {
                _currentNextCount++;
                Stats.BasesSkipped++;
                await TapInsideAsync(detection.MatchedBounds, ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(1150, 2100), ct);
                return new EngineStepReport(
                    EngineStepOutcome.SkippedEnemyBase,
                    GameScreen.EnemyBaseScout,
                    $"Deployment boundary unreadable ({_consecutiveDeployFailures}/3). Skipping to next base.");
            }
            if (currentScreen == GameScreen.EnemyBaseScout)
                await TapInsideAsync(_config.Rois.EndBattleButton, ct);
            return new EngineStepReport(EngineStepOutcome.AbortedMatchmaking, detection.Screen,
                "No verified deployment boundary or troop count. Stopping before another search.", true);
        }
        _consecutiveDeployFailures = 0;
        Stats.RaidsStarted++;

        return new EngineStepReport(
            EngineStepOutcome.DeployedArmy,
            GameScreen.EnemyBaseScout,
            decision.Reason);
    }

    private int? ReadTroopCount(Mat frame, Rect2D slot)
    {
        if (IsArmySlotGreyedOut(frame, slot)) return 0;
        return DeploymentVision.ReadCard(frame, slot, _digitReader, _detector);
    }

    private IReadOnlyList<Point2D> PlanDrops(IReadOnlyList<Point2D> points, int count, HashSet<Point2D> used)
    {
        if (used.Count == points.Count) used.Clear();
        var available = points.Where(p => !used.Contains(p)).ToList();
        if (count == 1 && used.Count > 0)
        {
            var farthest = available.MaxBy(p => used.Min(q =>
                (p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)));
            used.Add(farthest);
            return [farthest];
        }
        var result = new List<Point2D>(count);
        if (_flank != null && used.Count == 0)
        {
            var preferred = available.Where(p => AttackPlanner.Side(p) == _flank).ToArray();
            int take = Math.Min(preferred.Length, (count + 1) / 2);
            for (int i = 0; i < take; i++)
            {
                var point = preferred[(2*i+1)*preferred.Length/(2*take)];
                used.Add(point);
                result.Add(point);
            }
            if (result.Count == count) return result;
            available.RemoveAll(used.Contains);
        }
        var groups = _config.Combat.Strategy == CombatStrategy.FourSideSpam
            ? available.GroupBy(p => (p.X < 680, p.Y < 360)).Select(group => group.ToList()).ToArray()
            : [available];

        // Spread the batch over the remaining perimeter. Rotate between flanks if one is short.
        while (result.Count < count && used.Count < points.Count)
        {
            var share = (int)Math.Ceiling((double)(count - result.Count) / groups.Length);
            foreach (var group in groups)
            {
                var take = Math.Min(group.Count, Math.Min(share, count - result.Count));
                for (var i = 0; i < take; i++)
                {
                    var point = group[(2 * i + 1) * group.Count / (2 * take)];
                    used.Add(point);
                    result.Add(point);
                }
                group.RemoveAll(used.Contains);
            }
        }
        return result;
    }

    private async Task<(bool Deployed, bool BoundaryMissingOnly)> DeployFarmingArmyAsync(CancellationToken ct)
    {
        await _driver.ZoomOutAsync(ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(350, 500), ct);
        using var frame = _driver.CaptureFrame();
        var slotCount = Math.Clamp(_config.Combat.TroopSlotCount, 1, 10);
        IReadOnlyList<Point2D> points;
        for (int attempt = 1; ; attempt++)
        {
            if (_detector.Detect(frame).Screen != GameScreen.EnemyBaseScout) return (false, false);
            points = DeploymentVision.OutsideBoundary(frame);
            var hasTroops = Enumerable.Range(0, slotCount)
                .Any(i => ReadTroopCount(frame, GetArmySlotRect(i)) > 0);
            if (points.Count > 0 && hasTroops) break;
            ClaraLog.Warn("Combat", "DeploymentNotReady", ("attempt", attempt), ("safePoints", points.Count));
            if (attempt >= 3) return (false, points.Count == 0 && hasTroops);
            await _driver.DelayAsync(400, ct);
            using var fresh = _driver.CaptureFrame();
            fresh.CopyTo(frame);
        }
        _flank = _config.Combat.Strategy == CombatStrategy.CollectorRing && _tactical != null
            ? AttackPlanner.Choose(points, _tactical.Scout(frame), _home?.Inspect(frame) ?? [])
            : null;
        ClaraLog.Info("Combat", "AttackPlan", ("flank", _flank ?? _config.Combat.Strategy.ToString()));
        // An event troop can shift the siege machine and every hero one slot right.
        if (slotCount < 10 && DeploymentVision.IsSiege(frame, GetArmySlotRect(slotCount), _detector))
            slotCount++;
        var waveLimit = Math.Clamp(_config.Combat.MaxDeployWaves, 1, 4);
        var batchLimit = Math.Clamp(_config.Combat.DropsPerRound, 1, points.Count);
        var used = new HashSet<Point2D>();
        int sent = 0;
        for (int slotIndex = 0; slotIndex < slotCount; slotIndex++)
        {
            var slot = GetArmySlotRect(slotIndex);
            var remaining = ReadTroopCount(frame, slot);
            if (remaining is not > 0) continue;

            // The perimeter can hold fewer unique points than the whole army.
            // Within a card every batch must debit exactly before reusing the perimeter.
            bool circuitVerified = true;
            if (points.Count - used.Count < remaining.Value) used.Clear();
            await _driver.TapAsync(slot.Center, ct);
            await _driver.DelayAsync(_humanizer.NextDelayMs(90, 170), ct);
            for (var wave = 0; wave < waveLimit; wave++)
            {
                var batch = PlanDrops(points, Math.Min(remaining.Value, batchLimit), used);
                var count = batch.Count;
                ClaraLog.Info("Combat", "DeploymentBatch", ("slot", slotIndex), ("available", remaining.Value),
                    ("drops", count), ("safePoints", points.Count));
                foreach (var point in batch)
                {
                    await _driver.TapAsync(point, ct);
                    await _driver.DelayAsync(_humanizer.NextDelayMs(42, 85), ct);
                }
                sent += count;
                if (remaining == 1 || wave + 1 == waveLimit) break;

                await _driver.DelayAsync(_humanizer.NextDelayMs(160, 220), ct);
                using var feedback = _driver.CaptureFrame();
                if (_detector.Detect(feedback).Screen is not (GameScreen.EnemyBaseScout or GameScreen.ActiveCombat))
                    return (true, false);
                feedback.CopyTo(frame);
                var next = ReadTroopCount(frame, slot);
                // An unchanged, increasing or impossible reading cannot authorize another batch.
                if (next is not > 0 || next >= remaining || next < remaining - count) break;
                var warning = DeploymentVision.RedWarning(feedback);
                circuitVerified &= DeploymentVision.CanRepeatPerimeter(remaining.Value, count, next, warning);
                if (used.Count == points.Count && !circuitVerified) break;
                if (warning)
                {
                    _reviews?.Save("red-zone", feedback, new Rect2D(440,220,490,45));
                    // A partial debit does not identify the failed taps. Retire that
                    // entire batch and move remaining legal candidates outwards.
                    var outer = points.Where(p => !used.Contains(p))
                        .Select(p => DeploymentVision.NearEdge(p, 493))
                        .Where(p => !used.Contains(p) && !(p.X < 270 && p.Y < 240) &&
                            !(p.X > 1030 && p.Y > 480)).Distinct().ToArray();
                    if (outer.Length == 0) break;
                    points = outer;
                    used.Clear();
                }
                remaining = next;
            }
        }

        if (sent == 0) return (false, false);
        if (_config.Combat.DeployHeroes)
        {
            var deployed = new List<Rect2D>();
            for (var i = 0; i < 4; i++)
            {
                var hero = GetArmySlotRect(slotCount + i);
                if (IsArmySlotGreyedOut(frame, hero) || DeploymentVision.Count(frame, hero, _digitReader).HasValue)
                    continue;
                await _driver.TapAsync(hero.Center, ct);
                await _driver.DelayAsync(_humanizer.NextDelayMs(70, 130), ct);
                await _driver.TapAsync(PlanDrops(points, 1, used)[0], ct);
                deployed.Add(hero);
                await _driver.DelayAsync(_humanizer.NextDelayMs(80, 150), ct);
            }

            if (_config.Combat.TriggerHeroAbilities && deployed.Count > 0)
            {
                await _driver.DelayAsync(_humanizer.NextDelayMs(2200, 3200), ct);
                foreach (var hero in deployed)
                {
                    await _driver.TapAsync(hero.Center, ct);
                    await _driver.DelayAsync(_humanizer.NextDelayMs(120, 220), ct);
                }
            }
        }
        return (true, false);
    }

    // Detects desaturated greyscale troop/siege/hero cards (x0 / empty) on the battle army bar.
    public static bool IsArmySlotGreyedOut(Mat frame, Rect2D slotRect)
    {
        if (frame.Empty() || slotRect.Width < 10 || slotRect.Height < 10)
        {
            return false;
        }

        var x0 = Math.Clamp(slotRect.X + (int)(slotRect.Width * 0.22), 0, frame.Cols - 1);
        var y0 = Math.Clamp(slotRect.Y + (int)(slotRect.Height * 0.24), 0, frame.Rows - 1);
        var x1 = Math.Clamp(slotRect.X + (int)(slotRect.Width * 0.78), x0 + 1, frame.Cols);
        var y1 = Math.Clamp(slotRect.Y + (int)(slotRect.Height * 0.62), y0 + 1, frame.Rows);

        double chromaSum = 0;
        var samples = 0;
        for (var y = y0; y < y1; y += 2)
        {
            for (var x = x0; x < x1; x += 2)
            {
                var p = frame.At<Vec3b>(y, x);
                var max = Math.Max(p.Item0, Math.Max(p.Item1, p.Item2));
                var min = Math.Min(p.Item0, Math.Min(p.Item1, p.Item2));
                chromaSum += max - min;
                samples++;
            }
        }

        return samples > 0 && (chromaSum / samples) < 15.0;
    }

    private async Task<EngineStepReport> HandleActiveCombatAsync(
        Mat frame,
        ScreenDetectionResult detection,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // Guard against stray EndBattle detection during matchmaking cloud fade-in before any troops have been deployed.
        if (_activeRaidInitialLoot is null)
        {
            return await WaitForCountersAsync(detection.Screen, ct);
        }

        // The battle UI can linger after the surrender confirmation. Never tap it twice.
        if (_raidLootCredited)
        {
            var expired = (now - _combatStartedAt).TotalSeconds >=
                Math.Max(210, _config.Combat.MaxBattleDurationSeconds + 30);
            if (!expired) await _driver.DelayAsync(CombatPollIntervalSeconds * 1000, ct);
            return new EngineStepReport(EngineStepOutcome.MonitoringCombat, detection.Screen,
                expired ? "Battle summary did not appear after surrender." : "Waiting for battle summary.", expired);
        }

        var timedOut = (now - _combatStartedAt).TotalSeconds >= _config.Combat.MaxBattleDurationSeconds;
        var reading = ReadEnemyLoot(frame);
        _missingFinalCounters = reading == null;
        if (reading == null && !timedOut)
        {
            if (_tactical != null) await _tactical.ObserveAsync(frame,ct,observeOnly:true);
            // Missing observations do not count as a stall. The wall clock still advances.
            await _driver.DelayAsync(CombatPollIntervalSeconds * 1000, ct);
            return new EngineStepReport(EngineStepOutcome.MonitoringCombat, detection.Screen,
                "No reliable loot reading. Monitoring until the battle deadline.");
        }
        var remaining = reading ?? _lastValidLoot ?? _activeRaidInitialLoot.Value;
        _lastValidLoot = remaining;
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

        if (_tactical != null) await _tactical.ObserveAsync(frame,ct);
        await _driver.DelayAsync(CombatPollIntervalSeconds * 1000, ct);
        return new EngineStepReport(
            EngineStepOutcome.MonitoringCombat,
            GameScreen.ActiveCombat,
            $"Remaining enemy loot G:{remaining.Gold:N0} E:{remaining.Elixir:N0}.");
    }

    private async Task<EngineStepReport> HandleBattleEndSummaryAsync(ScreenDetectionResult detection, CancellationToken ct)
    {
        _awaitVillageRewards = true;
        if (_lastValidLoot is { } last && _activeRaidInitialLoot.HasValue)
            CreditLootDelta(last);
        _readFailures = 0;
        await TapInsideAsync(detection.MatchedBounds, ct);
        await _driver.DelayAsync(_humanizer.NextDelayMs(1000, 1600), ct);

        return new EngineStepReport(
            EngineStepOutcome.ReturnedHome,
            GameScreen.BattleEndSummary,
            "Tapped Return Home. Waiting for village.");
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
        if (_recoveryPending)
            return new EngineStepReport(EngineStepOutcome.UnknownScreenWaiting, GameScreen.Unknown,
                $"Screen still unknown after recovery. No further input. Capture: {snapshotPath}", true);
        _recoveryPending = true;

        ClaraLog.Warn(
            "Watchdog",
            "StuckScreenRecovery",
            ("snapshot", snapshotPath),
            ("maxUnknownLimit", _config.MaxConsecutiveUnknownScreens));

        var combatInProgress = _activeRaidInitialLoot is not null && !_raidLootCredited;
        if (!combatInProgress)
        {
            await _driver.SendEscapeAsync(ct);
        }

        Stats.WatchdogRecoveries++;
        await _driver.DelayAsync(_humanizer.NextDelayMs(1200, 2000), ct);

        return new EngineStepReport(
            EngineStepOutcome.WatchdogRecoveryTriggered,
            GameScreen.Unknown,
            combatInProgress
                ? $"Saved diagnostic capture '{snapshotPath}' (Escape skipped during active combat)."
                : $"Saved diagnostic capture '{snapshotPath}' and sent Escape.");
    }

    private async Task<bool> CollectResourceBubbleAsync(Mat frame, IReadOnlyList<Detection> objects, CancellationToken ct)
    {
        string[] bubbleTemplates =
        [
            ScreenTemplateNames.CollectorGoldBubble,
            ScreenTemplateNames.CollectorElixirBubble,
            ScreenTemplateNames.CollectorDarkBubble
        ];

        if (_collectedThisVisit.Count >= bubbleTemplates.Length) return false;
        foreach (var bubbleTemplate in bubbleTemplates)
        {
            // One tap collects the whole resource type. Other locations immediately become stale.
            if (_collectedThisVisit.Contains(bubbleTemplate)) continue;
            var matches = _detector.FindAllTemplates(frame, bubbleTemplate,
                searchRoi: new Rect2D(210,105,880,545));
            if (matches.Count == 0) continue;
            var bubble = matches.Count > 1
                ? HomeVision.Choose(matches, objects, "collector")
                : matches[0];
            if (!bubble.Found) continue;
            _collectedThisVisit.Add(bubbleTemplate);
            await _driver.TapAsync(bubble.Bounds.Center,ct);
            Stats.CollectorsTapped++;
            await _driver.DelayAsync(650,ct);
            return true;
        }
        return false;
    }

    private async Task<EngineStepReport> WaitForCountersAsync(GameScreen screen, CancellationToken ct)
    {
        if (_failureScreen != screen) _readFailures = 0;
        _failureScreen = screen;
        if (++_readFailures >= MaxCounterRetries)
        {
            _readFailures = 0;
            if (screen == GameScreen.EnemyBaseScout)
            {
                _currentNextCount = 0;
                await TapInsideAsync(_config.Rois.EndBattleButton, ct);
                await _driver.DelayAsync(900, ct);
                return new EngineStepReport(EngineStepOutcome.AbortedMatchmaking, screen,
                    "Loot unreadable after three checks. Ending scout and stopping before another search.", true);
            }
            return new EngineStepReport(EngineStepOutcome.UnknownScreenWaiting, screen,
                "No reliable counters or deployment context after three checks. Stopping.", true);
        }
        await _driver.DelayAsync(800, ct);
        return new EngineStepReport(EngineStepOutcome.UnknownScreenWaiting, screen, "Waiting for readable HUD counters.");
    }

    private bool LastCounterAttempt(GameScreen screen) =>
        _failureScreen == screen && _readFailures >= MaxCounterRetries - 1;

    private VillageResources? ReadVillageResources(Mat frame, out bool attackOnly, out bool allMissing)
    {
        using var goldMat = CropSafe(frame, _config.Rois.VillageGold);
        using var elixirMat = CropSafe(frame, _config.Rois.VillageElixir);
        using var darkMat = CropSafe(frame, _config.Rois.VillageDarkElixir);
        using var builderMat = CropSafe(frame, _config.Rois.VillageBuilderCount);

        var gold = _digitReader.Inspect(goldMat).Value;
        var elixir = _digitReader.Inspect(elixirMat).Value;
        var dark = _digitReader.Inspect(darkMat).Value;
        var builders = _digitReader.ReadBuilderCounter(builderMat);
        _darkFull = StorageBars.DarkFull(darkMat, dark);
        _goldFull = StorageBars.Full(goldMat, true, gold);
        _elixirFull = StorageBars.Full(elixirMat, false, elixir);
        var rois = _config.Rois;
        if (gold == null) _reviews?.Save("gold", frame, rois.VillageGold);
        if (elixir == null) _reviews?.Save("elixir", frame, rois.VillageElixir);
        if (dark == null) _reviews?.Save("dark", frame, rois.VillageDarkElixir);
        if (builders == null) _reviews?.Save("builder", frame, rois.VillageBuilderCount);
        allMissing = gold == null && elixir == null && dark == null && builders == null;
        Stats.LastVillageResources = new VillageHud(gold, elixir, dark, builders?.FreeBuilders, builders?.TotalBuilders);
        var economy = _config.Economy;
        // Keep economic actions behind a complete reading. Without a builder count,
        // require both primary balances and rule out the full-storage pause.
        var missingBuilder = builders == null && gold.HasValue && elixir.HasValue &&
            (gold < economy.StorageFullGoldThreshold || elixir < economy.StorageFullElixirThreshold);
        attackOnly = (gold > 0 || elixir > 0) && (missingBuilder || builders is { FreeBuilders: > 0 });
        if (builders == null || gold == null || elixir == null || dark == null)
            ClaraLog.Warn("AutoFarmEngine", "IncompleteVillageHud", ("hud", Stats.LastVillageResources.ToString()),
                ("attackOnly", attackOnly));
        if (gold == null || elixir == null || dark == null || builders == null)
            return null;
        return new VillageResources(gold.Value, elixir.Value, dark.Value,
            builders.Value.FreeBuilders, builders.Value.TotalBuilders,
            StorageBars.BothFull(goldMat, elixirMat, gold.Value, elixir.Value));
    }

    private EnemyLoot? ReadEnemyLoot(Mat frame)
    {
        var (gold, elixir, dark) = ReadEnemyCounters(frame);
        if (gold == null || elixir == null || dark == null) return null;
        return new EnemyLoot(gold.Value, elixir.Value, dark.Value);
    }

    private (long? Gold, long? Elixir, long? Dark) ReadEnemyCounters(Mat frame)
    {
        using var goldMat = CropSafe(frame, _config.Rois.EnemyGold);
        using var elixirMat = CropSafe(frame, _config.Rois.EnemyElixir);
        using var darkMat = CropSafe(frame, _config.Rois.EnemyDarkElixir);

        var gold = _digitReader.Inspect(goldMat, tinted: true, enemy: true).Value;
        var elixir = _digitReader.Inspect(elixirMat, tinted: true, enemy: true).Value;
        var dark = _digitReader.Inspect(darkMat, enemy: true).Value;
        if (gold == null) _reviews?.Save("enemy-gold", frame, _config.Rois.EnemyGold);
        if (elixir == null) _reviews?.Save("enemy-elixir", frame, _config.Rois.EnemyElixir);
        if (dark == null) _reviews?.Save("enemy-dark", frame, _config.Rois.EnemyDarkElixir);
        return (gold, elixir, dark);
    }

    private void CreditLootDelta(EnemyLoot remaining)
    {
        if (_raidLootCredited)
        {
            return;
        }

        if (_activeRaidInitialLoot is { } initial)
        {
            var now = _clock();
            if (_analytics != null)
            {
                try
                {
                    Directory.CreateDirectory(_analytics);
                    var loot = new EnemyLoot(Math.Max(0, initial.Gold - remaining.Gold),
                        Math.Max(0, initial.Elixir - remaining.Elixir), Math.Max(0, initial.DarkElixir - remaining.DarkElixir));
                    var elapsed = now - _cycleStart;
                    File.AppendAllText(Path.Combine(_analytics, "raids.jsonl"), System.Text.Json.JsonSerializer.Serialize(new
                    {
                        session = Stats.StartedAt, raid = Stats.RaidsCompleted + 1, strategy = _flank ?? _config.Combat.Strategy.ToString(),
                        loot, partial = _partialRaid || _missingFinalCounters, seconds = elapsed.TotalSeconds,
                        combinedPerHour = _partialRaid || _missingFinalCounters || elapsed <= TimeSpan.Zero
                            ? (double?)null : Math.Round(loot.CombinedGoldElixir / elapsed.TotalHours)
                    }) + Environment.NewLine);
                }
                catch (Exception ex) { ClaraLog.Error("Combat", "AnalyticsUnavailable", ex); }
            }
            _cycleStart = now;
            Stats.TotalGoldLooted += Math.Max(0, initial.Gold - remaining.Gold);
            Stats.TotalElixirLooted += Math.Max(0, initial.Elixir - remaining.Elixir);
            Stats.TotalDarkElixirLooted += Math.Max(0, initial.DarkElixir - remaining.DarkElixir);
        }

        Stats.RaidsCompleted++;
        _collectedThisVisit.Clear();
        _raidLootCredited = true;
        _wallsDrainedInVisit = 0;
        _wallDrainActive = false;
        _skipBuilderUntilNextRaid = false;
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
