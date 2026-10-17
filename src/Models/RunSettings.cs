namespace Clicky.Models;

public sealed class RunSettings
{
    public const uint MaxCycleCount = 999_999_999;
    public const double MaxDurationSeconds = 86_400;

    public RunMode Mode { get; set; } = RunMode.Infinite;
    public uint CycleCount { get; set; } = 1;
    public double DurationSeconds { get; set; } = 60;
    public bool AbortOnManualMove { get; set; }
    public InputInjectionMethod InputMethod { get; set; } = InputInjectionMethod.SendInput;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (Mode == RunMode.Cycles && (CycleCount < 1 || CycleCount > MaxCycleCount))
            problems.Add($"Cycle count must be between 1 and {MaxCycleCount}.");
        if (Mode == RunMode.Duration && (DurationSeconds <= 0 || DurationSeconds > MaxDurationSeconds))
            problems.Add($"Duration must be between 0 (exclusive) and {MaxDurationSeconds} seconds.");
        return problems;
    }
}
