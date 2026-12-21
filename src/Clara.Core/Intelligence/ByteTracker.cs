using OpenCvSharp;

namespace Clara.Core.Intelligence;

public record Track(int Id, Detection Item, int Hits, int StrongHits, double Dx, double Dy);

// ByteTrack-style two-pass association. Each center axis has a constant-velocity Kalman filter.
// Sizes follow the last observation. Only currently visible tracks leave the tracker.
public sealed class ByteTracker
{
    private const float High = .45f;
    private readonly List<State> _states = [];
    private int _serial;

    private sealed class Axis(double position)
    {
        public double Position = position;
        private double _velocity;
        private double _xx = 16, _xv, _vv = 9;

        public void Predict()
        {
            Position += _velocity;
            _xx += 2 * _xv + _vv + 2;
            _xv += _vv;
            _vv += 1;
        }

        public void Correct(double observation)
        {
            double residual = observation - Position, variance = _xx + 9;
            Position += _xx / variance * residual;
            _velocity += _xv / variance * residual;
            _vv -= _xv * _xv / variance;
            _xv *= 9 / variance;
            _xx *= 9 / variance;
        }
    }

    private sealed class State(int id, Detection item)
    {
        public Track Current = new(id, item, 1, 1, 0, 0);
        public int Missed;
        private readonly Axis _x = new(item.Center.X), _y = new(item.Center.Y);

        public Rect Predict()
        {
            _x.Predict();
            _y.Predict();
            var box = Current.Item.Box;
            return new Rect((int)Math.Round(_x.Position) - box.Width / 2,
                (int)Math.Round(_y.Position) - box.Height / 2, box.Width, box.Height);
        }

        public void Observe(Detection d)
        {
            _x.Correct(d.Center.X);
            _y.Correct(d.Center.Y);
            var previous = Current.Item.Center;
            var strong = d.Confidence >= High ? (Missed == 0 ? Current.StrongHits + 1 : 1) : 0;
            Current = new Track(Current.Id, d, Current.Hits + 1, strong,
                d.Center.X - previous.X, d.Center.Y - previous.Y);
            Missed = 0;
        }
    }

    public Track[] Update(IReadOnlyList<Detection> observations)
    {
        var predicted = _states.Select(s => s.Predict()).ToArray();
        var matched = new bool[_states.Count];
        var used = new bool[observations.Count];
        foreach (bool strong in new[] { true, false })
        {
            var ids = Enumerable.Range(0, _states.Count)
                .Where(i => !matched[i] && (strong || _states[i].Missed == 0)).ToArray();
            var candidates = Enumerable.Range(0, observations.Count)
                .Where(j => observations[j].Confidence >= .1f && (observations[j].Confidence >= High) == strong).ToArray();
            if (ids.Length == 0 || candidates.Length == 0) continue;
            var costs = new double[ids.Length, candidates.Length + ids.Length];
            for (int i = 0; i < ids.Length; i++)
            for (int j = 0; j < costs.GetLength(1); j++)
            {
                if (j >= candidates.Length) { costs[i,j] = strong ? .8 : .5; continue; }
                var d = observations[candidates[j]];
                costs[i,j] = d.Label == _states[ids[i]].Current.Item.Label
                    ? 1 - Detection.IoU(predicted[ids[i]], d.Box) : 2;
            }
            foreach (var (row, col) in Assign(costs))
            {
                if (col >= candidates.Length) continue;
                int i = ids[row], j = candidates[col];
                _states[i].Observe(observations[j]);
                matched[i] = used[j] = true;
            }
        }
        for (int i = 0; i < matched.Length; i++)
            if (!matched[i]) _states[i].Missed++;
        _states.RemoveAll(s => s.Missed > 3);
        for (int j = 0; j < observations.Count; j++)
            if (!used[j] && observations[j].Confidence >= High)
                _states.Add(new State(++_serial, observations[j]));
        return _states.Where(s => s.Missed == 0).Select(s => s.Current).ToArray();
    }

    // Rectangular Hungarian assignment with one extra rejection column per track.
    private static IEnumerable<(int, int)> Assign(double[,] cost)
    {
        int n = cost.GetLength(0), m = cost.GetLength(1);
        var u = new double[n + 1];
        var v = new double[m + 1];
        var owner = new int[m + 1];
        var previous = new int[m + 1];
        for (int i = 1; i <= n; i++)
        {
            owner[0] = i;
            int j = 0;
            var slack = Enumerable.Repeat(double.PositiveInfinity, m + 1).ToArray();
            var seen = new bool[m + 1];
            do
            {
                seen[j] = true;
                int row = owner[j], next = 0;
                double delta = double.PositiveInfinity;
                for (int k = 1; k <= m; k++)
                {
                    if (seen[k]) continue;
                    var value = cost[row-1,k-1] - u[row] - v[k];
                    if (value < slack[k]) { slack[k] = value; previous[k] = j; }
                    if (slack[k] < delta) { delta = slack[k]; next = k; }
                }
                for (int k = 0; k <= m; k++)
                    if (seen[k]) { u[owner[k]] += delta; v[k] -= delta; }
                    else slack[k] -= delta;
                j = next;
            } while (owner[j] != 0);
            do
            {
                int k = previous[j];
                owner[j] = owner[k];
                j = k;
            } while (j != 0);
        }
        for (int j = 1; j <= m; j++)
            if (owner[j] > 0) yield return (owner[j] - 1, j - 1);
    }
}
