using System.Runtime.InteropServices;

namespace Clicky.Services;

public interface IElevationMonitor
{
    bool SelfElevated { get; }
    bool ForegroundElevated { get; }
    event Action? ElevationStateChanged;
}

public sealed class ElevationMonitor : IElevationMonitor, IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint THREAD_QUERY_LIMITED_INFORMATION = 0x0800;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int TOKEN_QUERY = 0x0008;
    private const int TokenElevation = 20;
    private const int ERROR_ACCESS_DENIED = 5;

    private readonly LogService _log;
    private readonly Thread _thread;
    private volatile uint _threadId;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly WinEventProc _winEventProc;
    private IntPtr _hook;
    private volatile bool _shutdownRequested;
    private bool _foregroundElevated;
    private bool _selfElevated;
    private readonly object _stateGate = new();

    public event Action? ElevationStateChanged;

    public bool SelfElevated { get { lock (_stateGate) return _selfElevated; } }
    public bool ForegroundElevated { get { lock (_stateGate) return _foregroundElevated; } }

    public ElevationMonitor(LogService log)
    {
        _log = log;
        _winEventProc = WinEventCallback;
        _thread = new Thread(PumpLoop)
        {
            Name = "Clicky-Elevation",
            IsBackground = true,
        };
        _thread.Start();
        _ready.Wait();
    }

    private void PumpLoop()
    {
        _threadId = GetCurrentThreadId();

        bool self = QueryThreadElevation(GetCurrentProcess());
        bool fg = QueryForegroundWindowElevation();
        lock (_stateGate)
        {
            _selfElevated = self;
            _foregroundElevated = fg;
        }
        _log.Info($"Elevation monitor started. Self elevated: {self}. Initial foreground elevated: {fg}.");

        _hook = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
            GetModuleHandle(null), _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        if (_hook == IntPtr.Zero)
            _log.Warn($"Foreground elevation hook could not be installed (Win32 error {Marshal.GetLastWin32Error()}); banner updates may be delayed.");

        _ready.Set();

        while (!_shutdownRequested && GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
        }
    }

    private void WinEventCallback(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != EVENT_SYSTEM_FOREGROUND || idObject != 0)
            return;

        bool previous = ForegroundElevated;
        bool current = QueryForegroundWindowElevation();
        lock (_stateGate) { _foregroundElevated = current; }

        if (current != previous)
            _log.Info($"Foreground window elevation changed to {current}.");

        try { ElevationStateChanged?.Invoke(); } catch { }
    }

    internal bool QueryForegroundWindowElevation()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return true;
        return QueryProcessElevation(pid);
    }

    private static bool QueryProcessElevation(uint pid)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        try
        {
            return QueryThreadElevation(process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool QueryThreadElevation(IntPtr handle)
    {
        if (!OpenProcessToken(handle, TOKEN_QUERY, out IntPtr token))
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
        try
        {
            if (!GetTokenInformation(token, TokenElevation, out TOKEN_ELEVATION elevation,
                    Marshal.SizeOf<TOKEN_ELEVATION>(), out _))
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            return elevation.TokenIsElevated != 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    public void Dispose()
    {
        try
        {
            _shutdownRequested = true;
            if (_threadId != 0)
                PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (_hook != IntPtr.Zero)
                UnhookWinEvent(_hook);
            _thread.Join(TimeSpan.FromSeconds(2));
            _ready.Dispose();
        }
        catch
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public uint TokenIsElevated;
    }

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, int desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
        out TOKEN_ELEVATION tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private const uint WM_QUIT = 0x0012;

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
