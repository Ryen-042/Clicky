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

    public InputInjector(IVirtualDesktopMetrics desktop)
    {
        _desktop = desktop;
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
            SendPathRealTime(points, kill);
        else
            SendPathFixed(points, fixedSpeedPxPerSec, kill);

        if (!kill.IsCancellationRequested)
            MoveTo(points[^1].X, points[^1].Y);
    }

    private void SendPathFixed(IReadOnlyList<PointSample> points, double speedPxPerSec, CancellationToken kill)
    {
        double stepDistance = Math.Max(1, speedPxPerSec * SliceSeconds);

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
            for (int s = 1; s <= steps && !kill.IsCancellationRequested; s++)
            {
                double t = (double)s / steps;
                MoveTo(
                    (int)Math.Round(from.X + dx * t),
                    (int)Math.Round(from.Y + dy * t));
                if (!Wait((int)(SliceSeconds * 1000), kill))
                    return;
            }
        }
    }

    private void SendPathRealTime(IReadOnlyList<PointSample> points, CancellationToken kill)
    {
        MoveTo(points[0].X, points[0].Y);
        for (int i = 1; i < points.Count && !kill.IsCancellationRequested; i++)
        {
            int waitMs = points[i].TOffsetMs - points[i - 1].TOffsetMs;
            if (waitMs > 0 && !Wait(waitMs, kill))
                return;
            MoveTo(points[i].X, points[i].Y);
        }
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
