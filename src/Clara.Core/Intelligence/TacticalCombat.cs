using Clara.Core.Drivers;
using Clara.Core.Logging;
using Clara.Core.Vision;
using OpenCvSharp;

namespace Clara.Core.Intelligence;

public sealed class TacticalCombat(Func<Mat, IReadOnlyList<Detection>> detect, ScreenDetector screens, CocDigitReader digits,
    IDeviceDriver driver, bool castSpells)
{
    public TacticalCombat(VillageDetector model, ScreenDetector screens, CocDigitReader digits,
        IDeviceDriver driver, bool castSpells)
        : this(model.Detect, screens, digits, driver, castSpells) { }

    private readonly TacticalObserver _observer = new(detect, maxGapMs: 7000);
    private readonly SpellCaster _caster = new(driver);
    private readonly List<(string Spell, Point Location)> _castHistory = [];
    private readonly Dictionary<string, Point> _pendingTargets = [];
    private bool _disabled;
    public ReviewQueue? Reviews { get; init; }

    public IReadOnlyList<Detection> Scout(Mat frame)
    {
        if (_disabled) return [];
        try { return detect(frame); }
        catch (Exception ex)
        {
            ClaraLog.Error("TacticalCombat", "ScoutFailed", ex);
            return [];
        }
    }

    public static bool CanTargetLocation(IReadOnlyList<(string Spell, Point Location)> history, string spell, Point point)
    {
        var limit = spell switch
        {
            "Earthquake" => 1,
            "Lightning" => 2,
            _ => int.MaxValue
        };
        if (limit == int.MaxValue) return true;
        var hits = history.Count(h => h.Spell == spell && h.Location.DistanceTo(point) <= 50);
        return hits < limit;
    }

    public static bool StillPresent(Detection original, IReadOnlyList<Detection> latest, long ageMs) =>
        ageMs is >= 0 and <= 1800 && latest.Any(d => d.Label == original.Label &&
            d.Confidence >= .55f && Detection.IoU(original.Box,d.Box) >= .5 &&
            d.Box.Contains(original.Center));

    public void Transition(GameScreen screen)
    {
        if (screen != GameScreen.ActiveCombat) _observer.Reset();
        if (screen is GameScreen.HomeVillage or GameScreen.EnemyBaseScout)
        {
            _caster.Reset();
            _castHistory.Clear();
            _pendingTargets.Clear();
        }
    }

    public async Task ObserveAsync(Mat frame, CancellationToken ct, bool observeOnly = false)
    {
        if (_disabled) return;
        long started = Environment.TickCount64;
        TacticalState state;
        SpellCard[] cards;
        try
        {
            state = _observer.Analyze(frame, GameScreen.ActiveCombat, Environment.TickCount64,
                (spell, point) => CanTargetLocation(_castHistory, spell, point), AttackPlanner.HealthBars(frame));
            cards = SpellBar.Read(frame, screens, digits).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _disabled = true;
            ClaraLog.Error("TacticalCombat","AnalysisDisabled",ex);
            return;
        }

        // Popups may hide the first post-cast frame. Confirm on a later frame of this raid.
        var zeros = _caster.Pending.Where(c => SpellBar.IsSpent(frame,c,screens,digits))
            .Select(c => c with { Count = 0 }).ToArray();
        foreach (var previous in _caster.Reconcile(cards.Concat(zeros)))
        {
            if (_pendingTargets.Remove(previous.Name, out var loc))
                _castHistory.Add((previous.Name, loc));
            ClaraLog.Info("TacticalCombat","SpellConfirmedLater",("name",previous.Name),
                ("before",previous.Count),("after",previous.Count - 1));
        }
        var plans = SpellBar.Plan(state,cards);
        ClaraLog.Info("TacticalCombat","Observed",("objects",state.Tracks.Length),
            ("clusters",state.Clusters.Length),("plans",string.Join(", ", plans.Select(p => $"{p.Spell} {p.Score:F2}"))));
        if (!castSpells || observeOnly) return;

        foreach (var plan in plans)
        {
            if (plan.Score < .45 || plan.TrackId == null || Environment.TickCount64 - started > 700) continue;
            var original = state.Tracks.First(t => t.Id == plan.TrackId).Item;
            var card = cards.First(c => c.Name == plan.Spell);
            if (!_caster.Available(card) || plan.X is < 240 or > 1040 || plan.Y is < 130 or > 510) continue;
            bool selecting = true;
            using var evidence = new Mat();
            SpellCard? Read(Mat capture)
            {
                if (Reviews != null) capture.CopyTo(evidence);
                if (screens.Detect(capture).Screen != GameScreen.ActiveCombat) return null;
                if (selecting)
                {
                    selecting = false;
                    if (!StillPresent(original, detect(capture), Environment.TickCount64 - started))
                        return null;
                }
                var current = SpellBar.Read(capture,screens,digits).FirstOrDefault(c => c.Name == card.Name);
                if (current != null || card.Count != 1) return current;
                return SpellBar.IsSpent(capture,card,screens,digits) ? card with { Count = 0 } : null;
            }

            bool verified;
            try
            {
                verified = await _caster.TryCastAsync(card,plan,Read,ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _disabled = true;
                ClaraLog.Error("TacticalCombat","AnalysisDisabled",ex);
                return;
            }
            if (!evidence.Empty())
                Reviews?.Save($"spell-{card.Name}-{(verified ? "confirmed" : "unverified")}", frame,
                    new Clara.Core.Primitives.Rect2D(card.X - 45, 610, 90, 110), evidence);
            if (verified)
            {
                _pendingTargets.Remove(card.Name);
                _castHistory.Add((card.Name, new Point(plan.X, plan.Y)));
            }
            else if (_caster.Pending.Any(c => c.Name == card.Name))
            {
                _pendingTargets[card.Name] = new Point(plan.X, plan.Y);
            }
            ClaraLog.Info("TacticalCombat","SpellAttempt",("name",card.Name),("before",card.Count),
                ("verified",verified),("after",verified ? card.Count - 1 : (int?)null),("x",plan.X),("y",plan.Y),("reason",plan.Evidence));
            break;
        }
    }
}
