using System.IO;

namespace Clicky.Models;

public sealed class Profile
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxNameLength = 64;

    public string Name { get; set; } = string.Empty;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<ActionRow> Rows { get; set; } = new();
    public RunSettings RunSettings { get; set; } = new();
    public HumanizationSettings Humanization { get; set; } = new();
    public MovementDefaults Movement { get; set; } = new();
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Optional global shortcut (e.g. "Ctrl+Alt+1") that plays this profile directly.</summary>
    public string? Shortcut { get; set; }

    public static bool IsValidFileNameChar(char c)
        => c != '"' && c != '<' && c != '>' && c != '|' && c != ':' && c != '*' && c != '?' && c != '\\' && c != '/'
           && !Path.GetInvalidFileNameChars().Contains(c);

    public static bool TryValidateName(string? name, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Profile name must not be empty.";
            return false;
        }
        if (name.Length > MaxNameLength)
        {
            error = $"Profile name must be at most {MaxNameLength} characters.";
            return false;
        }
        var invalid = name.Where(c => !IsValidFileNameChar(c)).Distinct().ToArray();
        if (invalid.Length > 0)
        {
            error = $"Profile name contains invalid characters: {string.Join(' ', invalid)}";
            return false;
        }
        return true;
    }
}
