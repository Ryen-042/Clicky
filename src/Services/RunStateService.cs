using Clicky.Models;

namespace Clicky.Services;

public interface IRunStateService
{
    RunPhase Current { get; }
    event Action<RunPhase>? PhaseChanged;
    RunMode ActiveRunMode { get; }
}

public sealed class RunStateService : IRunStateService
{
    private readonly object _gate = new();

    public RunPhase Current { get; private set; } = RunPhase.Idle;
    public RunMode ActiveRunMode { get; private set; } = RunMode.Infinite;

    public event Action<RunPhase>? PhaseChanged;

    public bool EnterRunning(RunMode mode)
    {
        lock (_gate)
        {
            if (Current != RunPhase.Idle)
                return false;
            Current = RunPhase.Running;
            ActiveRunMode = mode;
            RaiseChanged(RunPhase.Running);
            return true;
        }
    }

    public void EnterStopping()
    {
        lock (_gate)
        {
            if (Current != RunPhase.Running)
                return;
            Current = RunPhase.Stopping;
            RaiseChanged(RunPhase.Stopping);
        }
    }

    public void EnterIdle()
    {
        lock (_gate)
        {
            if (Current == RunPhase.Idle)
                return;
            Current = RunPhase.Idle;
            RaiseChanged(RunPhase.Idle);
        }
    }

    private void RaiseChanged(RunPhase phase)
        => PhaseChanged?.Invoke(phase);
}
