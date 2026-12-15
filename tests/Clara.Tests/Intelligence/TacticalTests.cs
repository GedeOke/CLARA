using Clara.Core.Intelligence;
using Clara.Core.Vision;
using OpenCvSharp;
namespace Clara.Tests.Intelligence;

public class TacticalTests
{
    [Fact]
    public void ShadowNeverRunsOnPopupsAndResetsBetweenRaids()
    {
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        int calls = 0;
        var shadow = new TacticalObserver(_ => { calls++; return [Box(300), Box(360), Box(420)]; });
        shadow.Analyze(frame, GameScreen.ActiveCombat, 0);
        Assert.NotEmpty(shadow.Analyze(frame, GameScreen.ActiveCombat, 200).Recommendations);
        Assert.Empty(shadow.Analyze(frame, GameScreen.PickRewardPopup, 400).Tracks);
        Assert.Equal(2, calls);
        Assert.Empty(shadow.Analyze(frame, GameScreen.ActiveCombat, 600).Recommendations);
        Assert.Empty(shadow.Analyze(frame, GameScreen.EnemyBaseScout, 700).Recommendations);
        Assert.Equal(0, Cv2.CountNonZero(frame.Reshape(1)));
    }

    [Fact]
    public void ReplayOrdersNumericFramesAndSeparatesTheRawCaptureStream()
    {
        Assert.Equal(new[] { "raw09.png", "raw80.png", "raw100.png" },
            TacticalObserver.OrderFrames(["post1.png","raw100.png","raw80.png","raw09.png","000-HomeVillage.png"]));
    }

    [Fact]
    public void UnknownClassesCannotBecomeVillageTargets()
    {
        var ai = new TacticalPipeline();
        var objects = new[] { Box(300,.95f,"car"),Box(330,.95f,"car"),Box(370,.95f,"car") };
        ai.Observe(objects,0);
        var state = ai.Observe(objects,100);
        Assert.Empty(state.Recommendations);
        Assert.Empty(SpellBar.Plan(state,[new SpellCard("Freeze",917,665,2)]));
    }

    [Fact]
    public void TargetMustStillOverlapAndBeFresh()
    {
        var original = Box(320);
        Assert.True(TacticalCombat.StillPresent(original,[Box(325)],600));
        Assert.False(TacticalCombat.StillPresent(original,[Box(360)],600));
        Assert.False(TacticalCombat.StillPresent(original,[Box(320,.2f)],600));
        Assert.False(TacticalCombat.StillPresent(original,[Box(320,.9f,"inferno")],600));
        Assert.False(TacticalCombat.StillPresent(original,[original],1801));
    }

    [Fact]
    public void OnlyStockedSpellsAreSuggestedAndRageIsAdvisory()
    {
        var observer = new TacticalPipeline();
        Detection[] buildings = [Box(300),Box(360),Box(420)];
        observer.Observe(buildings,0);
        var state = observer.Observe(buildings,200);
        var options = SpellBar.Plan(state,[new SpellCard("Rage",1002,665,1)]);
        var only = Assert.Single(options);
        Assert.Equal("Rage", only.Spell);
        Assert.Null(only.TrackId);
        Assert.True(only.Score < .45);
    }

    private static Detection Box(int x, float score = .8f, string label = "ad") =>
        new(label, new Rect(x, 300, 42, 42), score);

    [Fact]
    public void RawXUsesStrideAndRejectsInvalidValues()
    {
        var boxes = YoloDecoder.Decode([1, 2, 0, 0, .8f, .7f, 1, 1, float.NaN, 0, .8f, .75f],
            ["tower"], new ImageTransform(416, 416, 416), true);
        Assert.Equal(new Rect(4, 12, 8, 8), Assert.Single(boxes).Box);
    }

    [Fact]
    public void LowScoresRecoverVisibleTracksButCannotStartNewOnes()
    {
        var tracker = new ByteTracker();
        var first = Assert.Single(tracker.Update([Box(300)]));
        var next = Assert.Single(tracker.Update([Box(305,.23f), Box(600,.2f)]));
        Assert.Equal(first.Id, next.Id);
        Assert.Empty(tracker.Update([]));
        Assert.Empty(tracker.Update([Box(306,.2f)]));
        Assert.Equal(first.Id, Assert.Single(tracker.Update([Box(307)])).Id);
        Assert.NotEqual(first.Id, Assert.Single(tracker.Update([Box(307,.9f,"canon")])).Id);
    }

    [Fact]
    public void DenseGroupsNeedPersistentEvidenceAndIgnoreOutliers()
    {
        var ai = new TacticalPipeline();
        Detection[] items = [Box(300), Box(360), Box(420), Box(900), Box(600,.15f)];
        Assert.Empty(ai.Observe(items,0).Recommendations);
        var state = ai.Observe(items,200);
        Assert.Single(state.Clusters);
        Assert.Equal(3, state.Clusters[0].Length);
        Assert.Equal(4, state.Tracks.Length);
        Assert.Contains(state.Recommendations, r => r.Spell == "Lightning");
        Assert.True(ai.Maps.Density.Max() > 0);
        Assert.Empty(ai.Observe(items,5000).Recommendations);
        Assert.Empty(ai.Observe([],5200).Tracks);
        Assert.True(ai.Maps.Change.Max() > 0);
    }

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
