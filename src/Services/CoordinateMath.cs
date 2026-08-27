using System.Windows;

namespace Clicky.Services;

public readonly record struct Point16(ushort X, ushort Y);

public static class CoordinateMath
{
    public static Point16 NormalizeToAbsolute(int x, int y, Rect bounds)
    {
        double nx = Math.Round((x - bounds.Left) * 65535.0 / (bounds.Width - 1));
        double ny = Math.Round((y - bounds.Top) * 65535.0 / (bounds.Height - 1));
        return new Point16(ClampToUshort(nx), ClampToUshort(ny));
    }

    public static Point DenormalizeToPoint(Point16 normalized, Rect bounds)
    {
        double px = Math.Round(bounds.Left + normalized.X * (bounds.Width - 1) / 65535.0);
        double py = Math.Round(bounds.Top + normalized.Y * (bounds.Height - 1) / 65535.0);
        px = Math.Clamp(px, bounds.Left, bounds.Right - 1);
        py = Math.Clamp(py, bounds.Top, bounds.Bottom - 1);
        return new Point(px, py);
    }

    public static bool IsInBounds(int x, int y, Rect bounds, out string guidance)
    {
        guidance = string.Empty;
        if (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom)
            return true;
        guidance =
            $"Coordinate ({x}, {y}) is outside the virtual desktop bounds "
            + $"X [{(int)bounds.Left}..{(int)bounds.Right - 1}], Y [{(int)bounds.Top}..{(int)bounds.Bottom - 1}].";
        return false;
    }

    public static Point ApplyOffset(Point origin, double radiusPx, Random rng)
    {
        double angle = rng.NextDouble() * 2 * Math.PI;
        double radius = radiusPx * Math.Sqrt(rng.NextDouble());
        return new Point(
            origin.X + radius * Math.Cos(angle),
            origin.Y + radius * Math.Sin(angle));
    }

    public static Point ApplyOffset(Point origin, double radiusPx, Random rng, Rect bounds)
    {
        var offset = ApplyOffset(origin, radiusPx, rng);
        double x = Math.Clamp(offset.X, bounds.Left, bounds.Right - 1);
        double y = Math.Clamp(offset.Y, bounds.Top, bounds.Bottom - 1);
        return new Point(x, y);
    }

    private static ushort ClampToUshort(double value)
        => (ushort)Math.Clamp(value, 0, ushort.MaxValue);
}
