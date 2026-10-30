namespace Clicky.Models;

public enum ActionType
{
    Click,
    Move,
    Key,
}

public enum KeyMode
{
    /// <summary>Press and release each key in turn (down, hold, up, gap, next key).</summary>
    Sequence,
    /// <summary>Hold every key down together, then release them all (e.g. Ctrl+C).</summary>
    Chord,
    /// <summary>Press the keys and leave them held down until a later <see cref="Up"/> row (or the end of the run).</summary>
    Down,
    /// <summary>Release keys held by an earlier <see cref="Down"/> row.</summary>
    Up,
}

public enum InputInjectionMethod
{
    /// <summary>Standard user32 SendInput (marks injected input, e.g. LLKHF_INJECTED).</summary>
    SendInput,
    /// <summary>
    /// win32u NtUserInjectMouseInput/NtUserInjectKeyboardInput syscalls instead of the
    /// user32 SendInput entry point. NOTE: measured on Windows 10/11, this still flags
    /// events as injected (LLMHF_INJECTED / LLKHF_INJECTED) — it only bypasses user32's
    /// SendInput code path, not the kernel-side injection marking. Falls back to SendInput
    /// if the syscalls are unavailable or fail.
    /// </summary>
    NativeSyscall,
}

public enum MouseButton
{
    Left,
    Right,
    Middle,
    X1,
    X2,
}

public enum RowOrigin
{
    Manual,
    Recorded,
}

public enum SpeedMode
{
    Fixed,
    RealTime,
}

public enum RunMode
{
    Cycles,
    Duration,
    Infinite,
}

public enum RunPhase
{
    Idle,
    Running,
    Stopping,
}

public enum CaptureKind
{
    None,
    PickPosition,
    RecordClicksOnly,
    RecordMovement,
    AbortWatch,
}
