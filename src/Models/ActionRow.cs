using System.Windows;

namespace Clicky.Models;

public abstract class ActionRow
{
    public const int MaxDelayMs = 3_600_000;

    /// <summary>Copies a row; <paramref name="newId"/> gives the copy a fresh id (for duplicates).</summary>
    public static ActionRow DeepCopy(ActionRow row, bool newId = false)
    {
        Guid id = newId ? Guid.NewGuid() : row.Id;
        ActionRow copy = row switch
        {
            MoveRow m => new MoveRow
            {
                Id = id,
                X = m.X,
                Y = m.Y,
                DelayMs = m.DelayMs,
                Origin = m.Origin,
                Points = m.Points.Select(p => p with { }).ToList(),
                SpeedMode = m.SpeedMode,
                FixedSpeedPxPerSec = m.FixedSpeedPxPerSec,
                RealTimeScale = m.RealTimeScale,
                EndClickButton = m.EndClickButton,
                StartClickButton = m.StartClickButton,
            },
            KeyRow k => new KeyRow
            {
                Id = id,
                X = k.X,
                Y = k.Y,
                DelayMs = k.DelayMs,
                Origin = k.Origin,
                Keys = k.Keys.ToList(),
                Mode = k.Mode,
                HoldMs = k.HoldMs,
                GapMs = k.GapMs,
            },
            ClickRow c => new ClickRow
            {
                Id = id,
                X = c.X,
                Y = c.Y,
                DelayMs = c.DelayMs,
                Origin = c.Origin,
                Button = c.Button,
            },
            _ => throw new InvalidOperationException($"Unknown row type: {row.GetType().Name}"),
        };
        copy.Enabled = row.Enabled;
        copy.Group = row.Group;
        return copy;
    }

    public Guid Id { get; init; } = Guid.NewGuid();
    public abstract ActionType Type { get; }
    public int X { get; set; }
    public int Y { get; set; }
    public int DelayMs { get; set; }
    public RowOrigin Origin { get; init; } = RowOrigin.Manual;

    /// <summary>Disabled rows stay in the sequence but are skipped during playback.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Optional label that ties rows together (organisation only; no playback effect).</summary>
    public string? Group { get; set; }

    public const int MaxGroupNameLength = 64;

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

public sealed class KeyRow : ActionRow
{
    public const int DefaultHoldMs = 50;
    public const int DefaultGapMs = 50;
    public const int MaxHoldMs = 60_000;
    public const int MaxGapMs = 60_000;

    public override ActionType Type => ActionType.Key;

    /// <summary>Keys to press, in the order they were recorded.</summary>
    public List<System.Windows.Input.Key> Keys { get; set; } = new();
    public KeyMode Mode { get; set; } = KeyMode.Sequence;

    /// <summary>How long each key stays down before it is released again.</summary>
    public int HoldMs { get; set; } = DefaultHoldMs;

    /// <summary>Pause between one key's release and the next key's press (Sequence mode).</summary>
    public int GapMs { get; set; } = DefaultGapMs;

    // A keyboard row has no screen position, so only delay and key settings are checked.
    public override IReadOnlyList<string> Validate(Rect bounds)
    {
        var problems = new List<string>();
        if (DelayMs < 0 || DelayMs > MaxDelayMs)
            problems.Add($"Delay must be between 0 and {MaxDelayMs} ms (got {DelayMs}).");
        if (Keys.Count == 0)
            problems.Add("A keyboard row needs at least one key.");
        if (HoldMs < 0 || HoldMs > MaxHoldMs)
            problems.Add($"Key hold time must be between 0 and {MaxHoldMs} ms (got {HoldMs}).");
        if (GapMs < 0 || GapMs > MaxGapMs)
            problems.Add($"Gap between key presses must be between 0 and {MaxGapMs} ms (got {GapMs}).");
        return problems;
    }
}

public sealed class MoveRow : ActionRow
{
    public override ActionType Type => ActionType.Move;
    public List<PointSample> Points { get; set; } = new();
    public SpeedMode SpeedMode { get; set; } = SpeedMode.Fixed;
    public double FixedSpeedPxPerSec { get; set; } = 500;

    public const double MinRealTimeScale = 0.1;
    public const double MaxRealTimeScale = 10;

    /// <summary>RealTime playback speed multiplier: 2 = twice as fast as recorded.</summary>
    public double RealTimeScale { get; set; } = 1.0;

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
        if (RealTimeScale < MinRealTimeScale || RealTimeScale > MaxRealTimeScale)
            problems.Add($"RealTime speed multiplier must be between {MinRealTimeScale} and {MaxRealTimeScale}.");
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
