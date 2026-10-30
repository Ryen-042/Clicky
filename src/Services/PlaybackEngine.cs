using System.Diagnostics;
using System.Windows;
using Clicky.Models;

namespace Clicky.Services;

public sealed record SequencePlan(
    IReadOnlyList<ActionRow> Rows,
    RunSettings RunSettings,
    HumanizationSettings Humanization);

public sealed class PlaybackEngine : IDisposable
{
    private readonly IInputInjector _injector;
    private readonly RunStateService _state;
    private readonly IVirtualDesktopMetrics _desktop;
    private readonly LogService _log;
    private readonly Random _rng = new();

    // A cycle that does no waiting would otherwise spin the CPU and flood the target
    // with input; every cycle is stretched to at least this long.
    internal const int MinCycleMs = 50;

    private Thread? _runThread;
    private CancellationTokenSource? _killCts;
    private volatile bool _gracefulStopRequested;
    private volatile bool _abortOnManualMove;

    public PlaybackEngine(IInputInjector injector, RunStateService state,
        IVirtualDesktopMetrics desktop, LogService log)
    {
        _injector = injector;
        _state = state;
        _desktop = desktop;
        _log = log;
    }

    public bool IsRunning => _state.Current != RunPhase.Idle;

    public bool TryStart(SequencePlan plan)
    {
        if (!plan.Rows.Any(r => r.Enabled))
            return false;

        var settingsCopy = Clone(plan.RunSettings);
        var humanizationCopy = Clone(plan.Humanization);
        var rowsCopy = plan.Rows.Select(CloneRow).ToList();
        var bounded = new SequencePlan(rowsCopy, settingsCopy, humanizationCopy);

        if (!_state.EnterRunning(bounded.RunSettings.Mode))
            return false;

        _gracefulStopRequested = false;
        _abortOnManualMove = bounded.RunSettings.AbortOnManualMove;
        _injector.Method = bounded.RunSettings.InputMethod;
        _log.Info($"Run input method: {bounded.RunSettings.InputMethod}.");
        _killCts?.Dispose();
        _killCts = new CancellationTokenSource();

        var token = _killCts.Token;
        _runThread = new Thread(() => RunLoop(bounded, token))
        {
            Name = "Clicky-Playback",
            IsBackground = true,
        };
        _runThread.Start();
        return true;
    }

    public void RequestGracefulStop()
    {
        if (_state.Current != RunPhase.Running)
            return;
        _gracefulStopRequested = true;
        _state.EnterStopping();
    }

