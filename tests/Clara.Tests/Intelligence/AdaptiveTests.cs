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
    public void NearbyTroopsBreakThreatTie()
    {
        var pipeline = new TacticalPipeline();
        Detection[] threats = [At("inferno",360,250),At("inferno",880,250)];
        pipeline.Observe(threats, 1);
        var result = pipeline.Observe(threats, 200, troops: [new Point(850,230)]);
        Assert.Equal(880, result.Recommendations.Single(r => r.Spell == "Freeze").X);
    }
}
