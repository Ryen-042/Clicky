using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Clicky.Services;

public sealed record HotkeyResult(bool Success, string? Error = null);

public sealed class HotkeyService : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_USER_CMD = 0x0400;
    private const uint WM_QUIT = 0x0012;
    private const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly BlockingCollection<Cmd> _commands = new();
    private readonly Thread _thread;
    private volatile uint _threadId;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly List<int> _registeredIds = new();
    private volatile bool _shutdownRequested;

    /// <summary>First id used for per-profile shortcuts (fixed app hotkeys use 0..N).</summary>
    public const int ProfileIdBase = 1000;

    private readonly List<int> _profileIds = new();

    public event Action<HotkeyId>? Pressed;

    /// <summary>Raised with the <see cref="ProfileBinding.Id"/> of a pressed profile shortcut.</summary>
    public event Action<int>? ProfilePressed;

    private abstract record Cmd;
    private sealed record RegisterCmd(IReadOnlyList<VKBinding> Bindings,
        TaskCompletionSource<IReadOnlyDictionary<HotkeyId, HotkeyResult>> Ack) : Cmd;
    private sealed record UnregisterCmd(TaskCompletionSource Ack) : Cmd;
    private sealed record ProfileCmd(IReadOnlyList<ProfileBinding> Bindings,
        TaskCompletionSource<IReadOnlyDictionary<int, HotkeyResult>> Ack) : Cmd;
    private sealed record ShutdownCmd : Cmd;

    public HotkeyService()
    {
        _thread = new Thread(PumpLoop)
        {
            Name = "Clicky-Hotkeys",
            IsBackground = true,
        };
        _thread.Start();
        _ready.Wait();
    }

    public IReadOnlyDictionary<HotkeyId, HotkeyResult> RegisterAll(IReadOnlyList<VKBinding> bindings)
    {
        var ack = new TaskCompletionSource<IReadOnlyDictionary<HotkeyId, HotkeyResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Add(new RegisterCmd(bindings, ack));
        Wake();
        return ack.Task.GetAwaiter().GetResult();
    }

    /// <summary>Replaces every registered profile shortcut with <paramref name="bindings"/>.</summary>
    public IReadOnlyDictionary<int, HotkeyResult> ReplaceProfileBindings(IReadOnlyList<ProfileBinding> bindings)
    {
        var ack = new TaskCompletionSource<IReadOnlyDictionary<int, HotkeyResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Add(new ProfileCmd(bindings, ack));
        Wake();
        return ack.Task.GetAwaiter().GetResult();
    }

    public void UnregisterAll()
    {
        if (_threadId == 0)
            return;
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _commands.Add(new UnregisterCmd(ack));
        }
        catch
        {
            return;
        }
        Wake();
        ack.Task.Wait(TimeSpan.FromSeconds(5));
    }

    private void PumpLoop()
    {
        _threadId = GetCurrentThreadId();
        _ready.Set();
        try
        {
            RunMessagePump();
            while (_commands.TryTake(out var cmd))
                Execute(cmd);
        }
        catch
        {
        }
    }

    private void RunMessagePump()
    {
        while (!_shutdownRequested && GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_USER_CMD)
            {
                DrainCommands();
            }
            else if (msg.message == WM_HOTKEY)
            {
                int index = unchecked((int)(long)msg.wParam);
                if (index >= ProfileIdBase)
                    ProfilePressed?.Invoke(index);
                else if (Enum.IsDefined(typeof(HotkeyId), index))
                    Pressed?.Invoke((HotkeyId)index);
            }
        }
    }

    private void DrainCommands()
    {
        while (_commands.TryTake(out var cmd))
        {
            Execute(cmd);
            if (_shutdownRequested)
                break;
        }
    }

    private void Execute(Cmd cmd)
    {
        switch (cmd)
        {
            case RegisterCmd r:
                r.Ack.TrySetResult(RegisterOnPumpThread(r.Bindings));
                break;
            case ProfileCmd p:
                p.Ack.TrySetResult(RegisterProfilesOnPumpThread(p.Bindings));
                break;
            case UnregisterCmd u:
                UnregisterOnPumpThread();
                u.Ack.TrySetResult();
                break;
            case ShutdownCmd:
                _shutdownRequested = true;
                PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                break;
        }
    }

    private IReadOnlyDictionary<HotkeyId, HotkeyResult> RegisterOnPumpThread(IReadOnlyList<VKBinding> bindings)
    {
        var results = new Dictionary<HotkeyId, HotkeyResult>();
        foreach (var binding in bindings)
        {
            bool ok = RegisterHotKey(IntPtr.Zero, (int)binding.Id, (uint)binding.Mods | MOD_NOREPEAT, binding.VirtualKey);
            if (ok)
            {
                lock (_registeredIds) { if (!_registeredIds.Contains((int)binding.Id)) _registeredIds.Add((int)binding.Id); }
                results[binding.Id] = new HotkeyResult(true);
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                string detail = error == ERROR_HOTKEY_ALREADY_REGISTERED
                    ? $"'{binding.KeyName}' is already registered by another application."
                    : $"'{binding.KeyName}' could not be registered (Win32 error {error}).";
                results[binding.Id] = new HotkeyResult(false, detail);
            }
        }
        return results;
    }

    private IReadOnlyDictionary<int, HotkeyResult> RegisterProfilesOnPumpThread(IReadOnlyList<ProfileBinding> bindings)
    {
        foreach (int id in _profileIds)
            UnregisterHotKey(IntPtr.Zero, id);
        _profileIds.Clear();

        var results = new Dictionary<int, HotkeyResult>();
        foreach (var binding in bindings)
        {
            if (RegisterHotKey(IntPtr.Zero, binding.Id, (uint)binding.Mods | MOD_NOREPEAT, binding.VirtualKey))
            {
                _profileIds.Add(binding.Id);
                results[binding.Id] = new HotkeyResult(true);
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                results[binding.Id] = new HotkeyResult(false, error == ERROR_HOTKEY_ALREADY_REGISTERED
                    ? $"'{binding.Display}' is already registered by another application."
                    : $"'{binding.Display}' could not be registered (Win32 error {error}).");
            }
        }
        return results;
    }

    private void UnregisterOnPumpThread()
    {
        lock (_registeredIds)
        {
            foreach (int id in _registeredIds)
                UnregisterHotKey(IntPtr.Zero, id);
            _registeredIds.Clear();
        }
        foreach (int id in _profileIds)
            UnregisterHotKey(IntPtr.Zero, id);
        _profileIds.Clear();
    }

    private void Wake()
        => PostThreadMessage(_threadId, WM_USER_CMD, IntPtr.Zero, IntPtr.Zero);

    public void Dispose()
    {
        try
        {
            if (_threadId != 0)
            {
                _commands.Add(new ShutdownCmd());
                Wake();
            }
            _thread.Join(TimeSpan.FromSeconds(3));
            _commands.Dispose();
            _ready.Dispose();
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }
}
