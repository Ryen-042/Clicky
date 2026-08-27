namespace Clicky.Models;

public enum ActionType
{
    Click,
    Move,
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
