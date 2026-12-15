using Clara.Core.Intelligence;
using OpenCvSharp;
namespace Clara.Tests.Intelligence;

public class TacticalTests
{
    [Fact]
    public void LetterboxAndClassAwareSuppression()
    {
        var map = new ImageTransform(1280,720,640);
        var boxes = YoloDecoder.Decode([
            200,240,100,100,.9f,.9f,.1f,
            202,240,100,100,.8f,.85f,.1f,
            200,240,100,100,.9f,.1f,.85f,
            205,240,100,100,.1f,.1f,.1f], ["a","b"], map, false);
        Assert.Equal(2, boxes.Count);
        Assert.Equal(new Rect(300,100,200,200), boxes[0].Box);
        Assert.Equal("b",boxes[1].Label);
    }
}
