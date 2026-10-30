namespace Clicky.Models;

public sealed class RunSettings
{
    public const uint MaxCycleCount = 999_999_999;
    public const double MaxDurationSeconds = 86_400;
    public const int MaxStartDelaySeconds = 3_600;

    public RunMode Mode { get; set; } = RunMode.Infinite;
    public uint CycleCount { get; set; } = 1;
    public double DurationSeconds { get; set; } = 60;
    public bool AbortOnManualMove { get; set; } = true;

    /// <summary>Wait between pressing Start and the first action (time to switch windows); 0 = immediately.</summary>
    public int StartDelaySeconds { get; set; } = 5;
    public InputInjectionMethod InputMethod { get; set; } = InputInjectionMethod.SendInput;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (Mode == RunMode.Cycles && (CycleCount < 1 || CycleCount > MaxCycleCount))
            problems.Add($"Cycle count must be between 1 and {MaxCycleCount}.");
        if (Mode == RunMode.Duration && (DurationSeconds <= 0 || DurationSeconds > MaxDurationSeconds))
            problems.Add($"Duration must be between 0 (exclusive) and {MaxDurationSeconds} seconds.");
        if (StartDelaySeconds < 0 || StartDelaySeconds > MaxStartDelaySeconds)
            problems.Add($"Start delay must be between 0 and {MaxStartDelaySeconds} seconds.");
        return problems;
    }
}
