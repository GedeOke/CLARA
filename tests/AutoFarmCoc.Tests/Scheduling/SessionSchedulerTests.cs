using AutoFarmCoc.Core.Config;
using AutoFarmCoc.Core.Scheduling;

namespace AutoFarmCoc.Tests.Scheduling;

public sealed class SessionSchedulerTests
{
    [Fact]
    public void Evaluate_TransitionsFromActiveWindowToBreakAndBackToActive()
    {
        var config = new SessionConfig
        {
            MinActiveMinutes = 40,
            MaxActiveMinutes = 50,
            MinBreakMinutes = 15,
            MaxBreakMinutes = 20
        };
        var start = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
        var scheduler = new SessionScheduler(config, new Random(123), start);

        var initial = scheduler.Evaluate(start.AddMinutes(10));
        Assert.False(initial.IsOnBreak);
        Assert.True(initial.RemainingInPhase > TimeSpan.Zero);

        // Advance past the maximum 50-minute active session window.
        var atBreakStart = scheduler.Evaluate(start.AddMinutes(55));
        Assert.True(atBreakStart.IsOnBreak);
        Assert.InRange(atBreakStart.RemainingInPhase.TotalMinutes, 14.9, 20.1);

        // Advance past the 20-minute break ceiling; scheduler must resume a fresh active window.
        var resumed = scheduler.Evaluate(start.AddMinutes(80));
        Assert.False(resumed.IsOnBreak);
        Assert.InRange(resumed.RemainingInPhase.TotalMinutes, 39.9, 50.1);
    }
}
