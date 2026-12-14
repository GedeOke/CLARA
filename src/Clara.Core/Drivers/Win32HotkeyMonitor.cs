using Clara.Core.Logging;

namespace Clara.Core.Drivers;

public sealed class Win32HotkeyMonitor : IDisposable
{
    private const int HotkeyId = 0xAF10;
    private readonly Action _onTriggered;
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread? _thread;
    private uint _threadId;
    private bool _registered;
    private bool _disposed;

    public Win32HotkeyMonitor(Action onTriggered)
    {
        _onTriggered = onTriggered;
    }

    public bool IsRegistered => _registered;

    public void Start()
    {
        if (!OperatingSystem.IsWindows() || _thread is not null)
        {
            return;
        }

        _thread = new Thread(PumpLoop)
        {
            IsBackground = true,
            Name = "Clara-F10-KillSwitch"
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            Win32Native.PostThreadMessage(_threadId, Win32Native.WmQuit, nint.Zero, nint.Zero);
        }

        _thread?.Join(TimeSpan.FromSeconds(1));
        _ready.Dispose();
    }

    private void PumpLoop()
    {
        _threadId = Win32Native.GetCurrentThreadId();
        _registered = Win32Native.RegisterHotKey(
            nint.Zero,
            HotkeyId,
            Win32Native.ModNoRepeat,
            Win32Native.VkF10);
        _ready.Set();
        ClaraLog.Info("HotkeyMonitor", "RegisterF10", ("registered", _registered), ("threadId", _threadId));

        if (!_registered)
        {
            ClaraLog.Warn("HotkeyMonitor", "RegisterF10Failed", ("hint", "Another process may hold global F10; Ctrl+C remains active"));
            return;
        }

        try
        {
            while (Win32Native.GetMessage(out var msg, nint.Zero, 0, 0) > 0)
            {
                if (msg.Message == Win32Native.WmHotkey && (int)msg.WParam == HotkeyId)
                {
                    ClaraLog.Warn("HotkeyMonitor", "F10Triggered", ("action", "Cancelling farming loop"));
                    _onTriggered();
                }
            }
        }
        finally
        {
            Win32Native.UnregisterHotKey(nint.Zero, HotkeyId);
        }
    }
}
