namespace Clicky.Models;

/// <summary>
/// Profile-level movement speed: used for newly recorded movement rows and pushed to existing
/// rows by the "Apply" button. RealTime replays the recorded timing; Fixed ignores it.
/// </summary>
public sealed class MovementDefaults
{
    public const double MaxFixedSpeedPxPerSec = 100_000;

    public SpeedMode SpeedMode { get; set; } = SpeedMode.RealTime;
    public double FixedSpeedPxPerSec { get; set; } = 500;
    public double RealTimeScale { get; set; } = 1.0;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (FixedSpeedPxPerSec <= 0 || FixedSpeedPxPerSec > MaxFixedSpeedPxPerSec)
            problems.Add($"Movement speed must be between 0 (exclusive) and {MaxFixedSpeedPxPerSec} px/s.");
        if (RealTimeScale < MoveRow.MinRealTimeScale || RealTimeScale > MoveRow.MaxRealTimeScale)
            problems.Add($"Movement speed multiplier must be between {MoveRow.MinRealTimeScale} and {MoveRow.MaxRealTimeScale}.");
        return problems;
    }
}
