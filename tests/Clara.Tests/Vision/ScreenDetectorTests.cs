using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Vision;

public sealed class ScreenDetectorTests : IDisposable
{
    private readonly string _tempTemplatesDir = Path.Combine(Path.GetTempPath(), $"clara-tpl-{Guid.NewGuid():N}");

    public ScreenDetectorTests()
    {
        Directory.CreateDirectory(_tempTemplatesDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempTemplatesDir))
        {
            Directory.Delete(_tempTemplatesDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("battle_checked", true)]
    [InlineData("battle_label", false)]
    public void AlternateBattleButtonRequiresVillageHud(string variant, bool reward)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../assets/templates"));
        using var detector = new ScreenDetector(path);
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        void Place(string name, int x, int y)
        {
            using var crop = Cv2.ImRead(Path.Combine(path, name + ".png"));
            Stamp(frame, crop, x, y);
        }
        Place(variant, 107, reward ? 622 : 686);
        Place("home_build", 1184, 620);
        Place("home_gold", 1241, 59);
        Place("home_elixir", 1241, 98);
        Assert.Equal(GameScreen.Unknown, detector.Detect(frame).Screen);
        Place("home_builder", 1180, 562);
        var hit = detector.Detect(frame);
        Assert.Equal(GameScreen.HomeVillage, hit.Screen);
        Assert.Equal(reward, hit.BattleRewardChecked);
        Assert.InRange(hit.MatchedBounds.Center.X, 105, 185);
        Assert.InRange(hit.MatchedBounds.Center.Y, 615, 710);
    }

    [Fact]
    public void VictoryRewardBannerTakesPrecedenceOverReturnHome()
    {
        using var banner = CreateDistinctMarker(6);
        using var button = CreateDistinctMarker(3);
        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, "victory_reward_banner.png"), banner);
        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, ScreenTemplateNames.ReturnHomeButton), button);
        using var detector = new ScreenDetector(_tempTemplatesDir);
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        Stamp(frame, banner, 600, 214);
        Stamp(frame, button, 600, 600);
        Assert.Equal(GameScreen.PickRewardPopup, detector.Detect(frame).Screen);
    }

    [Fact]
    public void Detect_PrioritizesPopupOverVillageAndDistinguishesScoutFromActiveCombat()
    {
        using var attackBtn = CreateDistinctMarker(1);
        using var nextBtn = CreateDistinctMarker(2);
        using var endBattleBtn = CreateDistinctMarker(3);
        using var disconnectPopup = CreateDistinctMarker(4);

        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, ScreenTemplateNames.AttackButton), attackBtn);
        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, ScreenTemplateNames.NextBaseButton), nextBtn);
        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, ScreenTemplateNames.EndBattleButton), endBattleBtn);
        Cv2.ImWrite(Path.Combine(_tempTemplatesDir, ScreenTemplateNames.DisconnectPopup), disconnectPopup);

        using var detector = new ScreenDetector(_tempTemplatesDir, threshold: 0.82);

        using var homeFrame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(40, 95, 40));
        Stamp(homeFrame, attackBtn, 40, 610);
        Assert.Equal(GameScreen.HomeVillage, detector.Detect(homeFrame).Screen);

        // Popup appearing over home village must take precedence.
        Stamp(homeFrame, disconnectPopup, 520, 310);
        Assert.Equal(GameScreen.DisconnectPopup, detector.Detect(homeFrame).Screen);

        // Enemy scout screen shows both End Battle and Next buttons.
        using var scoutFrame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(45, 85, 50));
        Stamp(scoutFrame, endBattleBtn, 45, 535);
        Stamp(scoutFrame, nextBtn, 1125, 515);
        Assert.Equal(GameScreen.EnemyBaseScout, detector.Detect(scoutFrame).Screen);

        // Active combat screen after first troop drop hides Next and leaves End Battle.
        using var combatFrame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(45, 85, 50));
        Stamp(combatFrame, endBattleBtn, 45, 535);
        Assert.Equal(GameScreen.ActiveCombat, detector.Detect(combatFrame).Screen);
    }

    [Fact]
    public void GetMissingRequiredTemplates_ListsUncreatedTemplateFiles()
    {
        using var detector = new ScreenDetector(_tempTemplatesDir, threshold: 0.82);

        var missing = detector.GetMissingTemplates();

        Assert.Contains(ScreenTemplateNames.AttackButton, missing);
        Assert.Contains(ScreenTemplateNames.NextBaseButton, missing);
        Assert.Contains(ScreenTemplateNames.WallClose, missing);
    }

    private static void Stamp(Mat canvas, Mat patch, int x, int y)
    {
        using var roi = new Mat(canvas, new Rect(x, y, patch.Cols, patch.Rows));
        patch.CopyTo(roi);
    }

    private static Mat CreateDistinctMarker(int variant)
    {
        var mat = new Mat(42, 64, MatType.CV_8UC3, new Scalar(25 * variant, 40, 220 - (30 * variant)));
        Cv2.Rectangle(mat, new Rect(3, 3, 58, 36), new Scalar(250, 250, 250), 2);
        Cv2.Circle(mat, new Point(12 + (variant * 9), 21), 8, new Scalar(40, 230, 230), -1);
        Cv2.Line(mat, new Point(6, 35 - (variant * 6)), new Point(56, 6 + (variant * 5)), new Scalar(255, 180, 40), 2);
        return mat;
    }
}
