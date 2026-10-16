using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Clicky.Models;

namespace Clicky.Services;

public sealed record CapturedClick(int X, int Y, MouseButton Button, long TimestampMs, bool Swallowed);

public sealed record CapturedMove(int X, int Y, long TimestampMs);

public sealed record MoveSegmentDelta(IReadOnlyList<CapturedMove> Points);

public sealed record CapturedGesture(
    MouseButton Button,
    int DownX,
    int DownY,
    int UpX,
    int UpY,
    long DownTimestampMs,
    bool HadMove,
    long UpTimestampMs = 0);

public interface IInputCapture
{
    void Start(CaptureKind kind);
    void Stop();
    event Action<CapturedClick>? ClickObserved;
    event Action<MoveSegmentDelta>? MoveSampled;
    event Action<CapturedClick>? GestureDownObserved;
    event Action<CapturedGesture>? GestureUpObserved;
    event Action? PhysicallyMovedDuringWatch;
}

public sealed class InputCapture : IInputCapture, IDisposable
{
    private const uint WM_USER_CMD = 0x0400;
    private const uint WM_QUIT = 0x0012;
    private const int WH_MOUSE_LL = 14;
    private const uint LLMHF_INJECTED = 0x0001;

    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_XBUTTONDOWN = 0x020B;
    private const uint WM_XBUTTONUP = 0x020C;

    // Abort-on-manual-move fires only for sustained physical movement (not a nudge of
    // the desk or a single stray message), and only once per watch.
    private const int AbortMoveMessageThreshold = 4;
    private const long AbortMoveWindowMs = 300;

    private const long MinMoveSampleSpacingMs = 8;
    private const int MaxMoveBatchSize = 64;

    private readonly BlockingCollection<Cmd> _commands = new();
    private readonly Thread _thread;
    private volatile uint _threadId;
    private readonly ManualResetEventSlim _ready = new(false);
    private volatile bool _shutdownRequested;

    private volatile CaptureKind _kind = CaptureKind.None;
    private int _pickConsumed;
    private long _lastEnqueuedMoveMs = long.MinValue;
    private long _moveHookMessages;
    private long _moveHookInjected;
    private long _moveSamplesEnqueued;

    private int _abortMoveCount;
    private long _abortWindowStartMs;
    private bool _abortFired;

    private bool _gestureActive;
    private MouseButton _gestureButton;
    private int _gestureDownX;
    private int _gestureDownY;
    private long _gestureDownMs;
    private bool _gestureHadMove;

    private IntPtr _hookHandle;
    private readonly HookProc _hookProc;

    private readonly Channel<Event> _stream = Channel.CreateUnbounded<Event>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _drainTask;

    public event Action<CapturedClick>? ClickObserved;
    public event Action<MoveSegmentDelta>? MoveSampled;
    public event Action<CapturedClick>? GestureDownObserved;
    public event Action<CapturedGesture>? GestureUpObserved;
    public event Action? PhysicallyMovedDuringWatch;

    // Diagnostic counters for the recording path (surfaced in logs; cheap).
    public long MoveHookMessages => Interlocked.Read(ref _moveHookMessages);
    public long MoveHookInjected => Interlocked.Read(ref _moveHookInjected);
    public long MoveSamplesEnqueued => Interlocked.Read(ref _moveSamplesEnqueued);

    private abstract record Event;
    private sealed record ClickEvent(CapturedClick Click) : Event;
    private sealed record MoveEvent(CapturedMove Move) : Event;
    private sealed record GestureDownEvent(CapturedClick Down) : Event;
    private sealed record GestureUpEvent(CapturedGesture Gesture) : Event;
    private sealed record AbortMovedEvent : Event;
    private sealed record FlushMovesEvent(TaskCompletionSource Ack) : Event;

