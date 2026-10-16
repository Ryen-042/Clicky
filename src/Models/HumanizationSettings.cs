namespace Clicky.Models;

public sealed class HumanizationSettings
{
    public const int MinJitterPercent = 0;
    public const int MaxJitterPercent = 100;
    public const double MinOffsetRadiusPx = 1;
    public const double MaxOffsetRadiusPx = 100;
    public const double MaxJitterMs = 100;

    public bool DelayJitterEnabled { get; set; }
    public int JitterPercent { get; set; } = 20;
    public bool PositionOffsetEnabled { get; set; }
    public double OffsetRadiusPx { get; set; } = 10;

    /// <summary>Like <see cref="Validate"/>, but ignores the values of disabled features.</summary>
    public IReadOnlyList<string> ValidateEnabled()
        => Validate().Where(p =>
                (DelayJitterEnabled || !p.StartsWith("Jitter", StringComparison.Ordinal))
                && (PositionOffsetEnabled || !p.StartsWith("Offset", StringComparison.Ordinal)))
            .ToList();

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (JitterPercent is < MinJitterPercent or > MaxJitterPercent)
            problems.Add($"Jitter percent must be between {MinJitterPercent} and {MaxJitterPercent}.");
        if (OffsetRadiusPx is < MinOffsetRadiusPx or > MaxOffsetRadiusPx)
            problems.Add($"Offset radius must be between {MinOffsetRadiusPx} and {MaxOffsetRadiusPx} px.");
        return problems;
    }
}
