using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Clara.Core.Config;
using Clara.Core.Humanizer;
using Clara.Core.Logging;
using Clara.Core.Primitives;
using OpenCvSharp;

namespace Clara.Core.Drivers;

public readonly record struct GameWindowInfo(
    nint Handle,
    string Title,
    Rect2D ClientScreenBounds);

public sealed class Win32GpgDriver : IDeviceDriver
{
    private readonly BotConfig _config;
    private readonly InputHumanizer _humanizer;

    public Win32GpgDriver(BotConfig config, InputHumanizer? humanizer = null)
    {
        _config = config;
        _humanizer = humanizer ?? new InputHumanizer();
        TryEnableDpiAwareness();
    }

    public static void TryEnableDpiAwareness()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var ok = Win32Native.SetProcessDpiAwarenessContext(Win32Native.DpiAwarenessContextPerMonitorAwareV2);
            ClaraLog.Debug("Win32GpgDriver", "DpiAwareness", ("perMonitorV2Set", ok));
        }
        catch (Exception ex)
        {
            ClaraLog.Debug("Win32GpgDriver", "DpiAwarenessLocked", ("reason", ex.Message));
        }
    }

    private static readonly HashSet<string> ExcludedHostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Antigravity", "Code", "devenv", "rider64", "brave", "chrome", "msedge", "firefox", "opera"
    };

    public bool Background { get; init; }
    private nint _attached;
    private BackgroundWindow? _surface;

    public GameWindowInfo FindWindowOrThrow() => FindWindowOrThrow(!Background);

    private GameWindowInfo FindWindowOrThrow(bool restoreWindow)
    {
        var info = TryFindWindow(_config.WindowTitle, _config.PreferredProcessName, out var visibleTitlesSample, restoreWindow);
        if (info is null)
        {
            var ex = new InvalidOperationException(
                $"Window containing '{_config.WindowTitle}' (process '{_config.PreferredProcessName}') not found. Open Clash of Clans on Google Play Games PC in windowed mode.");
            ClaraLog.Error(
                "Win32GpgDriver",
                "WindowNotFound",
                ex,
                ("expectedTitle", _config.WindowTitle),
                ("preferredProcess", _config.PreferredProcessName),
                ("visibleWindowsSample", string.Join("; ", visibleTitlesSample)));
            throw ex;
        }

        if (Background)
        {
            if (!ResolveProcessName(info.Value.Handle).Equals("crosvm", StringComparison.OrdinalIgnoreCase) ||
                (_attached != 0 && _attached != info.Value.Handle))
                throw new InvalidOperationException("Background game window changed. Input stopped.");
            _attached = info.Value.Handle;
            _surface ??= new BackgroundWindow(info.Value);
        }
        return info.Value;
    }

    public static GameWindowInfo? TryFindWindow(string titleSubstring) =>
        TryFindWindow(titleSubstring, preferredProcessName: "crosvm", out _);

    public static GameWindowInfo? TryFindWindow(
        string titleSubstring,
        string? preferredProcessName,
        out List<string> visibleTitlesSample,
        bool restoreWindow = true)
    {
        var sample = new List<string>();
        visibleTitlesSample = sample;

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        GameWindowInfo? preferredMatch = null;
        GameWindowInfo? fallbackMatch = null;

        Win32Native.EnumWindows((hWnd, _) =>
        {
            if (!Win32Native.IsWindowVisible(hWnd))
            {
                return true;
            }

            var length = Win32Native.GetWindowTextLength(hWnd);
            if (length <= 0)
            {
                return true;
            }

            var sb = new StringBuilder(length + 1);
            Win32Native.GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();

            var procName = ResolveProcessName(hWnd);
            if (sample.Count < 14 && !string.IsNullOrWhiteSpace(title))
            {
                sample.Add($"{procName}:{title}");
            }

            if (!title.Contains(titleSubstring, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (ExcludedHostProcesses.Contains(procName))
            {
                return true;
            }

            if (Win32Native.IsIconic(hWnd))
            {
                if (!restoreWindow) return true;
                Win32Native.ShowWindow(hWnd, Win32Native.SwRestore);
                ClaraLog.Info("Win32GpgDriver", "WindowRestoredFromMinimized", ("title", title), ("proc", procName));
            }

            if (!TryGetClientScreenBounds(hWnd, out var bounds) || bounds.Width < 320 || bounds.Height < 240)
            {
                return true;
            }

            var candidate = new GameWindowInfo(hWnd, title, bounds);
            if (!string.IsNullOrWhiteSpace(preferredProcessName) &&
                procName.Equals(preferredProcessName, StringComparison.OrdinalIgnoreCase))
            {
                preferredMatch = candidate;
                return false;
            }

            fallbackMatch ??= candidate;
            return true;
        }, nint.Zero);

        var matched = preferredMatch ?? fallbackMatch;
        if (matched is { } m)
        {
            ClaraLog.Debug(
                "Win32GpgDriver",
                "WindowMatched",
                ("hwnd", $"0x{m.Handle:X}"),
                ("title", m.Title),
                ("preferredHit", preferredMatch is not null),
                ("clientX", m.ClientScreenBounds.X),
                ("clientY", m.ClientScreenBounds.Y),
                ("clientW", m.ClientScreenBounds.Width),
                ("clientH", m.ClientScreenBounds.Height));
        }

        return matched;
    }

    private static string ResolveProcessName(nint hWnd)
    {
        try
        {
            Win32Native.GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0)
            {
                return "unknown";
            }

            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return "unknown";
        }
    }

    private static void ForceForegroundWindow(nint hWnd)
    {
        var fg = Win32Native.GetForegroundWindow();
        if (fg == hWnd)
        {
            return;
        }

        // Windows 11 blocks SetForegroundWindow from background callers unless thread input is attached.
        var fgThread = Win32Native.GetWindowThreadProcessId(fg, out _);
        var curThread = Win32Native.GetCurrentThreadId();
        Win32Native.keybd_event(0x12, 0, 0, nuint.Zero);
        Win32Native.keybd_event(0x12, 0, Win32Native.KeyEventFKeyUp, nuint.Zero);

        if (fgThread != 0 && fgThread != curThread)
        {
            Win32Native.AttachThreadInput(curThread, fgThread, true);
        }

        Win32Native.BringWindowToTop(hWnd);
        Win32Native.SetForegroundWindow(hWnd);

        if (fgThread != 0 && fgThread != curThread)
        {
            Win32Native.AttachThreadInput(curThread, fgThread, false);
        }
    }

    public Action<Mat>? FrameRecorder { get; init; }

    public Mat CaptureFrame()
    {
        var frame = CaptureFrame(!Background);
        try
        {
            FrameRecorder?.Invoke(frame);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }
    public Mat CapturePassiveFrame() => CaptureFrame(false);

    private unsafe Mat CaptureFrame(bool allowForeground)
    {
        var window = FindWindowOrThrow(allowForeground);
        var width = window.ClientScreenBounds.Width;
        var height = window.ClientScreenBounds.Height;

        var screenDc = Win32Native.GetDC(nint.Zero);
        var memDc = Win32Native.CreateCompatibleDC(screenDc);
        nint dib = nint.Zero;
        nint oldObj = nint.Zero;

        try
        {
            var bmi = new Win32Native.BitmapInfo
            {
                BmiHeader = new Win32Native.BitmapInfoHeader
                {
                    BiSize = (uint)Marshal.SizeOf<Win32Native.BitmapInfoHeader>(),
                    BiWidth = width,
                    // Negative height creates a top-down DIB matching OpenCV row order.
                    BiHeight = -height,
                    BiPlanes = 1,
                    BiBitCount = 32,
                    BiCompression = 0
                }
            };

            dib = Win32Native.CreateDIBSection(screenDc, ref bmi, 0, out var bitsPtr, nint.Zero, 0);
            if (dib == nint.Zero || bitsPtr == nint.Zero)
            {
                throw new InvalidOperationException("CreateDIBSection failed while capturing game window.");
            }

            oldObj = Win32Native.SelectObject(memDc, dib);
            if (!Win32Native.PrintWindow(window.Handle, memDc, Win32Native.PwRenderFullContent) && !allowForeground)
                throw new InvalidOperationException("Passive window capture failed. No desktop fallback.");

            using var rawBgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, bitsPtr);
            using var bgr = new Mat();
            Cv2.CvtColor(rawBgra, bgr, ColorConversionCodes.BGRA2BGR);

            // Hardware-accelerated surfaces occasionally render black on PrintWindow; fallback to desktop BitBlt.
            var captureMethod = "PrintWindow";
            var mean = Cv2.Mean(bgr);
            var meanSum = mean.Val0 + mean.Val1 + mean.Val2;
            if (meanSum < 3.0)
            {
                if (!allowForeground)
                    throw new InvalidOperationException("Passive capture returned a black frame. Window focus was left unchanged.");
                captureMethod = "BitBltFallback";
                ForceForegroundWindow(window.Handle);
                Win32Native.BitBlt(
                    memDc,
                    0,
                    0,
                    width,
                    height,
                    screenDc,
                    window.ClientScreenBounds.X,
                    window.ClientScreenBounds.Y,
                    Win32Native.SrcCopy);
                Cv2.CvtColor(rawBgra, bgr, ColorConversionCodes.BGRA2BGR);
                mean = Cv2.Mean(bgr);
                meanSum = mean.Val0 + mean.Val1 + mean.Val2;
            }

            ClaraLog.Debug(
                "Win32GpgDriver",
                "CaptureFrame",
                ("method", captureMethod),
                ("clientW", width),
                ("clientH", height),
                ("meanBgrSum", meanSum));

            if (width == _config.CanonicalWidth && height == _config.CanonicalHeight)
            {
                return bgr.Clone();
            }

            var normalized = new Mat();
            Cv2.Resize(
                bgr,
                normalized,
                new Size(_config.CanonicalWidth, _config.CanonicalHeight),
                0,
                0,
                InterpolationFlags.Area);
            return normalized;
        }
        finally
        {
            if (oldObj != nint.Zero)
            {
                Win32Native.SelectObject(memDc, oldObj);
            }

            if (dib != nint.Zero)
            {
                Win32Native.DeleteObject(dib);
            }

            if (memDc != nint.Zero)
            {
                Win32Native.DeleteDC(memDc);
            }

            if (screenDc != nint.Zero)
            {
                Win32Native.ReleaseDC(nint.Zero, screenDc);
            }
        }
    }

    private Point2D BackgroundPoint(GameWindowInfo window, Point2D canonical) =>
        _surface!.Client(CoordinateMapper.ToScreenPoint(canonical, _config.CanonicalWidth,
            _config.CanonicalHeight, window.ClientScreenBounds));

    public async Task TapAsync(Point2D canonicalPoint, CancellationToken cancellationToken = default)
    {
        var window = FindWindowOrThrow();
        if (Background)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var point = BackgroundPoint(window, canonicalPoint);
            await new WindowInput(_surface!.Send).DragAsync(point, point, _humanizer.NextDelayMs(42, 70), cancellationToken);
            ClaraLog.Debug("Win32GpgDriver", "BackgroundTap", ("x", point.X), ("y", point.Y));
            return;
        }
        ForceForegroundWindow(window.Handle);

        var screenPoint = CoordinateMapper.ToScreenPoint(
            canonicalPoint,
            _config.CanonicalWidth,
            _config.CanonicalHeight,
            window.ClientScreenBounds);

        Win32Native.SetCursorPos(screenPoint.X, screenPoint.Y);
        await Task.Delay(_humanizer.NextDelayMs(18, 40), cancellationToken);

        SendMouseFlags(Win32Native.MouseEventFLeftDown);
        await Task.Delay(_humanizer.NextDelayMs(42, 88), cancellationToken);
        SendMouseFlags(Win32Native.MouseEventFLeftUp);

        ClaraLog.Debug(
            "Win32GpgDriver",
            "Tap",
            ("normX", canonicalPoint.X),
            ("normY", canonicalPoint.Y),
            ("screenX", screenPoint.X),
            ("screenY", screenPoint.Y));
    }

    public async Task SwipeAsync(
        Point2D fromCanonical,
        Point2D toCanonical,
        int durationMs,
        CancellationToken cancellationToken = default)
    {
        var window = FindWindowOrThrow();
        if (Background)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await new WindowInput(_surface!.Send).DragAsync(BackgroundPoint(window, fromCanonical),
                BackgroundPoint(window, toCanonical), durationMs, cancellationToken);
            return;
        }
        ForceForegroundWindow(window.Handle);

        var start = CoordinateMapper.ToScreenPoint(
            fromCanonical,
            _config.CanonicalWidth,
            _config.CanonicalHeight,
            window.ClientScreenBounds);
        var end = CoordinateMapper.ToScreenPoint(
            toCanonical,
            _config.CanonicalWidth,
            _config.CanonicalHeight,
            window.ClientScreenBounds);

        Win32Native.SetCursorPos(start.X, start.Y);
        await Task.Delay(25, cancellationToken);
        SendMouseFlags(Win32Native.MouseEventFLeftDown);

        var steps = Math.Max(6, durationMs / 20);
        var stepDelay = Math.Max(10, durationMs / steps);
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var curX = (int)Math.Round(start.X + ((end.X - start.X) * t));
            var curY = (int)Math.Round(start.Y + ((end.Y - start.Y) * t));
            Win32Native.SetCursorPos(curX, curY);
            await Task.Delay(stepDelay, cancellationToken);
        }

        SendMouseFlags(Win32Native.MouseEventFLeftUp);
        ClaraLog.Debug(
            "Win32GpgDriver",
            "Swipe",
            ("from", $"{fromCanonical.X},{fromCanonical.Y}"),
            ("to", $"{toCanonical.X},{toCanonical.Y}"),
            ("durationMs", durationMs));
    }

    public async Task ZoomOutAsync(CancellationToken cancellationToken = default)
    {
        var window = FindWindowOrThrow();
        if (Background)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = new WindowInput(_surface!.Send);
            for (int i = 0; i < 10; i++)
            {
                input.Wheel(window.ClientScreenBounds);
                await Task.Delay(40, cancellationToken);
            }
            return;
        }
        ForceForegroundWindow(window.Handle);

        var center = CoordinateMapper.ToScreenPoint(
            new Point2D(_config.CanonicalWidth / 2, _config.CanonicalHeight / 2),
            _config.CanonicalWidth,
            _config.CanonicalHeight,
            window.ClientScreenBounds);

        Win32Native.SetCursorPos(center.X, center.Y);
        await Task.Delay(30, cancellationToken);

        for (var i = 0; i < 10; i++)
        {
            SendMouseFlags(Win32Native.MouseEventFWheel, wheelDelta: -120);
            await Task.Delay(_humanizer.NextDelayMs(30, 55), cancellationToken);
        }

        ClaraLog.Debug("Win32GpgDriver", "ZoomOut", ("screenX", center.X), ("screenY", center.Y), ("ticks", 10));
    }

    public async Task SendEscapeAsync(CancellationToken cancellationToken = default)
    {
        var window = FindWindowOrThrow();
        if (Background)
        {
            cancellationToken.ThrowIfCancellationRequested();
            new WindowInput(_surface!.Send).Escape();
            return;
        }
        ForceForegroundWindow(window.Handle);
        await Task.Delay(30, cancellationToken);

        var down = new Win32Native.Input
        {
            Type = Win32Native.InputKeyboard,
            U = new Win32Native.InputUnion
            {
                Ki = new Win32Native.KeybdInput { WVk = Win32Native.VkEscape }
            }
        };
        var up = new Win32Native.Input
        {
            Type = Win32Native.InputKeyboard,
            U = new Win32Native.InputUnion
            {
                Ki = new Win32Native.KeybdInput
                {
                    WVk = Win32Native.VkEscape,
                    DwFlags = Win32Native.KeyEventFKeyUp
                }
            }
        };

        Win32Native.Input[] inputs = [down, up];
        Win32Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Native.Input>());
        ClaraLog.Info("Win32GpgDriver", "SendEscape", ("hwnd", $"0x{window.Handle:X}"));
    }

    public Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default) =>
        Task.Delay(Math.Max(0, milliseconds), cancellationToken);

    private static void SendMouseFlags(uint flags, int wheelDelta = 0)
    {
        var input = new Win32Native.Input
        {
            Type = Win32Native.InputMouse,
            U = new Win32Native.InputUnion
            {
                Mi = new Win32Native.MouseInput
                {
                    DwFlags = flags,
                    MouseData = wheelDelta
                }
            }
        };

        Win32Native.Input[] inputs = [input];
        Win32Native.SendInput(1, inputs, Marshal.SizeOf<Win32Native.Input>());
    }

    internal static bool TryGetClientScreenBounds(nint hWnd, out Rect2D bounds)
    {
        bounds = default;
        if (!Win32Native.GetClientRect(hWnd, out var clientRect))
        {
            return false;
        }

        var topLeft = new Win32Native.Win32Point { X = clientRect.Left, Y = clientRect.Top };
        if (!Win32Native.ClientToScreen(hWnd, ref topLeft))
        {
            return false;
        }

        var width = clientRect.Right - clientRect.Left;
        var height = clientRect.Bottom - clientRect.Top;
        bounds = new Rect2D(topLeft.X, topLeft.Y, width, height);
        return true;
    }
}
