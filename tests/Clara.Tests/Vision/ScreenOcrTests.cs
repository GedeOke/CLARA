using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Tests.Vision;

public class ScreenOcrTests
{
    [Theory]
    [InlineData(GameScreen.Unknown)]
    [InlineData(GameScreen.CloudSearching)]
    [InlineData(GameScreen.AttackMenu)]
    [InlineData(GameScreen.MaintenancePopup)]
    public void NonGameScreensSuppressNumbersEvenWithReadableDigits(GameScreen screen)
    {
        using var reader = new CocDigitReader();
        using var image = CocDigitReader.RenderOutlinedLabelForTest("123", Scalar.Black);
        Assert.Equal(123L, reader.Inspect(image).Value);
        Assert.Equal("unavailable", reader.InspectCounter(image, screen, enemy: false).Status);
        Assert.Null(reader.InspectCounter(image, screen, enemy: true).Value);
    }

    [Fact]
    public void OnlyReadCountersBelongingToTheCurrentScreen()
    {
        using var reader = new CocDigitReader();
        using var image = CocDigitReader.RenderOutlinedLabelForTest("0", Scalar.Black);
        Assert.Equal(0L, reader.InspectCounter(image, GameScreen.HomeVillage, false).Value);
        Assert.Null(reader.InspectCounter(image, GameScreen.HomeVillage, true).Value);
        Assert.Null(reader.InspectCounter(image, GameScreen.EnemyBaseScout, false).Value);
        Assert.Equal(0L, reader.InspectCounter(image, GameScreen.EnemyBaseScout, true).Value);
    }
}
