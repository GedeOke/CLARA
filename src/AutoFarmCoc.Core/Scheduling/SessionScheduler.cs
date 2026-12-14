using AutoFarmCoc.Core.Config;

namespace AutoFarmCoc.Core.Scheduling;

public readonly record struct SessionStatus(
    bool IsOnBreak,
    DateTimeOffset PhaseEndsAt,
    TimeSpan RemainingInPhase);

public sealed class SessionScheduler
{
    private readonly SessionConfig _config;
    private readonly Random _random;
    private bool _isOnBreak;
    private DateTimeOffset _phaseEndsAt;

    public SessionScheduler(SessionConfig config, Random? random = null, DateTimeOffset? initialTime = null)
    {
        _config = config;
        _random = random ?? Random.Shared;
        var now = initialTime ?? DateTimeOffset.UtcNow;
        _isOnBreak = false;
        _phaseEndsAt = now.AddMinutes(SampleMinutes(_config.MinActiveMinutes, _config.MaxActiveMinutes));
    }

    public SessionStatus Evaluate(DateTimeOffset now)
    {
        while (now >= _phaseEndsAt)
        {
            if (!_isOnBreak && _config.MaxBreakMinutes > 0)
            {
                _isOnBreak = true;
                _phaseEndsAt = now.AddMinutes(SampleMinutes(_config.MinBreakMinutes, _config.MaxBreakMinutes));
            }
            else
            {
                _isOnBreak = false;
                _phaseEndsAt = now.AddMinutes(SampleMinutes(_config.MinActiveMinutes, _config.MaxActiveMinutes));
            }
        }

        return new SessionStatus(_isOnBreak, _phaseEndsAt, _phaseEndsAt - now);
    }

    private double SampleMinutes(int minMinutes, int maxMinutes)
    {
        if (minMinutes >= maxMinutes)
        {
            return minMinutes;
        }

        return minMinutes + (_random.NextDouble() * (maxMinutes - minMinutes));
    }
}
