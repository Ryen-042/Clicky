namespace Clicky.Models;

/// <summary>Result of the "Add keys" dialog: what to press and how fast.</summary>
public sealed record KeySequenceSpec(
    IReadOnlyList<System.Windows.Input.Key> Keys,
    KeyMode Mode,
    int HoldMs,
    int GapMs);
