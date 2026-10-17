using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Clicky.Services;

/// <summary>
/// Helpers for runs started from a modifier-based shortcut like Ctrl+Alt+1.
/// <list type="bullet">
/// <item>The run begins while the user still holds those modifiers; injected keys and clicks
/// would be combined with them (Ctrl+Alt+H instead of H), so we wait for the release.</item>
/// <item>The shortcut's final key is swallowed by the hotkey, so the target window only sees
/// "Alt down, Alt up" — a lone Alt tap that opens its menu and eats the next keystroke
/// (same for a lone Win tap and the Start menu). Injecting an unassigned key while the
/// modifier is still down marks it as "used" and prevents that.</item>
/// </list>
/// </summary>
public static class ModifierGuard
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const ushort VK_UNASSIGNED = 0xE8;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static readonly int[] ModifierKeys = [VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN];

    public static bool AnyModifierDown()
        => ModifierKeys.Any(IsDown);

    /// <summary>Blocks until no modifier is held or the timeout passes; true if all were released.</summary>
    public static bool WaitForRelease(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (AnyModifierDown())
        {
            if (clock.Elapsed >= timeout)
                return false;
            Thread.Sleep(10);
        }
        return true;
    }

    /// <summary>
    /// If Alt or Win is currently held, taps an unassigned key so releasing it does not
    /// activate the target's menu / the Start menu.
    /// </summary>
    public static void SuppressLoneModifierTap()
    {
        if (!IsDown(VK_MENU) && !IsDown(VK_LWIN) && !IsDown(VK_RWIN))
            return;
        var inputs = new[] { Key(down: true), Key(down: false) };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static INPUT Key(bool down) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = VK_UNASSIGNED, dwFlags = down ? 0u : KEYEVENTF_KEYUP },
        },
    };

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    // MOUSEINPUT is the largest member on 64-bit; it is declared so the struct size is right.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }
}
