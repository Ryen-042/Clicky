using System.Windows;
using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public class CoordinateMathTests
{
    private static readonly Rect PrimaryOnly = new(0, 0, 1920, 1080);
    private static readonly Rect NegativeSecondary = new(-1920, -1080, 5760, 2160);
    private static readonly Rect TinyDesktop = new(0, 0, 2, 2);

    [Fact]
    public void Normalize_EdgePixels_MapToUshortExtremes()
    {
        var topLeft = CoordinateMath.NormalizeToAbsolute(0, 0, PrimaryOnly);
        var bottomRight = CoordinateMath.NormalizeToAbsolute(1919, 1079, PrimaryOnly);

        Assert.Equal((ushort)0, topLeft.X);
        Assert.Equal((ushort)0, topLeft.Y);
        Assert.Equal((ushort)65535, bottomRight.X);
        Assert.Equal((ushort)65535, bottomRight.Y);
    }

    [Fact]
    public void Normalize_RoundTrip_WithinOnePixel()
    {
        var bounds = NegativeSecondary;
        int[] xs = { -1920, -1000, -1, 0, 1, 1000, 3839 };
        int[] ys = { -1080, -500, -1, 0, 1, 999, 1079 };

        foreach (int x in xs)
        {
            foreach (int y in ys)
            {
                var normalized = CoordinateMath.NormalizeToAbsolute(x, y, bounds);
                var back = CoordinateMath.DenormalizeToPoint(normalized, bounds);
                Assert.InRange(back.X, x - 1, x + 1);
                Assert.InRange(back.Y, y - 1, y + 1);
            }
        }
    }

    [Fact]
    public void Normalize_NegativeMonitorOrigin_MapsToLeftmostPixel()
    {
        var normalized = CoordinateMath.NormalizeToAbsolute(-1920, -1080, NegativeSecondary);

        Assert.Equal((ushort)0, normalized.X);
        Assert.Equal((ushort)0, normalized.Y);
    }

    [Fact]
    public void Normalize_TinyDesktop_DoesNotDivideByZero()
    {
        var p = CoordinateMath.NormalizeToAbsolute(0, 0, TinyDesktop);

        Assert.Equal((ushort)0, p.X);
        Assert.Equal((ushort)0, p.Y);

        var q = CoordinateMath.NormalizeToAbsolute(1, 1, TinyDesktop);
        Assert.Equal((ushort)65535, q.X);
        Assert.Equal((ushort)65535, q.Y);
    }

    [Fact]
    public void IsInBounds_RejectsOutsidePoints_WithGuidance()
    {
        bool ok = CoordinateMath.IsInBounds(2000, 500, PrimaryOnly, out string guidanceX);

        Assert.False(ok);
        Assert.Contains("outside the virtual desktop bounds", guidanceX);
        Assert.Contains("1919", guidanceX);

        ok = CoordinateMath.IsInBounds(500, 1080, PrimaryOnly, out string guidanceY);

        Assert.False(ok);
        Assert.Contains("1079", guidanceY);
    }

    [Fact]
    public void IsInBounds_NegativeLayout_BoundsAreNegative()
    {
        bool inside = CoordinateMath.IsInBounds(-1920, -1080, NegativeSecondary, out _);
        bool outside = CoordinateMath.IsInBounds(4000, 0, NegativeSecondary, out string guidance);

        Assert.True(inside);
        Assert.False(outside);
        Assert.Contains("-1920", guidance);
    }

    [Fact]
    public void ApplyOffset_DisabledRadius_ReturnsExactOrigin()
    {
        var rng = new Random(1234);
        var result = CoordinateMath.ApplyOffset(new Point(500, 300), 0, rng);

        Assert.Equal(500, result.X, 9);
        Assert.Equal(300, result.Y, 9);
    }

    [Fact]
    public void ApplyOffset_Clamped_StaysWithinBoundsAndRadius()
    {
        var rng = new Random(42);
        var origin = new Point(3, 3);
        double radius = 10;

        for (int i = 0; i < 1000; i++)
        {
            var offset = CoordinateMath.ApplyOffset(origin, radius, rng, PrimaryOnly);

            Assert.InRange(offset.X, PrimaryOnly.Left, PrimaryOnly.Right - 1);
            Assert.InRange(offset.Y, PrimaryOnly.Top, PrimaryOnly.Bottom - 1);

            double dx = offset.X - origin.X;
            double dy = offset.Y - origin.Y;
            Assert.True(Math.Sqrt(dx * dx + dy * dy) <= radius + 1e-9,
                $"Clamped point moved further than the allowed radius: {offset}");
        }
    }

    [Fact]
    public void ApplyOffset_Unclamped_StaysWithinRadius()
    {
        var rng = new Random(7);
        var origin = new Point(0, 0);
        double radius = 25;

        for (int i = 0; i < 1000; i++)
        {
            var offset = CoordinateMath.ApplyOffset(origin, radius, rng);
            Assert.InRange(offset.X, -radius, radius);
            Assert.InRange(offset.Y, -radius, radius);
            Assert.True(offset.X * offset.X + offset.Y * offset.Y <= radius * radius + 1e-9);
        }
    }

    [Fact]
    public void ApplyOffset_SpreadsAcrossTheDisc()
    {
        var rng = new Random(99);
        int quadrants = 0;

        for (int i = 0; i < 500; i++)
        {
            var offset = CoordinateMath.ApplyOffset(new Point(0, 0), 50, rng);
            quadrants |= (offset.X >= 0 ? 1 : 2) | (offset.Y >= 0 ? 4 : 8);
        }

        Assert.Equal(0b1111, quadrants);
    }
}
