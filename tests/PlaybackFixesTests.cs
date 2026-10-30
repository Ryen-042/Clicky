using System.Windows;
using Clicky.Models;
using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public class PlaybackFixesTests
{
    private sealed class FakeDesktop : IVirtualDesktopMetrics
    {
        public Rect PhysicalBounds => new(0, 0, 1920, 1080);
    }

    private sealed class FakeInjector : IInputInjector
    {
        public int Clicks;
        public void Click(MouseButton button, int x, int y) => Interlocked.Increment(ref Clicks);
        public void MoveTo(int x, int y) { }
        public InputInjectionMethod Method { get; set; } = InputInjectionMethod.SendInput;
        public void SendPath(IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec, CancellationToken kill, double realTimeScale = 1.0) { }
        public void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec, CancellationToken kill, double realTimeScale = 1.0) { }
        public int KeyCalls;
        public int LastHold;
        public int LastGap;
        public void ReleaseHeldKeys() { }

        public void SendKeys(IReadOnlyList<System.Windows.Input.Key> keys, KeyMode mode, int holdMs, int gapMs, CancellationToken kill)
        {
            Interlocked.Increment(ref KeyCalls);
            LastHold = holdMs;
            LastGap = gapMs;
        }
    }

    private static (PlaybackEngine engine, FakeInjector injector, RunStateService state, LogService log) Create()
    {
        var injector = new FakeInjector();
        var state = new RunStateService();
        var log = new LogService();
        return (new PlaybackEngine(injector, state, new FakeDesktop(), log), injector, state, log);
    }

    private static SequencePlan Plan(RunMode mode, params ActionRow[] rows)
        => new(rows, new RunSettings { Mode = mode, CycleCount = 1, DurationSeconds = 5 }, new HumanizationSettings());

    private static void WaitIdle(RunStateService state)
        => SpinWait.SpinUntil(() => state.Current == RunPhase.Idle, TimeSpan.FromSeconds(5));

    [Fact]
    public void DisabledRows_AreSkipped_AndAllDisabledPlanDoesNotStart()
    {
        var (engine, injector, state, log) = Create();
        using (log)
        using (engine)
        {
            Assert.False(engine.TryStart(Plan(RunMode.Cycles, new ClickRow { X = 1, Y = 1, Enabled = false })));

            Assert.True(engine.TryStart(Plan(RunMode.Cycles,
                new ClickRow { X = 1, Y = 1, Enabled = false },
                new ClickRow { X = 2, Y = 2 })));
            WaitIdle(state);
            Assert.Equal(1, injector.Clicks);
        }
    }

    [Fact]
    public void GracefulStop_DuringDelay_DoesNotFireTheWaitingAction()
    {
        var (engine, injector, state, log) = Create();
        using (log)
        using (engine)
        {
            Assert.True(engine.TryStart(Plan(RunMode.Cycles,
                new ClickRow { X = 10, Y = 10, DelayMs = 3000 })));
            Thread.Sleep(150);
            engine.RequestGracefulStop();
            WaitIdle(state);

            Assert.Equal(RunPhase.Idle, state.Current);
            Assert.Equal(0, injector.Clicks);
        }
    }

    [Fact]
    public void KeyRow_IsPlayedThroughTheInjector_WithItsTimings()
    {
        var (engine, injector, state, log) = Create();
        using (log)
        using (engine)
        {
            Assert.True(engine.TryStart(Plan(RunMode.Cycles, new KeyRow
            {
                Keys = { System.Windows.Input.Key.A, System.Windows.Input.Key.B },
                HoldMs = 80,
                GapMs = 120,
            })));
            WaitIdle(state);

            Assert.Equal(1, injector.KeyCalls);
            Assert.Equal(80, injector.LastHold);
            Assert.Equal(120, injector.LastGap);
        }
    }

    [Fact]
    public void ZeroDelayLoop_IsThrottledToMinimumCycleTime()
    {
        var (engine, injector, state, log) = Create();
        using (log)
        using (engine)
        {
            Assert.True(engine.TryStart(Plan(RunMode.Infinite, new ClickRow { X = 5, Y = 5 })));
            Thread.Sleep(500);
            engine.Kill();
            WaitIdle(state);

            // Unthrottled this would be many thousands of clicks.
            Assert.InRange(injector.Clicks, 1, 500 / PlaybackEngine.MinCycleMs + 3);
        }
    }

    [Fact]
    public void SetEndpoint_KeepsPathShape_AndStartPoint()
    {
        var move = new MoveRow
        {
            X = 100, Y = 0,
            Points = new List<PointSample>
            {
                new(0, 0, 0), new(50, 40, 50), new(100, 0, 100),
            },
        };

        move.SetEndpoint(200, 0);

        Assert.Equal(new PointSample(0, 0, 0), move.Points[0]);
        Assert.Equal(new PointSample(200, 0, 100), move.Points[^1]);
        // The wiggle (non-zero Y) survives; the middle point moved by half the shift.
        Assert.Equal(40, move.Points[1].Y);
        Assert.Equal(100, move.Points[1].X);
    }

    [Fact]
    public void ValidateEnabled_IgnoresValuesOfDisabledFeatures()
    {
        var settings = new HumanizationSettings { JitterPercent = 500, OffsetRadiusPx = 0 };
        Assert.NotEmpty(settings.Validate());
        Assert.Empty(settings.ValidateEnabled());

        settings.DelayJitterEnabled = true;
        Assert.Single(settings.ValidateEnabled());
    }

    [Fact]
    public void WaitUntil_ReturnsFalseWhenKilled_AndTrueWhenReached()
    {
        using var cts = new CancellationTokenSource();
        long soon = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 100;
        Assert.True(InputInjector.WaitUntil(soon, cts.Token));

        cts.Cancel();
        long later = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * 5;
        Assert.False(InputInjector.WaitUntil(later, cts.Token));
    }
}

public class PauseTrimTests
{
    [Theory]
    [InlineData(5000, true, 500, 500)]
    [InlineData(200, true, 500, 200)]
    [InlineData(5000, false, 500, 5000)]
    [InlineData(5000, true, 0, 0)]
    public void ApplyPauseTrim_CapsOnlyWhenEnabled(int delay, bool trim, int cap, int expected)
        => Assert.Equal(expected, Clicky.ViewModels.MainViewModel.ApplyPauseTrim(delay, trim, cap));
}
