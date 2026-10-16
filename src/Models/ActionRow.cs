using System.Windows;

namespace Clicky.Models;

public abstract class ActionRow
{
    public const int MaxDelayMs = 3_600_000;

    public static ActionRow DeepCopy(ActionRow row)
        => row switch
        {
            MoveRow m => new MoveRow
            {
                Id = m.Id,
                X = m.X,
                Y = m.Y,
                DelayMs = m.DelayMs,
                Origin = m.Origin,
                Points = m.Points.Select(p => p with { }).ToList(),
                SpeedMode = m.SpeedMode,
                FixedSpeedPxPerSec = m.FixedSpeedPxPerSec,
                EndClickButton = m.EndClickButton,
                StartClickButton = m.StartClickButton,
            },
            ClickRow c => new ClickRow
            {
                Id = c.Id,
                X = c.X,
                Y = c.Y,
                DelayMs = c.DelayMs,
                Origin = c.Origin,
                Button = c.Button,
            },
            _ => throw new InvalidOperationException($"Unknown row type: {row.GetType().Name}"),
        };

    public Guid Id { get; init; } = Guid.NewGuid();
    public abstract ActionType Type { get; }
    public int X { get; set; }
    public int Y { get; set; }
    public int DelayMs { get; set; }
    public RowOrigin Origin { get; init; } = RowOrigin.Manual;

    public virtual IReadOnlyList<string> Validate(Rect bounds)
    {
        var problems = new List<string>();
        if (!IsInBounds(X, Y, bounds))
            problems.Add(
                $"X/Y ({X}, {Y}) is outside the virtual desktop bounds "
                + $"X [{(int)bounds.Left}..{(int)bounds.Right - 1}], Y [{(int)bounds.Top}..{(int)bounds.Bottom - 1}].");
        if (DelayMs < 0 || DelayMs > MaxDelayMs)
            problems.Add($"Delay must be between 0 and {MaxDelayMs} ms (got {DelayMs}).");
        return problems;
    }

    protected static bool IsInBounds(int x, int y, Rect bounds)
        => x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;
}

public sealed class ClickRow : ActionRow
{
    public override ActionType Type => ActionType.Click;
    public MouseButton Button { get; set; } = MouseButton.Left;
}

public sealed class MoveRow : ActionRow
{
    public override ActionType Type => ActionType.Move;
    public List<PointSample> Points { get; set; } = new();
    public SpeedMode SpeedMode { get; set; } = SpeedMode.Fixed;
    public double FixedSpeedPxPerSec { get; set; } = 500;
    public MouseButton? EndClickButton { get; set; }
    public MouseButton? StartClickButton { get; set; }

    public void SetEndpoint(int newX, int newY)
    {
        if (Points.Count == 0)
        {
            X = newX;
            Y = newY;
            return;
        }

        var last = Points[^1];
        int shiftX = newX - last.X;
        int shiftY = newY - last.Y;
        Points[^1] = last with { X = newX, Y = newY };

        // Shift intermediate points by a share of the endpoint's move that grows along
        // the path. The start stays put and the recorded shape (curves, wiggles) is
        // kept instead of being flattened into a straight line.
        for (int i = 1; i < Points.Count - 1; i++)
        {
            double fraction = last.TOffsetMs > 0
                ? (double)Points[i].TOffsetMs / last.TOffsetMs
                : (double)i / (Points.Count - 1);
            Points[i] = Points[i] with
            {
                X = Points[i].X + (int)Math.Round(shiftX * fraction),
                Y = Points[i].Y + (int)Math.Round(shiftY * fraction),
            };
        }

        X = newX;
        Y = newY;
    }

    public override IReadOnlyList<string> Validate(Rect bounds)
    {
        var problems = new List<string>(base.Validate(bounds));
        if (FixedSpeedPxPerSec <= 0)
            problems.Add("Fixed speed must be greater than 0 px/second.");
        if (Points.Count < 2)
        {
            problems.Add("A movement row needs at least 2 path points.");
        }
        else
        {
            for (int i = 1; i < Points.Count; i++)
            {
                if (Points[i].TOffsetMs < Points[i - 1].TOffsetMs)
                {
                    problems.Add("Path point offsets must be non-decreasing.");
                    break;
                }
            }
            if (Points.Any(p => p.TOffsetMs < 0))
                problems.Add("Path point offsets must be >= 0 ms.");
            var last = Points[^1];
            if (last.X != X || last.Y != Y)
                problems.Add($"The final path point must equal the row endpoint ({X}, {Y}).");
            if (!PointSample.AllInBounds(Points, bounds))
                problems.Add(
                    "One or more path points are outside the virtual desktop bounds "
                    + $"X [{(int)bounds.Left}..{(int)bounds.Right - 1}], Y [{(int)bounds.Top}..{(int)bounds.Bottom - 1}].");
        }
        return problems;
    }
}
