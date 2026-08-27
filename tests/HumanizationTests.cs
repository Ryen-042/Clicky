using Clicky.Models;
using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public class HumanizationTests
{
    [Fact]
    public void ApplyJitter_ZeroPercent_KeepsDelayExact()
    {
        var rng = new Random(7);

        for (int i = 0; i < 100; i++)
        {
            int result = PlaybackEngine.ApplyJitter(250, 0, rng);
            Assert.Equal(250, result);
        }
    }

    [Fact]
    public void ApplyJitter_NeverExceedsPercentWindow()
    {
        var rng = new Random(42);
        int baseDelay = 400;
        int percent = 20;
        int window = baseDelay * percent / 100;

        for (int i = 0; i < 2000; i++)
        {
            int jittered = PlaybackEngine.ApplyJitter(baseDelay, percent, rng);
            Assert.InRange(jittered, baseDelay - window, baseDelay + window);
        }
    }

    [Fact]
    public void ApplyJitter_CappedAt100ms()
    {
        var rng = new Random(1234);
        int baseDelay = 5_000;
        int percent = 50;
        const double capMs = HumanizationSettings.MaxJitterMs + 1;

        for (int i = 0; i < 2000; i++)
        {
            int jittered = PlaybackEngine.ApplyJitter(baseDelay, percent, rng);
            Assert.InRange(jittered, baseDelay - capMs, baseDelay + capMs);
        }
    }

    [Fact]
    public void ApplyJitter_ClampsToZero_ForTinyDelays()
    {
        var rng = new Random(5);

        for (int i = 0; i < 500; i++)
        {
            int jittered = PlaybackEngine.ApplyJitter(1, 100, rng);
            Assert.InRange(jittered, 0, 101);
        }
    }

    [Fact]
    public void ApplyJitter_ProducesBothDirections_OverManySamples()
    {
        var rng = new Random(99);
        bool sawBelow = false;
        bool sawAbove = false;

        for (int i = 0; i < 1000 && !(sawBelow && sawAbove); i++)
        {
            int jittered = PlaybackEngine.ApplyJitter(1000, 10, rng);
            sawBelow |= jittered < 1000;
            sawAbove |= jittered > 1000;
        }

        Assert.True(sawBelow, "Jitter never produced a shortened delay.");
        Assert.True(sawAbove, "Jitter never produced a lengthened delay.");
    }

    [Fact]
    public void Validate_RejectsOutOfRangeJitterAndRadius()
    {
        var settings = new Clicky.Models.HumanizationSettings
        {
            JitterPercent = -1,
            OffsetRadiusPx = 0,
        };
        var problems = settings.Validate();

        Assert.Equal(2, problems.Count);

        settings.JitterPercent = 101;
        settings.OffsetRadiusPx = 100.5;
        problems = settings.Validate();

        Assert.Equal(2, problems.Count);

        settings.JitterPercent = 20;
        settings.OffsetRadiusPx = 10;
        problems = settings.Validate();

        Assert.Empty(problems);
    }
}
