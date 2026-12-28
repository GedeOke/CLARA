using Clara.Core.Drivers;
using Clara.Core.Automation;
using Clara.Core.Primitives;

namespace Clara.Tests.Drivers;

public class BackgroundTests
{
    private static readonly Rect2D Bounds = new(-1200, 80, 960, 540);

    [Fact]
    public async Task ClickUsesClientCoordinatesAndWheelUsesSignedDesktopCoordinates()
    {
        List<(uint, nuint, nint)> sent = [];
        var input = new WindowInput((m,w,l) => sent.Add((m,w,l)));
        await input.DragAsync(new(480,270), new(480,270), 1, default);
        Assert.Equal(new uint[] {0x200,0x201,0x202},sent.Select(x=>x.Item1));
        Assert.All(sent, m => Assert.Equal((nint)((270<<16)|480), m.Item3));
        input.Wheel(Bounds);
        Assert.Equal((nint)((350<<16)|(-720 & 65535)),sent.Last().Item3);
        Assert.Equal((nuint)0xff880000u,sent.Last().Item2);
    }

    [Fact]
    public async Task CancellationReleasesOnlyTheTargetWindow()
    {
        using var cancel = new CancellationTokenSource();
        List<uint> sent = [];
        var input = new WindowInput((m,w,l) => { sent.Add(m); if(m==0x201) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => input.DragAsync(new(200,100),new(500,300),350,cancel.Token));
        Assert.Equal(new uint[] {0x200,0x201,0x202},sent);
    }

    [Fact]
    public void WatchdogDoesNotKeepSendingEscape()
    {
        var guard = new BackgroundProgress();
        guard.Check(EngineStepOutcome.WatchdogRecoveryTriggered);
        guard.Check(EngineStepOutcome.UnknownScreenWaiting);
        Assert.Throws<InvalidOperationException>(() => guard.Check(EngineStepOutcome.WatchdogRecoveryTriggered));
    }

    [Fact]
    public void RepeatedUnconfirmedActionsStopWithoutSwitchingDriver()
    {
        var guard = new BackgroundProgress();
        guard.Check(EngineStepOutcome.OpeningAttackMenu);
        guard.Check(EngineStepOutcome.OpeningAttackMenu);
        Assert.Throws<InvalidOperationException>(()=>guard.Check(EngineStepOutcome.OpeningAttackMenu));
    }
}
