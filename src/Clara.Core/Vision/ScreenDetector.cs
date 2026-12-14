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
    HomeVillage
}

public static class ScreenTemplateNames
{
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
        UpgradeGoldButton,
        UpgradeElixirButton
    ];
}

public readonly record struct ScreenDetectionResult(
    GameScreen Screen,
    double Confidence,
    Rect2D MatchedBounds);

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
