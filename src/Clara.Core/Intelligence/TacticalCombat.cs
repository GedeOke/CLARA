using Clara.Core.Drivers;
using Clara.Core.Logging;
using Clara.Core.Primitives;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class TacticalCombat(VillageDetector model, ScreenDetector screens, CocDigitReader digits,
    IDeviceDriver driver, bool castSpells)
{
    private readonly TacticalObserver _observer = new(model.Detect);
    private readonly SpellCaster _caster = new(driver);
    private bool _disabled;

    public void Transition(GameScreen screen)
    {
        if (screen != GameScreen.ActiveCombat) _observer.Reset();
        if (screen is GameScreen.HomeVillage or GameScreen.EnemyBaseScout) _caster.Reset();
    }

    public async Task ObserveAsync(Mat frame, CancellationToken ct)
    {
        if (_disabled) return;
        TacticalState state;
        SpellCard[] cards;
        try
        {
            state = _observer.Analyze(frame, GameScreen.ActiveCombat, Environment.TickCount64);
            cards = SpellBar.Read(frame, screens, digits).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _disabled = true;
            ClaraLog.Error("TacticalCombat","AnalysisDisabled",ex);
            return;
        }

        var plans = SpellBar.Plan(state,cards);
        ClaraLog.Info("TacticalCombat","Observed",("objects",state.Tracks.Length),
            ("clusters",state.Clusters.Length),("plans",string.Join(", ", plans.Select(p => $"{p.Spell} {p.Score:F2}"))));
        if (!castSpells) return;

        foreach (var plan in plans)
        {
            var card = cards.First(c => c.Name == plan.Spell);
            if (!_caster.Available(card) || plan.X is < 240 or > 1040 || plan.Y is < 130 or > 510) continue;
            SpellCard? Read(Mat capture)
            {
                if (TacticalObserver.Classify(capture,screens) != GameScreen.ActiveCombat) return null;
                var current = SpellBar.Read(capture,screens,digits).FirstOrDefault(c => c.Name == card.Name);
                if (current != null || card.Count != 1) return current;
                var slot = new Rect2D(card.X - 35,626,70,86);
                return Automation.AutoFarmEngine.IsArmySlotGreyedOut(capture,slot) &&
                    DeploymentVision.Count(capture,slot,digits) == 0 ? card with { Count = 0 } : null;
            }

            bool verified = await _caster.TryCastAsync(card,plan,Read,ct);
            ClaraLog.Info("TacticalCombat","SpellAttempt",("name",card.Name),("before",card.Count),
                ("verified",verified),("x",plan.X),("y",plan.Y),("reason",plan.Evidence));
            break;
        }
    }
}
