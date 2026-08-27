namespace Clicky.Models;

public readonly record struct PointSample(int X, int Y, int TOffsetMs)
{
    public static bool IsNonDecreasing(IReadOnlyList<PointSample> points)
    {
        for (int i = 1; i < points.Count; i++)
        {
            if (points[i].TOffsetMs < points[i - 1].TOffsetMs)
                return false;
        }
        return true;
    }

    public static bool AllInBounds(IReadOnlyList<PointSample> points, System.Windows.Rect bounds)
    {
        foreach (var p in points)
        {
            if (p.X < bounds.Left || p.X >= bounds.Right || p.Y < bounds.Top || p.Y >= bounds.Bottom)
                return false;
        }
        return true;
    }
}