    private abstract class Cmd;
    private sealed class InstallCmd : Cmd
    {
        public InstallCmd(CaptureKind kind) => Kind = kind;
        public CaptureKind Kind { get; }
        public TaskCompletionSource<string?> Done { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RemoveCmd : Cmd
    {
        public TaskCompletionSource Ack { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Flushed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ShutdownCmd : Cmd;

    public InputCapture()
    {
        _hookProc = HookCallback;
        _thread = new Thread(PumpLoop)
        {
            Name = "Clicky-Capture",
            IsBackground = true,
        };
        _thread.Start();
        _ready.Wait();
        _drainTask = Task.Run(DrainLoopAsync);
    }

    public void Start(CaptureKind kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cmd = new InstallCmd(kind);
        _commands.Add(cmd);
        Wake();

        string? error;
        try
        {
            error = cmd.Done.Task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Input capture could not be initialized.", ex);
        }

        if (error is not null)
            throw new InvalidOperationException(error);
    }

    public void Stop()
    {
        if (_disposed)
            return;
        var cmd = new RemoveCmd();
        try
        {
            _commands.Add(cmd);
        }
        catch
        {
            return;
        }
        Wake();
        cmd.Ack.Task.Wait(TimeSpan.FromSeconds(5));
        // Wait until any samples buffered for the batch are handed off so a stop
        // never silently drops the tail of a recording (SC-004 coalescing).
        cmd.Flushed.Task.Wait(TimeSpan.FromSeconds(5));
    }

    private void PumpLoop()
    {
        _threadId = GetCurrentThreadId();
        _ready.Set();
        try
        {
            RunMessagePump();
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
                DrainCommands();
        }
    }

    private void DrainCommands()
    {
        while (_commands.TryTake(out var cmd))
        {
            switch (cmd)
            {
                case InstallCmd install:
                    try
                    {
                        if (_hookHandle == IntPtr.Zero)
                        {
                            _hookHandle = SetWindowsHookEx(
                                WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
                            if (_hookHandle == IntPtr.Zero)
                            {
                                install.Done.TrySetResult(
                                    $"Low-level mouse hook could not be installed "
                                    + $"(Win32 error {Marshal.GetLastWin32Error()}).");
                                break;
                            }
                        }
                        Volatile.Write(ref _pickConsumed, 0);
                        Volatile.Write(ref _moveHookMessages, 0);
                        Volatile.Write(ref _moveHookInjected, 0);
                        Volatile.Write(ref _moveSamplesEnqueued, 0);
                        _lastEnqueuedMoveMs = long.MinValue;
                        _gestureActive = false;
                        _gestureHadMove = false;
                        _abortMoveCount = 0;
                        _abortFired = false;
                        _kind = install.Kind;
                        install.Done.TrySetResult(null);
                    }
                    catch (Exception ex)
                    {
                        install.Done.TrySetResult(ex.Message);
                    }
                    break;

                case RemoveCmd remove:
                    if (_hookHandle != IntPtr.Zero)
                    {
                        UnhookWindowsHookEx(_hookHandle);
                        _hookHandle = IntPtr.Zero;
                    }
                    _kind = CaptureKind.None;
                    _stream.Writer.TryWrite(new FlushMovesEvent(remove.Flushed));
                    remove.Ack.TrySetResult();
                    break;
                case ShutdownCmd:
                    if (_hookHandle != IntPtr.Zero)
                    {
                        UnhookWindowsHookEx(_hookHandle);
                        _hookHandle = IntPtr.Zero;
                    }
                    _kind = CaptureKind.None;
                    _stream.Writer.TryWrite(new FlushMovesEvent(
                        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
                    _shutdownRequested = true;
                    PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                    break;
            }
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        bool swallow = false;
        if (nCode >= 0)
        {
            try
            {
                swallow = ProcessHookEvent((uint)wParam, lParam);
            }
            catch
            {
            }
        }
        return swallow ? 1 : CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private bool ProcessHookEvent(uint message, IntPtr lParam)
    {
        var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
        if (message == WM_MOUSEMOVE)
            Interlocked.Increment(ref _moveHookMessages);
        if ((info.flags & LLMHF_INJECTED) != 0)
        {
            if (message == WM_MOUSEMOVE)
                Interlocked.Increment(ref _moveHookInjected);
            return false;
        }
        if (_kind == CaptureKind.None)
            return false;

        switch (message)
        {
            case WM_MOUSEMOVE:
                if (_kind == CaptureKind.RecordMovement)
                    EnqueueMoveIfSpaced(info.pt.x, info.pt.y);
                else if (_kind == CaptureKind.AbortWatch)
                    NoteAbortWatchMove();
                return false;

            case WM_LBUTTONDOWN:
            case WM_RBUTTONDOWN:
            case WM_MBUTTONDOWN:
            case WM_XBUTTONDOWN:
                var downButton = MapButton(message, info.mouseData);
                if (_kind == CaptureKind.PickPosition
                    && Interlocked.CompareExchange(ref _pickConsumed, 1, 0) == 0)
                {
                    _kind = CaptureKind.None;
                    _stream.Writer.TryWrite(new ClickEvent(
                        new CapturedClick(info.pt.x, info.pt.y, downButton, Environment.TickCount64, Swallowed: true)));
                    return true;
                }
                if (_kind == CaptureKind.RecordClicksOnly)
                {
                    _stream.Writer.TryWrite(new ClickEvent(
                        new CapturedClick(info.pt.x, info.pt.y, downButton, Environment.TickCount64, Swallowed: false)));
                }
                else if (_kind == CaptureKind.RecordMovement)
                {
                    BeginGesture(downButton, info.pt.x, info.pt.y);
                }
                return false;

            case WM_LBUTTONUP:
            case WM_RBUTTONUP:
            case WM_MBUTTONUP:
            case WM_XBUTTONUP:
                if (_kind == CaptureKind.RecordMovement)
                {
                    // Releasing a different button than the one that started the
                    // gesture must not end it.
                    if (MapButton(message, info.mouseData) == _gestureButton)
                        EndGesture(_gestureButton, info.pt.x, info.pt.y);
                }
                return false;
        }
        return false;
    }

    private void BeginGesture(MouseButton button, int x, int y)
    {
        // A second press while one is already held resolves the previous one as a
        // static click so gesture state is never left dangling between presses.
        if (_gestureActive)
            EndGesture(_gestureButton, _gestureDownX, _gestureDownY);

        _gestureActive = true;
        _gestureButton = button;
        _gestureDownX = x;
        _gestureDownY = y;
        _gestureDownMs = Environment.TickCount64;
        _gestureHadMove = false;
        _stream.Writer.TryWrite(new GestureDownEvent(
            new CapturedClick(x, y, button, _gestureDownMs, Swallowed: false)));
    }

    private void EndGesture(MouseButton button, int x, int y)
    {
        if (!_gestureActive)
            return;
        bool hadMove = _gestureHadMove;
        var gesture = new CapturedGesture(
            _gestureButton, _gestureDownX, _gestureDownY,
            x, y, _gestureDownMs, hadMove, Environment.TickCount64);
        _gestureActive = false;
        _gestureHadMove = false;
        _stream.Writer.TryWrite(new GestureUpEvent(gesture));
    }

    private void EnqueueMoveIfSpaced(int x, int y)
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastEnqueuedMoveMs);
        // long.MinValue is the "no sample yet" sentinel; subtracting it would
        // overflow, so accept the first sample of a session unconditionally.
        if (last != long.MinValue && now - last < MinMoveSampleSpacingMs)
            return;
        if (Interlocked.CompareExchange(ref _lastEnqueuedMoveMs, now, last) == last)
        {
            if (_gestureActive)
                _gestureHadMove = true;
            Interlocked.Increment(ref _moveSamplesEnqueued);
            _stream.Writer.TryWrite(new MoveEvent(new CapturedMove(x, y, now)));
        }
    }

    private void NoteAbortWatchMove()
    {
        if (_abortFired)
            return;
        long now = Environment.TickCount64;
        if (_abortMoveCount == 0 || now - _abortWindowStartMs > AbortMoveWindowMs)
        {
            _abortWindowStartMs = now;
            _abortMoveCount = 0;
        }
        if (++_abortMoveCount < AbortMoveMessageThreshold)
            return;
        _abortFired = true;
        _stream.Writer.TryWrite(new AbortMovedEvent());
    }

    private static MouseButton MapButton(uint message, uint mouseData)
        => message switch
        {
            WM_LBUTTONDOWN or WM_LBUTTONUP => MouseButton.Left,
            WM_RBUTTONDOWN or WM_RBUTTONUP => MouseButton.Right,
            WM_MBUTTONDOWN or WM_MBUTTONUP => MouseButton.Middle,
            _ => unchecked((int)(long)mouseData) >> 16 == 2 ? MouseButton.X2 : MouseButton.X1,
        };

    private async Task DrainLoopAsync()
    {
        var pendingMoves = new List<CapturedMove>(MaxMoveBatchSize);
        try
        {
            await foreach (var evt in _stream.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                switch (evt)
                {
                    case MoveEvent move:
                        pendingMoves.Add(move.Move);
                        if (pendingMoves.Count >= MaxMoveBatchSize)
                            FlushMoves(pendingMoves);
                        break;

                    case ClickEvent click:
                        FlushMoves(pendingMoves);
                        Raise(ClickObserved, click.Click);
                        break;

                    case GestureDownEvent down:
                        FlushMoves(pendingMoves);
                        Raise(GestureDownObserved, down.Down);
                        break;

                    case GestureUpEvent up:
                        FlushMoves(pendingMoves);
                        Raise(GestureUpObserved, up.Gesture);
                        break;

                    case AbortMovedEvent:
                        FlushMoves(pendingMoves);
                        Raise(PhysicallyMovedDuringWatch);
                        break;

                    case FlushMovesEvent flush:
                        // Hand the tail of the batch to the subscriber before the
                        // stop's acknowledgment completes, keeping delivery ordered.
                        FlushMoves(pendingMoves);
                        flush.Ack.TrySetResult();
                        break;
                }
            }
        }
        catch
        {
        }
    }

    private void FlushMoves(List<CapturedMove> pendingMoves)
    {
        if (pendingMoves.Count == 0)
            return;
        var batch = new List<CapturedMove>(pendingMoves);
        pendingMoves.Clear();
        Raise(MoveSampled, new MoveSegmentDelta(batch));
    }

    private static void Raise(Action? handler)
    {
        try { handler?.Invoke(); } catch { }
    }

    private static void Raise<T>(Action<T>? handler, T arg)
    {
        try { handler?.Invoke(arg); } catch { }
    }

    private void Wake()
        => PostThreadMessage(_threadId, WM_USER_CMD, IntPtr.Zero, IntPtr.Zero);

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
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
            _stream.Writer.TryComplete();
            try { _drainTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        catch
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public PT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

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
