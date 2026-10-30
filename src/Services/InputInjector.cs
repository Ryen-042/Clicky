using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Clicky.Models;

namespace Clicky.Services;

public interface IInputInjector
{
    /// <summary>How events are injected during runs (set by the engine per run).</summary>
    InputInjectionMethod Method { get; set; }

    void Click(MouseButton button, int x, int y);
    void MoveTo(int x, int y);
    void SendPath(IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec,
        CancellationToken kill, double realTimeScale = 1.0);
    void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode,
        double fixedSpeedPxPerSec, CancellationToken kill, double realTimeScale = 1.0);
    void SendKeys(IReadOnlyList<System.Windows.Input.Key> keys, KeyMode mode, int holdMs, int gapMs,
        CancellationToken kill);

    /// <summary>Releases every key left held by <see cref="KeyMode.Down"/> rows.</summary>
    void ReleaseHeldKeys();
}

public sealed class InputInjector : IInputInjector
{
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

    private const uint XBUTTON1 = 1;
    private const uint XBUTTON2 = 2;

    private const double SliceSeconds = 0.016;

    private readonly IVirtualDesktopMetrics _desktop;
    private readonly LogService _log;

    // 0 = native syscalls usable (or not yet tried), 1 = permanently fell back to SendInput.
    private int _nativeInjectUnavailable;

    public InputInjectionMethod Method { get; set; } = InputInjectionMethod.SendInput;

    /// <summary>
    /// Raised once (on the injection thread) when the native syscall method is deemed
    /// unusable and the injector falls back to SendInput for the rest of the session, so
    /// the UI can surface the degradation instead of only logging it.
    /// </summary>
    public event Action<string>? MethodFallback;

    public InputInjector(IVirtualDesktopMetrics desktop, LogService? log = null)
    {
        _desktop = desktop;
        _log = log ?? new LogService();
    }

    public void Click(MouseButton button, int x, int y)
    {
        // Position FIRST with SetCursorPos: its coordinates are the same physical
        // screen pixels the capture hook reports (primary-origin virtual screen),
        // so it is correct across multi-monitor / negative-origin / mixed-DPI
        // layouts. SendInput's MOUSEEVENTF_ABSOLUTE|VIRTUALDESK normalized mapping
        // is notoriously ignored on such setups, which previously left the cursor
        // stuck and clicked at the current pointer position instead of (x, y).
        MoveTo(x, y);
        SendMouseButton(button, down: true);
        SendMouseButton(button, down: false);
    }

    public void MoveTo(int x, int y)
    {
        if (SetCursorPos(x, y))
            return;
        // Fallback for exotic sessions (e.g., RDP) where SetCursorPos refuses.
        var normalized = CoordinateMath.NormalizeToAbsolute(x, y, _desktop.PhysicalBounds);
        SendMove(normalized.X, normalized.Y);
    }

    public void SendPath(IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec,
        CancellationToken kill, double realTimeScale = 1.0)
    {
        if (points.Count == 0)
            return;
        if (mode == SpeedMode.RealTime)
            SendPathRealTime(points, kill, MoveTo, realTimeScale);
        else
            SendPathFixed(points, fixedSpeedPxPerSec, kill, MoveTo);

        if (!kill.IsCancellationRequested)
            MoveTo(points[^1].X, points[^1].Y);
    }

