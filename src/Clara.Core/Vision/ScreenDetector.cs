using Clara.Core.Logging;
using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Vision;

public enum GameScreen
{
    Unknown,
    DisconnectPopup,
    MaintenancePopup,
    UnderAttackPopup,
    PickRewardPopup,
    BattleEndSummary,
    EnemyBaseScout,
    ActiveCombat,
    BuilderSuggestionMenu,
    ArmyConfirmMenu,
    AttackMenu,
    CloudSearching,
    HomeVillage,
    RewardChest,
    StarBonusPopup,
    ChestResult,
    WallUpgradePopup
}

public static class ScreenTemplateNames
{
    public const string StarBonus = "star_bonus.png";
    public const string StarClaim = "star_claim.png";
    public const string ChestLeft = "chest_left.png";
    public const string ChestRight = "chest_right.png";
    public const string DisconnectPopup = "disconnect_popup.png";
    public const string MaintenancePopup = "maintenance_popup.png";
    public const string UnderAttackPopup = "under_attack_popup.png";
    public const string VictoryRewardBanner = "victory_reward_banner.png";
    public const string PickRewardBanner = "pick_reward_banner.png";
    public const string ReturnHomeButton = "return_home_btn.png";
    public const string NextBaseButton = "next_base_btn.png";
    public const string EndBattleButton = "end_battle_btn.png";
    public const string SurrenderButton = "surrender_btn.png";
    public const string BuilderMenuHeader = "builder_menu_header.png";
    public const string WallTitle = "wall_title.png";
    public const string WallConfirm = "wall_confirm.png";
    public const string WallGold = "wall_gold.png";
    public const string WallElixir = "wall_elixir.png";
    public const string WallClose = "wall_close.png";
    public const string WallUpgradeRow = "wall_upgrade_row.png";
    public const string UpgradeGoldButton = "upgrade_gold_btn.png";
    public const string UpgradeElixirButton = "upgrade_elixir_btn.png";
    public const string FindMatchButton = "find_match_btn.png";
    public const string ArmyAttackButton = "army_attack_btn.png";
    public const string CloudCancelButton = "cloud_cancel_btn.png";
    public const string AttackButton = "attack_btn.png";
    public const string CollectorGoldBubble = "collector_gold_bubble.png";
    public const string CollectorElixirBubble = "collector_elixir_bubble.png";
    public const string CollectorDarkBubble = "collector_dark_bubble.png";

    public static readonly IReadOnlyList<string> CoreTemplates =
    [
        AttackButton,
        FindMatchButton,
        ArmyAttackButton,
        NextBaseButton,
        EndBattleButton,
        ReturnHomeButton,
        BuilderMenuHeader,
        WallUpgradeRow,
        WallTitle,
        WallConfirm,
        WallGold,
        WallElixir,
        WallClose,
        UpgradeGoldButton,
        UpgradeElixirButton
    ];
}

public readonly record struct ScreenDetectionResult(
    GameScreen Screen,
    double Confidence,
    Rect2D MatchedBounds,
    bool BattleRewardChecked = false);

public sealed class ScreenDetector : IDisposable
{
    private readonly string _templatesDirectory;
    private readonly double _threshold;
    private readonly Dictionary<string, Mat> _templates = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public ScreenDetector(string templatesDirectory, double threshold = 0.82)
    {
        _templatesDirectory = templatesDirectory;
        _threshold = threshold;
        ReloadTemplates();
    }

    public bool HammerReady(Mat frame) =>
        TryFindTemplate(frame, "hammer_hit.png", out _, new Rect2D(540,565,280,100)) &&
        TryFindTemplate(frame, "hammer_pillar.png", out _, new Rect2D(900,90,150,250)) &&
        TryFindTemplate(frame, "hammer_pedestal.png", out _, new Rect2D(423,516,180,190));

    public void ReloadTemplates()
    {
        ClearTemplates();
        if (!Directory.Exists(_templatesDirectory))
        {
            ClaraLog.Warn("ScreenDetector", "TemplatesDirMissing", ("dir", _templatesDirectory));
            return;
        }

        foreach (var path in Directory.EnumerateFiles(_templatesDirectory, "*.png"))
        {
            var mat = Cv2.ImRead(path, ImreadModes.Color);
            if (!mat.Empty())
            {
                _templates[Path.GetFileName(path)] = mat;
            }
            else
            {
                ClaraLog.Warn("ScreenDetector", "TemplateDecodeFailed", ("file", path));
                mat.Dispose();
            }
        }

        ClaraLog.Info(
            "ScreenDetector",
            "TemplatesLoaded",
            ("dir", _templatesDirectory),
            ("loaded", _templates.Count),
            ("missingRequired", GetMissingTemplates().Count),
            ("threshold", _threshold));
    }

