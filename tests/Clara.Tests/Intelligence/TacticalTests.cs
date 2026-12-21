using Clara.Core.Drivers;
using Clara.Core.Intelligence;
using Clara.Core.Primitives;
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

    [Theory]
    [InlineData("Lightning",841,6)]
    [InlineData("Lightning",845,6,"-live")]
    [InlineData("Lightning",845,6,"-live",false)]
    [InlineData("Earthquake",765,3)]
    [InlineData("Freeze",917,2)]
    public void ReadEnlargedSpellWithVisibleBadge(string name,int x,int count,string suffix = "",bool selected = true)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        using var detector = new ScreenDetector(Path.Combine(root,"assets/templates"),.82);
        using var digits = new CocDigitReader(Path.Combine(root,"assets/digits"));
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        using var image = Cv2.ImRead(Path.Combine(root,"tests/Clara.Tests/Vision/Fixtures",
            $"{(selected ? "selected" : "idle")}-{name.ToLowerInvariant()}{suffix}.png"));
        using var region = new Mat(frame,new Rect(x-40,615,80,105));
        image.CopyTo(region);
        var card = Assert.Single(SpellBar.Read(frame,detector,digits));
        Assert.Equal(selected,card.Selected);
        Assert.Equal(name,card.Name);
        Assert.Equal(count,card.Count);
    }

    [Theory]
    [InlineData("hud-gold-6883262",6883262)]
    [InlineData("hud-elixir-5971571",5971571)]
    public void ReadVillageBalancesAfterTacticalRaid(string sample,long expected)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        using var reader = new CocDigitReader(Path.Combine(root,"assets/digits"));
        using var crop = Cv2.ImRead(Path.Combine(root,"tests/Clara.Tests/Vision/Fixtures",sample+".png"));
        Assert.Equal(expected,reader.Inspect(crop).Value);
    }

    [Fact]
    public void SpentSpellNeedsBothGreyCardAndZeroBadge()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        using var detector = new ScreenDetector(Path.Combine(root,"assets/templates"),.82);
        using var digits = new CocDigitReader(Path.Combine(root,"assets/digits"));
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        var card = new SpellCard("Freeze",917,665,1);
        Assert.False(SpellBar.IsSpent(frame,card,detector,digits));
        using var crop = Cv2.ImRead(Path.Combine(root,"tests/Clara.Tests/Vision/Fixtures/spent-freeze.png"));
        using var region = new Mat(frame,new Rect(877,615,80,105));
        crop.CopyTo(region);
        Assert.True(SpellBar.IsSpent(frame,card,detector,digits));
        Assert.False(SpellBar.IsSpent(frame,card with {X=841},detector,digits));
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

    private sealed class StubDriver : IDeviceDriver
    {
        public Mat CaptureFrame() => new(720, 1280, MatType.CV_8UC3, Scalar.Black);
        public Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SwipeAsync(Point2D fromCanonical, Point2D toCanonical, int durationMs, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ZoomOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendEscapeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task PreCastSelectionAbortDoesNotLockSpellOut()
    {
        var caster = new SpellCaster(new StubDriver());
        var card = new SpellCard("Lightning", 845, 665, 5, Selected: false);
        var target = new Recommendation("Lightning", 600, 300, 0.7, "ad #1", 1);

        Assert.False(await caster.TryCastAsync(card, target, _ => null, CancellationToken.None));
        Assert.True(caster.Available(card));

        int calls = 0;
        bool cast = await caster.TryCastAsync(card, target, _ => ++calls == 1
            ? card with { Selected = true }
            : card with { Count = 4, Selected = true }, CancellationToken.None);
        Assert.True(cast);
    }

    [Fact]
    public void PipelineRespectsConfiguredMaxGapForLiveCombat()
    {
        var ai = new TacticalPipeline(maxGapMs: 7000);
        Detection[] items = [Box(300), Box(360), Box(420)];
        Assert.Empty(ai.Observe(items, 0).Recommendations);
        Assert.NotEmpty(ai.Observe(items, 5100).Recommendations);
        Assert.Empty(ai.Observe(items, 12200).Recommendations);
    }

    [Fact]
    public void BorderDetectionDoesNotShadowCastableInnerTarget()
    {
        var ai = new TacticalPipeline();
        Detection[] items = [Box(194, 0.95f, "ad"), Box(500, 0.75f, "ad")];
        ai.Observe(items, 0);
        var state = ai.Observe(items, 200);
        var lightning = Assert.Single(state.Recommendations, r => r.Spell == "Lightning");
        Assert.InRange(lightning.X, 240, 1040);
        Assert.InRange(lightning.Y, 130, 510);
    }

    [Fact]
    public async Task TacticalCombatDisablesSafelyIfPreCastDetectThrows()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        using var detector = new ScreenDetector(Path.Combine(root, "assets/templates"), .82);
        using var digits = new CocDigitReader(Path.Combine(root, "assets/digits"));
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        using var cardImg = Cv2.ImRead(Path.Combine(root, "tests/Clara.Tests/Vision/Fixtures/selected-lightning-live.png"));
        using var cardRegion = new Mat(frame, new Rect(845 - 40, 615, 80, 105));
        cardImg.CopyTo(cardRegion);
        using var surrender = Cv2.ImRead(Path.Combine(root, "assets/templates/surrender_btn.png"));
        using var btnRegion = new Mat(frame, new Rect(90, 520, surrender.Cols, surrender.Rows));
        surrender.CopyTo(btnRegion);

        int calls = 0;
        var combat = new TacticalCombat(_ =>
        {
            if (++calls == 3) throw new InvalidOperationException("ONNX runtime failure");
            return [Box(500, 0.9f, "ad")];
        }, detector, digits, new StaticFrameDriver(frame), castSpells: true);

        await combat.ObserveAsync(frame, CancellationToken.None);
        await combat.ObserveAsync(frame, CancellationToken.None);
        Assert.Equal(3, calls);
        await combat.ObserveAsync(frame, CancellationToken.None);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void ZapQuakeTargetsAirDefenseWithEarthquakeAndRotatesAfterPerTargetCap()
    {
        var ai = new TacticalPipeline();
        Detection[] ads = [Box(400, 0.90f, "ad"), Box(700, 0.80f, "ad")];
        ai.Observe(ads, 0);

        var initial = ai.Observe(ads, 200);
        var eq = Assert.Single(initial.Recommendations, r => r.Spell == "Earthquake");
        var zap = Assert.Single(initial.Recommendations, r => r.Spell == "Lightning");
        Assert.Equal(421, eq.X);
        Assert.Equal(421, zap.X);

        var history = new List<(string Spell, Point Location)>
        {
            ("Earthquake", new Point(421, 321)),
            ("Lightning", new Point(421, 321)),
            ("Lightning", new Point(421, 321))
        };
        var next = ai.Observe(ads, 400, (spell, pt) => TacticalCombat.CanTargetLocation(history, spell, pt));
        var nextEq = Assert.Single(next.Recommendations, r => r.Spell == "Earthquake");
        var nextZap = Assert.Single(next.Recommendations, r => r.Spell == "Lightning");
        Assert.Equal(721, nextEq.X);
        Assert.Equal(721, nextZap.X);
    }

    [Fact]
    public void CanTargetLocationEnforcesOneEarthquakeAndTwoLightningsPerAirDefense()
    {
        var ad1 = new Point(420, 320);
        var ad2 = new Point(700, 320);
        var history = new List<(string Spell, Point Location)>();

        Assert.True(TacticalCombat.CanTargetLocation(history, "Earthquake", ad1));
        history.Add(("Earthquake", ad1));
        Assert.False(TacticalCombat.CanTargetLocation(history, "Earthquake", new Point(430, 325)));
        Assert.True(TacticalCombat.CanTargetLocation(history, "Earthquake", ad2));

        Assert.True(TacticalCombat.CanTargetLocation(history, "Lightning", ad1));
        history.Add(("Lightning", ad1));
        Assert.True(TacticalCombat.CanTargetLocation(history, "Lightning", new Point(425, 318)));
        history.Add(("Lightning", ad1));
        Assert.False(TacticalCombat.CanTargetLocation(history, "Lightning", new Point(422, 322)));
        Assert.True(TacticalCombat.CanTargetLocation(history, "Lightning", ad2));
    }

    private sealed class StaticFrameDriver(Mat frame) : IDeviceDriver
    {
        public Mat CaptureFrame() => frame.Clone();
        public Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SwipeAsync(Point2D fromCanonical, Point2D toCanonical, int durationMs, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ZoomOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendEscapeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
