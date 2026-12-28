using Clara.Core.Intelligence;
using Clara.Core.Config;
using Clara.Core.Matchmaking;
using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Tests.Intelligence;

public class AdaptiveTests
{
    [Fact]
    public void ReviewCapturesPairAndCropOnlyOnce()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var queue = new ReviewQueue(dir.FullName);
            using var frame = new Mat(40, 60, MatType.CV_8UC3, Scalar.Black);
            for (int i = 0; i < 2; i++)
                queue.Save("spell", frame, new Rect2D(10, 10, 20, 20), frame);
            Assert.Single(dir.GetFiles("*.json", SearchOption.AllDirectories));
            Assert.Equal(3, dir.GetFiles("*.png", SearchOption.AllDirectories).Length);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RepeatedSpellCapturesLeaveRoomForRareWallFailures()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            long tick = 0;
            var queue = new ReviewQueue(dir.FullName, () => tick);
            using var frame = new Mat(40, 60, MatType.CV_8UC3, Scalar.Black);
            for (var i = 0; i < 121; i++)
            {
                queue.Save("spell-Freeze-confirmed", frame);
                tick += 11000;
            }
            queue.Save("wall-quote", frame);
            var records = dir.GetFiles("*.json", SearchOption.AllDirectories);
            Assert.Equal(9, records.Length);
            Assert.Contains(records, r => File.ReadAllText(r.FullName).Contains("wall-quote"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void FullResourceCannotJustifyAnOtherwisePoorRaid()
    {
        var filter = new LootFilterConfig { MinGold = 600000, MinElixir = 600000, MinCombinedGoldElixir = 1300000 };
        var gold = new EnemyLoot(1500000, 50, 0);
        Assert.Equal(MatchDecisionKind.NextBase, LootEvaluator.Evaluate(gold, 0, filter, true, false).Kind);
        Assert.Equal(MatchDecisionKind.Attack, LootEvaluator.Evaluate(gold, 0, filter, false, true).Kind);
        Assert.Equal(MatchDecisionKind.Attack, LootEvaluator.Evaluate(gold, 0, filter, true, true).Kind);
    }

    private static Detection At(string name, int x, int y) => new(name, new Rect(x-10,y-10,20,20), .97f);

    [Fact]
    public void MemoryIgnoresBubblesAndInvalidatesMovedLayout()
    {
        var memory = new VillageMemory();
        Detection[] layout = [At("wall",300,300),At("storage",500,300),At("storage",720,400)];
        Assert.False(memory.Update(layout));
        Assert.False(memory.Update([..layout, At("collector",800,200)]));
        Assert.True(memory.Update(layout.Select(h => At(h.Label,h.Center.X+100,h.Center.Y)).ToArray()));
    }

    [Fact]
    public void FlankPrefersExposedStorageAndNeverAddsCoordinates()
    {
        Point2D[] points = [new(900,500), new(300,200), new(320,230)];
        Assert.Null(AttackPlanner.Choose(points, [], []));
        var side = AttackPlanner.Choose(points, [At("ad",870,450), At("inferno",910,490)], [At("storage",350,250)]);
        Assert.Equal(AttackPlanner.Side(points[1]), side);
    }

    [Fact]
    public void HealthBarsExcludeHudAndTallObjects()
    {
        using var frame = new Mat(720,1280,MatType.CV_8UC3,Scalar.Black);
        Cv2.Rectangle(frame,new Rect(540,245,22,3),new Scalar(45,210,50),-1);
        Cv2.Rectangle(frame,new Rect(240,240,22,20),new Scalar(45,210,50),-1);
        Cv2.Rectangle(frame,new Rect(240,645,22,3),new Scalar(45,210,50),-1);
        Assert.Equal(new Point(551,270), Assert.Single(AttackPlanner.HealthBars(frame)));
    }

    [Fact]
    public void CappedGoldHonorsManualAndFilterAndSkipLimit()
    {
        var filter = new LootFilterConfig { MinGold = 600000, MinElixir = 600000, MaxNextCount = 2 };
        var rich = new EnemyLoot(2000000, 100, 0);
        Assert.Equal(MatchDecisionKind.Attack, LootEvaluator.Evaluate(rich, 2, filter, true, false).Kind);
        Assert.Equal(MatchDecisionKind.NextBase, LootEvaluator.Evaluate(rich, 1,
            filter with { Mode = LootFilterMode.GoldAndElixir }, true, false).Kind);
    }

    [Fact]
    public void DarkBonusOnlyCountsWhenThereIsRoom()
    {
        var filter = new LootFilterConfig { MinDarkElixir = 5000, MaxNextCount = 40 };
        var raid = new EnemyLoot(395425,682198,7668);
        Assert.Equal(MatchDecisionKind.Attack, LootEvaluator.Evaluate(raid,0,filter).Kind);
        Assert.Equal(MatchDecisionKind.NextBase, LootEvaluator.Evaluate(raid,0,filter,darkFull:true).Kind);
        using var bar = new Mat(32,123,MatType.CV_8UC3,new Scalar(51,13,39));
        Assert.True(Clara.Core.Vision.StorageBars.DarkFull(bar,300000));
        Assert.False(Clara.Core.Vision.StorageBars.DarkFull(bar,299999));
        Cv2.Rectangle(bar,new Rect(0,0,5,32),Scalar.Black,-1);
        Assert.False(Clara.Core.Vision.StorageBars.DarkFull(bar,300000));
    }

    [Fact]
    public void NearbyTroopsBreakThreatTie()
    {
        var pipeline = new TacticalPipeline();
        Detection[] threats = [At("inferno",360,250),At("inferno",880,250)];
        pipeline.Observe(threats, 1);
        var result = pipeline.Observe(threats, 200, troops: [new Point(850,230)]);
        Assert.Equal(880, result.Recommendations.Single(r => r.Spell == "Freeze").X);
    }
}
