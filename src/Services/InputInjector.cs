using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Clicky.Models;

namespace Clicky.Services;

public interface IInputInjector
{
    void Click(MouseButton button, int x, int y);
    void MoveTo(int x, int y);
    void SendPath(IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec,
        CancellationToken kill);
    void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode,
        double fixedSpeedPxPerSec, CancellationToken kill);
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
        CancellationToken kill)
    {
        if (points.Count == 0)
            return;
        if (mode == SpeedMode.RealTime)
            SendPathRealTime(points, kill, MoveTo);
        else
            SendPathFixed(points, fixedSpeedPxPerSec, kill, MoveTo);

        if (!kill.IsCancellationRequested)
            MoveTo(points[^1].X, points[^1].Y);
    }

    public void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode,
        double fixedSpeedPxPerSec, CancellationToken kill)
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
                SendPathRealTime(points, kill, DragMoveTo);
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
        Action<int, int> moveTo)
    {
        moveTo(points[0].X, points[0].Y);
        long start = Stopwatch.GetTimestamp();
        int issued = 0;
        for (int i = 1; i < points.Count; i++)
        {
            // Absolute schedule from the recording's own offsets: no drift, and a late
            // step simply fires immediately so the path catches back up.
            long target = start + points[i].TOffsetMs * Stopwatch.Frequency / 1000;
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

    private static void SendRelativeMove(int dx, int dy)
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

    private static void SendMouseButton(MouseButton button, bool down)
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

    private static void SendMove(ushort nx, ushort ny)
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

    private static void Send(INPUT input)
    {
        var inputs = new[] { input };
        _ = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    private const uint INPUT_MOUSE = 0;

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
