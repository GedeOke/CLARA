using Clara.Core.Automation;
using Clara.Core.Drivers;
using Clara.Core.Primitives;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public record SpellCard(string Name, int X, int Y, int Count);

public static class SpellBar
{
    private static readonly string[] Names = ["Earthquake","Lightning","Freeze","Rage"];

    public static IEnumerable<SpellCard> Read(Mat frame, ScreenDetector screens, CocDigitReader digits)
    {
        foreach (var name in Names)
        {
            var template = $"spell_{name.ToLowerInvariant()}.png";
            if (!screens.TryFindTemplate(frame,template,out var hit,new Rect2D(700,614,470,100)) ||
                hit.Confidence < .92) continue;
            var center = hit.Bounds.Center;
            var slot = new Rect2D(center.X-35,626,70,86);
            if (AutoFarmEngine.IsArmySlotGreyedOut(frame,slot)) continue;
            if (DeploymentVision.Count(frame,slot,digits) is int count && count is > 0 and <= 12)
                yield return new SpellCard(name,center.X,center.Y,count);
        }
    }

    public static Recommendation[] Plan(TacticalState state, SpellCard[] cards)
    {
        var plans = state.Recommendations.Where(r => cards.Any(c => c.Name == r.Spell)).ToList();
        // With no troop detector, Rage can only be a low-priority estimate near the observed perimeter.
        var stable = state.Tracks.Where(t => TacticalPipeline.KnownBuilding(t.Item.Label) && t.StrongHits >= 2 && t.Item.Confidence >= .6f).ToArray();
        if (stable.Length >= 3)
        {
            var center = stable.Average(t => t.Item.Center.X);
            foreach (var card in cards.Where(c => plans.All(p => p.Spell != c.Name)))
            {
                var pool = card.Name == "Rage"
                    ? stable.OrderByDescending(t => Math.Abs(t.Item.Center.X-center)).Take(3)
                    : stable.OrderByDescending(t => t.Item.Confidence).Take(5);
                var candidates = pool.ToArray();
                var pick = candidates[(int)((uint)stable[0].Hits % candidates.Length)];
                var point = pick.Item.Center;
                plans.Add(new Recommendation(card.Name,point.X,point.Y,.3,"Fallback on stable building"));
            }
        }
        return plans.ToArray();
    }
}

public sealed class SpellCaster(IDeviceDriver driver)
{
    private readonly Dictionary<string,int> _remaining = [];
    public void Reset() => _remaining.Clear();

    public async Task<bool> TryCastAsync(SpellCard card, Recommendation target, Func<Mat,SpellCard?> read,
        CancellationToken ct)
    {
        if (!double.IsFinite(target.Score) || target.Score < .45 || card.Name != target.Spell || card.Count is <= 0 or > 12 ||
            card.X is < 700 or > 1170 || card.Y is < 620 or > 710 ||
            target.X is < 240 or > 1040 || target.Y is < 130 or > 510 ||
            (_remaining.TryGetValue(card.Name,out int expected) && expected != card.Count))
            return false;

        // Block until the UI confirms that exactly one spell was consumed.
        _remaining[card.Name] = 0;
        if (card.Y > 662) await driver.TapAsync(new Point2D(card.X,card.Y),ct);
        await driver.DelayAsync(220,ct);
        using var selected = driver.CaptureFrame();
        var ready = read(selected);
        if (ready == null || ready.Y is < 651 or > 662 || ready.Name != card.Name || ready.Count != card.Count ||
            Math.Abs(ready.X-card.X) > 8) return false;
        await driver.TapAsync(new Point2D(target.X,target.Y),ct);
        await driver.DelayAsync(450,ct);
        using var after = driver.CaptureFrame();
        var debit = read(after);
        if (debit == null || debit.Name != card.Name || debit.Count != card.Count - 1 ||
            Math.Abs(debit.X-card.X) > 8) return false;
        _remaining[card.Name] = debit.Count;
        return true;
    }

    public bool Available(SpellCard card) => !_remaining.TryGetValue(card.Name,out int expected) || expected == card.Count;
}