    public void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode,
        double fixedSpeedPxPerSec, CancellationToken kill, double realTimeScale = 1.0)
    {
        if (points.Count == 0)
        {
            _log.Info($"SendDrag {button}: empty path, no-op.");
            return;
        }
        _log.Info($"SendDrag {button} start: {points.Count} pts, mode={mode}, fixedSpeed={fixedSpeedPxPerSec}px/s, "
            + $"first=({points[0].X},{points[0].Y}), last=({points[^1].X},{points[^1].Y}).");
        MoveTo(points[0].X, points[0].Y);
        _log.Info("SendDrag mouse down.");
        SendMouseButton(button, down: true);
        try
        {
            // Moves during a held button must be INJECTED mouse-move events (not
            // SetCursorPos teleports) so the target receives WM_MOUSEMOVE with the
            // button held — otherwise Paint registers only a press at the origin.
            if (mode == SpeedMode.RealTime)
                SendPathRealTime(points, kill, DragMoveTo, realTimeScale);
            else
                SendPathFixed(points, fixedSpeedPxPerSec, kill, DragMoveTo);

            if (!kill.IsCancellationRequested)
                DragMoveTo(points[^1].X, points[^1].Y);
        }
        finally
        {
            // Never leave a mouse button physically held, even mid-path on kill/abort.
            SendMouseButton(button, down: false);
            _log.Info("SendDrag mouse up.");
        }
    }

    public void SendKeys(IReadOnlyList<System.Windows.Input.Key> keys, KeyMode mode, int holdMs, int gapMs,
        CancellationToken kill)
    {
        if (keys.Count == 0)
            return;
        if (mode == KeyMode.Down)
        {
            foreach (var key in keys)
            {
                int vk = KeyNames.ToVirtualKey(key);
                SendKey(vk, down: true);
                lock (_held) _held.Add(vk);
            }
            _log.Info($"SendKeys Down: {string.Join(' ', keys.Select(KeyNames.Display))}.");
            return;
        }
        if (mode == KeyMode.Up)
        {
            for (int i = keys.Count - 1; i >= 0; i--)
            {
                int vk = KeyNames.ToVirtualKey(keys[i]);
                SendKey(vk, down: false);
                lock (_held) _held.Remove(vk);
            }
            _log.Info($"SendKeys Up: {string.Join(' ', keys.Select(KeyNames.Display))}.");
            return;
        }
        var down = new List<int>();
        try
        {
            if (mode == KeyMode.Chord)
            {
                foreach (var key in keys)
                {
                    int vk = KeyNames.ToVirtualKey(key);
                    SendKey(vk, down: true);
                    down.Add(vk);
                }
                WaitMs(holdMs, kill);
            }
            else
            {
                for (int i = 0; i < keys.Count && !kill.IsCancellationRequested; i++)
                {
                    int vk = KeyNames.ToVirtualKey(keys[i]);
                    SendKey(vk, down: true);
                    down.Add(vk);
                    WaitMs(holdMs, kill);
                    SendKey(vk, down: false);
                    down.Remove(vk);
                    if (i < keys.Count - 1)
                        WaitMs(gapMs, kill);
                }
            }
        }
        finally
        {
            // Never leave a key stuck down, even when the run is killed mid-hold.
            for (int i = down.Count - 1; i >= 0; i--)
                SendKey(down[i], down: false);
        }
        _log.Info($"SendKeys {mode}: {keys.Count} key(s), hold={holdMs}ms, gap={gapMs}ms.");
    }

    // Keys pressed by Down rows; released by Up rows or, at the latest, when the run ends.
    private readonly List<int> _held = new();

    public void ReleaseHeldKeys()
    {
        int[] pending;
        lock (_held)
        {
            pending = _held.ToArray();
            _held.Clear();
        }
        for (int i = pending.Length - 1; i >= 0; i--)
            SendKey(pending[i], down: false);
        if (pending.Length > 0)
            _log.Info($"Released {pending.Length} key(s) still held at the end of the run.");
    }

    private static bool WaitMs(int milliseconds, CancellationToken kill)
        => WaitUntil(Stopwatch.GetTimestamp() + milliseconds * Stopwatch.Frequency / 1000, kill);

    private void SendKey(int virtualKey, bool down)
    {
        // Scan codes (with the extended flag where needed) are what games and most
        // low-level consumers read, so send those whenever the layout maps the key.
        uint scan = MapVirtualKey((uint)virtualKey, MAPVK_VK_TO_VSC_EX);
        uint flags = down ? 0u : KEYEVENTF_KEYUP;
        ushort wVk = (ushort)virtualKey;
        ushort wScan = 0;
        if (scan != 0)
        {
            wVk = 0;
            wScan = (ushort)(scan & 0xFF);
            flags |= KEYEVENTF_SCANCODE;
            if ((scan & 0xFF00) is 0xE000 or 0xE100)
                flags |= KEYEVENTF_EXTENDEDKEY;
        }
        else if (IsExtendedVirtualKey(virtualKey))
        {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }

        Send(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = wVk, wScan = wScan, dwFlags = flags, time = 0, dwExtraInfo = UIntPtr.Zero },
            },
        });
    }

    private static bool IsExtendedVirtualKey(int vk)
        => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0x6F or 0x90;

    private void SendPathFixed(IReadOnlyList<PointSample> points, double speedPxPerSec, CancellationToken kill,
        Action<int, int> moveTo)
    {
        double stepDistance = Math.Max(1, speedPxPerSec * SliceSeconds);
        long sliceTicks = (long)(SliceSeconds * Stopwatch.Frequency);
        // Steps are scheduled against one timeline for the whole path (not "sleep after
        // each step"), so move time and sleep rounding never slow the effective speed.
        long start = Stopwatch.GetTimestamp();
        int issued = 0;

        for (int i = 1; i < points.Count && !kill.IsCancellationRequested; i++)
        {
            var from = points[i - 1];
            var to = points[i];
            double dx = to.X - from.X;
            double dy = to.Y - from.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < 0.5)
                continue;

            int steps = Math.Max(1, (int)Math.Ceiling(distance / stepDistance));
            for (int s = 1; s <= steps; s++)
            {
                double t = (double)s / steps;
                moveTo(
                    (int)Math.Round(from.X + dx * t),
                    (int)Math.Round(from.Y + dy * t));
                issued++;
                if (!WaitUntil(start + issued * sliceTicks, kill))
                    return;
            }
        }
        _log.Info($"SendPathFixed finished: {issued} move steps issued.");
    }

    private void SendPathRealTime(IReadOnlyList<PointSample> points, CancellationToken kill,
        Action<int, int> moveTo, double scale)
    {
        if (scale <= 0)
            scale = 1.0;
        moveTo(points[0].X, points[0].Y);
        long start = Stopwatch.GetTimestamp();
        int issued = 0;
        for (int i = 1; i < points.Count; i++)
        {
            // Absolute schedule from the recording's own offsets: no drift, and a late
            // step simply fires immediately so the path catches back up.
            long target = start + (long)(points[i].TOffsetMs / scale * Stopwatch.Frequency / 1000);
            if (!WaitUntil(target, kill))
                return;
            moveTo(points[i].X, points[i].Y);
            issued++;
        }
        _log.Info($"SendPathRealTime finished: {issued} move steps issued.");
    }

    /// <summary>Waits until the stopwatch reaches <paramref name="targetTicks"/>; false if killed.</summary>
    internal static bool WaitUntil(long targetTicks, CancellationToken kill)
    {
        while (true)
        {
            if (kill.IsCancellationRequested)
                return false;
            long remaining = targetTicks - Stopwatch.GetTimestamp();
            if (remaining <= 0)
                return true;
            double ms = remaining * 1000.0 / Stopwatch.Frequency;
            if (ms > 2)
                Thread.Sleep((int)Math.Min(ms - 1, 20));
            else
                Thread.Yield();
        }
    }

    private void DragMoveTo(int x, int y)
    {
        if (!GetCursorPos(out var cur))
        {
            SetCursorPos(x, y);
            return;
        }

        // Send an injected relative move (carries the held-button drag to the target
        // window, unlike SetCursorPos which only teleports). Pointer acceleration or
        // the async nature of SendInput can land the cursor short, so steer to the
        // exact target and correct until it converges.
        SendRelativeMove(x - cur.X, y - cur.Y);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (GetCursorPos(out var after) && after.X == x && after.Y == y)
                return;
            Thread.Sleep(2);
            if (GetCursorPos(out var now))
            {
                int ex = x - now.X;
                int ey = y - now.Y;
                if (ex != 0 || ey != 0)
                    SendRelativeMove(ex, ey);
                else
                    return;
            }
        }
    }

    private void SendRelativeMove(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;
        Send(new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = 0,
                    dwFlags = MOUSEEVENTF_MOVE,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero,
                },
            },
        });
    }

    internal static bool Wait(int milliseconds, CancellationToken kill)
    {
        int remaining = Math.Max(0, milliseconds);
        while (remaining > 0 && !kill.IsCancellationRequested)
        {
            int slice = Math.Min(remaining, 20);
            Thread.Sleep(slice);
            remaining -= slice;
        }
        return !kill.IsCancellationRequested;
    }

    private void SendMouseButton(MouseButton button, bool down)
    {
        // Plain button press/release WITHOUT MOUSEEVENTF_ABSOLUTE: the cursor was
        // already positioned by SetCursorPos, so the event fires at exactly (x, y).
        uint downFlag, upFlag;
        uint mouseData = 0;
        switch (button)
        {
            case MouseButton.Left:
                downFlag = MOUSEEVENTF_LEFTDOWN;
                upFlag = MOUSEEVENTF_LEFTUP;
                break;
            case MouseButton.Right:
                downFlag = MOUSEEVENTF_RIGHTDOWN;
                upFlag = MOUSEEVENTF_RIGHTUP;
                break;
            case MouseButton.Middle:
                downFlag = MOUSEEVENTF_MIDDLEDOWN;
                upFlag = MOUSEEVENTF_MIDDLEUP;
                break;
            case MouseButton.X1:
                downFlag = MOUSEEVENTF_XDOWN;
                upFlag = MOUSEEVENTF_XUP;
                mouseData = XBUTTON1;
                break;
            default:
                downFlag = MOUSEEVENTF_XDOWN;
                upFlag = MOUSEEVENTF_XUP;
                mouseData = XBUTTON2;
                break;
        }

        Send(new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = mouseData,
                    dwFlags = down ? downFlag : upFlag,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero,
                },
            },
        });
    }

    private void SendMove(ushort nx, ushort ny)
    {
        Send(new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = nx,
                    dy = ny,
                    mouseData = 0,
                    dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero,
                },
            },
        });
    }

    private void Send(INPUT input)
    {
        // Native syscall backend exists as an alternative to SendInput: it calls the
        // win32u NtUserInject* entry points directly, bypassing user32's SendInput path.
        // It does NOT suppress the injected-input marking (the kernel still sets
        // LLMHF/LLKHF_INJECTED). Any failure/permanent unavailability falls back to
        // SendInput so a run never breaks mid-way.
        if (Method == InputInjectionMethod.NativeSyscall && TrySendNative(input))
            return;

        var inputs = new[] { input };
        _ = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    private bool TrySendNative(INPUT input)
    {
        if (Volatile.Read(ref _nativeInjectUnavailable) != 0)
            return false;
        try
        {
            // The syscall payloads (INJECT_MOUSE_INPUT / INJECT_KEYBOARD_INPUT) share the
            // MOUSEINPUT / KEYBDINPUT layouts and MOUSEEVENTF_* / KEYEVENTF_* flag values,
            // so the already-built union member is passed straight through.
            bool ok = input.type == INPUT_MOUSE
                ? NtUserInjectMouseInput(new[] { input.U.mi }, 1)
                : NtUserInjectKeyboardInput(new[] { input.U.ki }, 1);
            if (ok)
                return true;
            FallBackToSendInput($"NtUserInject* returned false (Win32 error {Marshal.GetLastWin32Error()}).");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            FallBackToSendInput($"{ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    private void FallBackToSendInput(string reason)
    {
        if (Interlocked.Exchange(ref _nativeInjectUnavailable, 1) != 0)
            return;
        string message = $"Native input method unavailable ({reason}); "
            + "falling back to SendInput for the rest of this session.";
        _log.Warn(message);
        try { MethodFallback?.Invoke(message); } catch { }
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint MAPVK_VK_TO_VSC_EX = 4;

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    // Undocumented win32u (user32 syscall stub) input injection. Same payload layouts and
    // flag values as MOUSEINPUT/KEYBDINPUT; routes through win32u instead of user32!SendInput.
    // (Measured: events are still marked injected — LLMHF_INJECTED / LLKHF_INJECTED.)
    [DllImport("win32u.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NtUserInjectMouseInput([In] MOUSEINPUT[] inputs, int count);

    [DllImport("win32u.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NtUserInjectKeyboardInput([In] KEYBDINPUT[] inputs, int count);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }
}
