using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Vision;

public class EnemyHudTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));

    [Theory]
    [InlineData("bg-scout", 977287, true)]
    [InlineData("double-scout", 2997960, true)]
    [InlineData("double-combat", 2527116, true)]
    [InlineData("double-large-gold", 2740222, true)]
    [InlineData("double-large-elixir", 3227214, true)]
    [InlineData("double-return", 904826, true)]
    [InlineData("double-gold", 504900, true)]
    [InlineData("double-elixir", 454280, true)]
    [InlineData("double-dark", 4912, false)]
    [InlineData("gold", 836785, true)]
    [InlineData("elixir", 825653, true)]
    [InlineData("dark", 10600, false)]
    [InlineData("dark-alt", 4893, false)]
    [InlineData("gold-chain", 294931, true)]
    [InlineData("dark-chain", 5892, false)]
    [InlineData("gold-six", 266074, true)]
    [InlineData("gold-two", 1147268, true)]
    [InlineData("gold-five", 250759, true)]
    [InlineData("dark-cycle2", 2298, false)]
    [InlineData("dark-cycle4", 3151, false)]
    // Separate live opponent, excluded from calibration.
    [InlineData("gold-live", 584044, true)]
    [InlineData("elixir-live", 484231, true)]
    [InlineData("dark-live", 4384, false)]
    public void ReadsEnemyHudDespiteTintAndBackground(string name, long expected, bool tinted)
    {
        using var crop = Cv2.ImRead(Path.Combine(Root, $"tests/Clara.Tests/Vision/Fixtures/enemy-{name}.png"));
        using var reader = new CocDigitReader(Path.Combine(Root, "assets/digits"));
        foreach (var screen in new[] { GameScreen.EnemyBaseScout, GameScreen.ActiveCombat })
        {
            var result = reader.InspectCounter(crop, screen, true, tinted);
            Assert.Equal(expected, result.Value);
            Assert.Equal(expected.ToString().Length, result.Glyphs);
        }
    }
}
