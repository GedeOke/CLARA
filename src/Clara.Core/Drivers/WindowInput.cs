using System.ComponentModel;
using System.Runtime.InteropServices;
using Clara.Core.Primitives;
using Clara.Core.Automation;

namespace Clara.Core.Drivers;

public sealed class WindowInput(Action<uint, nuint, nint> send)
{
    private static nint Pack(Point2D p)
    {
        if (p.X is < short.MinValue or > short.MaxValue || p.Y is < short.MinValue or > short.MaxValue)
            throw new InvalidOperationException("Window coordinates exceed the Win32 message range.");
        return (p.Y << 16) | (p.X & 65535);
    }

    public async Task DragAsync(Point2D start, Point2D end, int duration, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var current = Pack(start);
        send(0x200, 0, current); // WM_MOUSEMOVE
        send(0x201, 1, current); // WM_LBUTTONDOWN
        try
        {
            int steps = start == end ? 1 : Math.Clamp(duration / 16, 2, 60);
            for (int i = 1; i <= steps; i++)
            {
                await Task.Delay(Math.Max(1, duration / steps), ct);
                if (start == end) continue;
                current = Pack(new Point2D(start.X + (end.X - start.X) * i / steps,
                                           start.Y + (end.Y - start.Y) * i / steps));
                send(0x200, 1, current);
            }
        }
        finally { send(0x202, 0, current); } // WM_LBUTTONUP even on F10
    }

    public void Wheel(Rect2D screenBounds) => send(0x20A, 0xff880000u, Pack(screenBounds.Center));

    public void Escape()
    {
        send(0x100, 27, 0x10001);
        send(0x101, 27, unchecked((int)0xc0010001));
    }
}

public sealed class BackgroundProgress
{
    private EngineStepOutcome? _last;
    private int _repeats;
    private bool _recovered;

    public void Check(EngineStepOutcome outcome)
    {
        if (outcome == EngineStepOutcome.UnknownScreenWaiting) return;
        if (_recovered && outcome == EngineStepOutcome.WatchdogRecoveryTriggered)
            throw new InvalidOperationException("Background watchdog could not identify the screen. Input stopped.");
        _recovered = outcome == EngineStepOutcome.WatchdogRecoveryTriggered;
        if (outcome is not (EngineStepOutcome.OpeningAttackMenu or EngineStepOutcome.StartingMatchmaking
            or EngineStepOutcome.ConfirmingArmyAttack or EngineStepOutcome.OpeningBuilderMenu
            or EngineStepOutcome.ReturnedHome or EngineStepOutcome.SurrenderedEarlyForEfficiency))
        {
            _last = null;
            return;
        }
        _repeats = outcome == _last ? _repeats + 1 : 1;
        _last = outcome;
        if (_repeats >= 3)
            throw new InvalidOperationException($"No background response to {outcome}. Stopped without foreground input.");
    }
}

internal sealed class BackgroundWindow(GameWindowInfo window)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint target, uint message, nuint wParam, nint lParam);

    private readonly nint _target = FindWindowEx(window.Handle, 0, "CROSVM_1", null);

    public Point2D Client(Point2D screen)
    {
        if (!Win32GpgDriver.TryGetClientScreenBounds(_target, out var bounds) || !bounds.Contains(screen))
            throw new InvalidOperationException("Input falls outside the game surface.");
        return new Point2D(screen.X - bounds.X, screen.Y - bounds.Y);
    }

    public void Send(uint message, nuint wParam, nint lParam)
    {
        if (_target == 0 || FindWindowEx(window.Handle, 0, "CROSVM_1", null) != _target)
            throw new InvalidOperationException("No matching Google Play Games input surface. No foreground fallback.");
        if (!PostMessage(_target, message, wParam, lParam))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