    public IReadOnlyList<string> GetMissingTemplates()
    {
        var missing = new List<string>();
        foreach (var required in ScreenTemplateNames.CoreTemplates)
        {
            if (!_templates.ContainsKey(required))
            {
                missing.Add(required);
            }
        }

        return missing;
    }

    public bool TryFindTemplate(Mat frame, string templateName, out TemplateMatchResult match, Rect2D? searchRoi = null)
    {
        if (!_templates.TryGetValue(templateName, out var template))
        {
            match = new TemplateMatchResult(false, 0.0, default);
            return false;
        }

        match = TemplateMatcher.FindBest(frame, template, _threshold, searchRoi);
        return match.Found;
    }

    public IReadOnlyList<TemplateMatchResult> FindAllTemplates(
        Mat frame,
        string templateName,
        int maxResults = 12,
        Rect2D? searchRoi = null,
        double? thresholdOverride = null)
    {
        if (!_templates.TryGetValue(templateName, out var template))
        {
            return [];
        }

        return TemplateMatcher.FindAll(frame, template, thresholdOverride ?? _threshold, maxResults, searchRoi);
    }

    public ScreenDetectionResult Detect(Mat frame)
    {
        if (frame.Empty())
        {
            return new ScreenDetectionResult(GameScreen.Unknown, 0.0, default);
        }

        // A stale wall modal still shows the village attack button. Only expose the close target.
        if (TryFindTemplate(frame, ScreenTemplateNames.WallTitle, out var wall, new Rect2D(350,68,420,47)) &&
            TryFindTemplate(frame, ScreenTemplateNames.WallConfirm, out _, new Rect2D(850,580,160,60)) &&
            TryFindTemplate(frame, ScreenTemplateNames.WallClose, out var close, new Rect2D(1080,50,130,90)))
            return new ScreenDetectionResult(GameScreen.WallUpgradePopup,
                Math.Min(wall.Confidence,close.Confidence),close.Bounds);

        // A chest replaces Return Home during reward events.
        if (TryFindTemplate(frame, "event_claim.png", out var reward, new Rect2D(485,545,400,160)) &&
            TryFindTemplate(frame, "event_spent.png", out var spent, new Rect2D(490,405,380,140)))
            return new ScreenDetectionResult(GameScreen.BattleEndSummary,
                Math.Min(reward.Confidence, spent.Confidence), reward.Bounds);

        // The village attack button remains visible underneath the Star Bonus dialog.
        if (TryFindTemplate(frame, ScreenTemplateNames.StarBonus, out var title, new Rect2D(390, 110, 580, 150)) &&
            TryFindTemplate(frame, ScreenTemplateNames.StarClaim, out var claim, new Rect2D(530, 480, 300, 180)))
            return new ScreenDetectionResult(GameScreen.StarBonusPopup,
                Math.Min(title.Confidence, claim.Confidence), claim.Bounds);

        (string Template, GameScreen Screen)[] orderedChecks =
        [
            (ScreenTemplateNames.DisconnectPopup, GameScreen.DisconnectPopup),
            (ScreenTemplateNames.MaintenancePopup, GameScreen.MaintenancePopup),
            (ScreenTemplateNames.UnderAttackPopup, GameScreen.UnderAttackPopup),
            (ScreenTemplateNames.PickRewardBanner, GameScreen.PickRewardPopup),
            (ScreenTemplateNames.VictoryRewardBanner, GameScreen.PickRewardPopup),
            (ScreenTemplateNames.ReturnHomeButton, GameScreen.BattleEndSummary),
            (ScreenTemplateNames.NextBaseButton, GameScreen.EnemyBaseScout),
            (ScreenTemplateNames.SurrenderButton, GameScreen.ActiveCombat),
            (ScreenTemplateNames.EndBattleButton, GameScreen.ActiveCombat),
            (ScreenTemplateNames.BuilderMenuHeader, GameScreen.BuilderSuggestionMenu),
            (ScreenTemplateNames.ArmyAttackButton, GameScreen.ArmyConfirmMenu),
            (ScreenTemplateNames.FindMatchButton, GameScreen.AttackMenu),
            (ScreenTemplateNames.CloudCancelButton, GameScreen.CloudSearching),
            (ScreenTemplateNames.AttackButton, GameScreen.HomeVillage)
        ];

        var bestMissTemplate = "none";
        var bestMissScore = 0.0;

        foreach (var (templateName, screen) in orderedChecks)
        {
            if (!_templates.TryGetValue(templateName, out var template))
            {
                continue;
            }

            var match = TemplateMatcher.FindBest(frame, template, _threshold);
            if (match.Found)
            {
                // Reject false EndBattle matches during white cloud transitions before NextBase fades in.
                if (screen == GameScreen.ActiveCombat && templateName == ScreenTemplateNames.EndBattleButton)
                {
                    var mean = Cv2.Mean(frame);
                    var bgrSum = mean.Val0 + mean.Val1 + mean.Val2;
                    if (bgrSum > 440.0)
                    {
                        ClaraLog.Debug(
                            "ScreenDetector",
                            "SuppressedCloudEndBattle",
                            ("conf", match.Confidence),
                            ("meanBgrSum", bgrSum));
                        continue;
                    }
                }

                ClaraLog.Debug(
                    "ScreenDetector",
                    "Detected",
                    ("screen", screen),
                    ("template", templateName),
                    ("conf", match.Confidence),
                    ("bounds", $"{match.Bounds.X},{match.Bounds.Y},{match.Bounds.Width}x{match.Bounds.Height}"));
                return new ScreenDetectionResult(screen, match.Confidence, match.Bounds);
            }

            if (match.Confidence > bestMissScore)
            {
                bestMissScore = match.Confidence;
                bestMissTemplate = templateName;
            }
        }

        if (TryFindTemplate(frame, "chest_table.png", out var table, new Rect2D(340, 370, 260, 190)) &&
            TryFindTemplate(frame, "chest_continue.png", out var next, new Rect2D(520, 550, 310, 150)))
            return new ScreenDetectionResult(GameScreen.ChestResult,
                Math.Min(table.Confidence, next.Confidence), next.Bounds);

        if (TryFindTemplate(frame, "hammer_result.png", out var room, new Rect2D(990,45,230,220)) &&
            TryFindTemplate(frame, "hammer_continue.png", out var button, new Rect2D(510,540,360,175)))
            return new ScreenDetectionResult(GameScreen.ChestResult,
                Math.Min(room.Confidence, button.Confidence), button.Bounds);

        if (HammerReady(frame))
            return new ScreenDetectionResult(GameScreen.RewardChest, _threshold, default);

        if (TryFindTemplate(frame, "chest_opening.png", out var opening, new Rect2D(305, 410, 300, 250)))
            return new ScreenDetectionResult(GameScreen.RewardChest, opening.Confidence, default);

        // The chest lid, star count and reward change. Both sides of the table stay visible.
        if (TryFindTemplate(frame, ScreenTemplateNames.ChestLeft, out var left, new Rect2D(80, 350, 310, 230)) &&
            TryFindTemplate(frame, ScreenTemplateNames.ChestRight, out var right, new Rect2D(990, 230, 290, 270)))
            return new ScreenDetectionResult(GameScreen.RewardChest,
                Math.Min(left.Confidence, right.Confidence), default);

        // The Battle icon rotates during events. A checked chest is a navigation
        // badge, not a standalone claim button. Require independent village anchors.
        if (frame.Width == 1280 && frame.Height == 720 &&
            TryFindTemplate(frame, "home_build.png", out var build, new(1150, 598, 130, 122)) &&
            TryFindTemplate(frame, "home_builder.png", out var builder, new(1150, 540, 90, 68)) &&
            TryFindTemplate(frame, "home_gold.png", out var gold, new(1210, 45, 70, 54)) &&
            TryFindTemplate(frame, "home_elixir.png", out var elixir, new(1210, 90, 70, 55)))
        {
            var badge = TryFindTemplate(frame, "battle_checked.png", out var battle, new(88, 605, 120, 88));
            if (badge || TryFindTemplate(frame, "battle_label.png", out battle, new(88, 675, 120, 45)))
            {
                var score = new[] { build, builder, gold, elixir, battle }.Min(m => m.Confidence);
                ClaraLog.Debug("ScreenDetector", "VillageHud", ("checkedChest", badge), ("conf", score));
                return new ScreenDetectionResult(GameScreen.HomeVillage, score, battle.Bounds, badge);
            }
        }

        ClaraLog.Warn(
            "ScreenDetector",
            "DetectUnknown",
            ("bestCandidate", bestMissTemplate),
            ("bestScore", bestMissScore),
            ("threshold", _threshold),
            ("frameSize", $"{frame.Cols}x{frame.Rows}"));
        return new ScreenDetectionResult(GameScreen.Unknown, 0.0, default);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ClearTemplates();
        _disposed = true;
    }

    private void ClearTemplates()
    {
        foreach (var mat in _templates.Values)
        {
            mat.Dispose();
        }

        _templates.Clear();
    }
}