    public void Kill()
    {
        var cts = _killCts;
        if (cts is null)
            return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void NotifyPhysicalMove()
    {
        if (_abortOnManualMove)
        {
            _log.Warn("Abort-on-manual-move triggered: physical movement detected during run.");
            Kill();
        }
    }

    private void RunLoop(SequencePlan plan, CancellationToken kill)
    {
        try
        {
            // Sleep() otherwise rounds up to ~15.6 ms, which distorts recorded timing.
            using var timer = new TimerResolution(1);
            Execute(plan, kill);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("Playback run failed.", ex);
        }
        finally
        {
            // A Down row without a matching Up must never leave a key stuck down.
            try { _injector.ReleaseHeldKeys(); } catch (Exception ex) { _log.Error("Releasing held keys failed.", ex); }
            _abortOnManualMove = false;
            _killCts?.Dispose();
            _killCts = null;
            _state.EnterIdle();
        }
    }

    private void Execute(SequencePlan plan, CancellationToken kill)
    {
        var bounds = _desktop.PhysicalBounds;
        long deadlineTicks = plan.RunSettings.Mode == RunMode.Duration
            ? Stopwatch.GetTimestamp() + (long)(plan.RunSettings.DurationSeconds * Stopwatch.Frequency)
            : 0;
        uint cycles = plan.RunSettings.Mode == RunMode.Cycles
            ? Math.Max(1u, plan.RunSettings.CycleCount)
            : uint.MaxValue;

        for (uint cycle = 0; cycle < cycles; cycle++)
        {
            long cycleStart = Stopwatch.GetTimestamp();
            foreach (var row in plan.Rows)
            {
                if (kill.IsCancellationRequested || _gracefulStopRequested)
                    return;
                if (!row.Enabled)
                    continue;
                if (plan.RunSettings.Mode == RunMode.Duration
                    && Stopwatch.GetTimestamp() >= deadlineTicks)
                    return;

                ExecuteRow(row, plan.Humanization, bounds, kill);
                if (kill.IsCancellationRequested)
                    return;
            }

            if (plan.RunSettings.Mode == RunMode.Duration
                && Stopwatch.GetTimestamp() >= deadlineTicks)
                return;

            long elapsedMs = (Stopwatch.GetTimestamp() - cycleStart) * 1000 / Stopwatch.Frequency;
            if (elapsedMs < MinCycleMs && !WaitInterruptible((int)(MinCycleMs - elapsedMs), kill))
                return;
        }
    }

    private void ExecuteRow(ActionRow row, HumanizationSettings humanization, Rect bounds, CancellationToken kill)
    {
        int delay = row.DelayMs;
        if (humanization.DelayJitterEnabled && delay > 0)
            delay = ApplyJitter(delay, humanization.JitterPercent, _rng);

        if (!WaitInterruptible(delay, kill))
            return;

        switch (row)
        {
            case ClickRow click:
            {
                int x = click.X;
                int y = click.Y;
                if (humanization.PositionOffsetEnabled)
                {
                    var offset = CoordinateMath.ApplyOffset(
                        new Point(x, y), humanization.OffsetRadiusPx, _rng, bounds);
                    x = (int)Math.Round(offset.X);
                    y = (int)Math.Round(offset.Y);
                }
                _injector.Click(click.Button, x, y);
                _log.Info($"Click {click.Button} at ({x}, {y}).");
                break;
            }
            case KeyRow keys:
            {
                int hold = keys.HoldMs;
                int gap = keys.GapMs;
                if (humanization.DelayJitterEnabled)
                {
                    if (hold > 0)
                        hold = ApplyJitter(hold, humanization.JitterPercent, _rng);
                    if (gap > 0)
                        gap = ApplyJitter(gap, humanization.JitterPercent, _rng);
                }
                _log.Info($"Keys {keys.Mode}: {string.Join(' ', keys.Keys.Select(KeyNames.Display))}.");
                _injector.SendKeys(keys.Keys, keys.Mode, hold, gap, kill);
                break;
            }
            case MoveRow move:
                if (move.StartClickButton is { } startButton)
                {
                    _log.Info($"Playback MoveRow -> SendDrag: {move.Points.Count} pts, button={startButton}, "
                        + $"mode={move.SpeedMode}, fixedSpeed={move.FixedSpeedPxPerSec}px/s.");
                    _injector.SendDrag(startButton, move.Points, move.SpeedMode, move.FixedSpeedPxPerSec, kill, move.RealTimeScale);
                }
                else
                {
                    _log.Info($"Playback MoveRow -> SendPath: {move.Points.Count} pts, mode={move.SpeedMode}, "
                        + $"fixedSpeed={move.FixedSpeedPxPerSec}px/s.");
                    _injector.SendPath(move.Points, move.SpeedMode, move.FixedSpeedPxPerSec, kill, move.RealTimeScale);
                }
                break;
        }
    }

    internal static int ApplyJitter(int baseDelayMs, int jitterPercent, Random rng)
    {
        double percent = Math.Clamp(jitterPercent, 0, 100) / 100.0 * baseDelayMs;
        double capped = Math.Min(percent, HumanizationSettings.MaxJitterMs);
        double delta = (rng.NextDouble() * 2 - 1) * capped;
        return Math.Max(0, baseDelayMs + (int)Math.Round(delta));
    }

    private bool WaitInterruptible(int milliseconds, CancellationToken kill)
    {
        int remaining = Math.Max(0, milliseconds);
        while (remaining > 0 && !kill.IsCancellationRequested && !_gracefulStopRequested)
        {
            int slice = Math.Min(remaining, 20);
            Thread.Sleep(slice);
            remaining -= slice;
        }
        // A graceful stop interrupts the wait too — the action it was waiting for must
        // NOT run, so report "don't proceed" for either kind of stop.
        return !kill.IsCancellationRequested && !_gracefulStopRequested;
    }

    private static ActionRow CloneRow(ActionRow row) => ActionRow.DeepCopy(row);

    private static RunSettings Clone(RunSettings s)
        => new()
        {
            Mode = s.Mode,
            CycleCount = s.CycleCount,
            DurationSeconds = s.DurationSeconds,
            AbortOnManualMove = s.AbortOnManualMove,
            StartDelaySeconds = s.StartDelaySeconds,
            InputMethod = s.InputMethod,
        };

    private static HumanizationSettings Clone(HumanizationSettings h)
        => new()
        {
            DelayJitterEnabled = h.DelayJitterEnabled,
            JitterPercent = h.JitterPercent,
            PositionOffsetEnabled = h.PositionOffsetEnabled,
            OffsetRadiusPx = h.OffsetRadiusPx,
        };

    public void Dispose()
    {
        try
        {
            Kill();
            _runThread?.Join(TimeSpan.FromSeconds(3));
            _runThread = null;
        }
        catch
        {
        }
    }
}
