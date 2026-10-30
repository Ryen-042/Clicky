using System.Windows.Input;
using Clicky.Models;

namespace Clicky.Services;

/// <summary>Conversions between WPF keys, Win32 virtual keys and human-readable names.</summary>
public static class KeyNames
{
    private static readonly Dictionary<Key, string> Friendly = new()
    {
        [Key.LeftCtrl] = "LCtrl", [Key.RightCtrl] = "RCtrl",
        [Key.LeftAlt] = "LAlt", [Key.RightAlt] = "RAlt",
        [Key.LeftShift] = "LShift", [Key.RightShift] = "RShift",
        [Key.LWin] = "LWin", [Key.RWin] = "RWin",
        [Key.Return] = "Enter", [Key.Escape] = "Esc", [Key.Back] = "Backspace",
        [Key.Prior] = "PageUp", [Key.Next] = "PageDown", [Key.Capital] = "CapsLock",
        [Key.OemComma] = "Comma", [Key.OemPeriod] = "Period", [Key.OemMinus] = "Minus",
        [Key.OemPlus] = "Equals", [Key.OemQuestion] = "Slash", [Key.OemSemicolon] = "Semicolon",
        [Key.OemQuotes] = "Quote", [Key.OemOpenBrackets] = "OpenBracket",
        [Key.OemCloseBrackets] = "CloseBracket", [Key.OemPipe] = "Backslash",
        [Key.OemTilde] = "Backtick",
    };

    private static readonly Dictionary<string, Key> Aliases = BuildAliases();

    private static Dictionary<string, Key> BuildAliases()
    {
        var map = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name) in Friendly)
            map[name] = key;
        map["Ctrl"] = Key.LeftCtrl;
        map["Control"] = Key.LeftCtrl;
        map["Alt"] = Key.LeftAlt;
        map["Shift"] = Key.LeftShift;
        map["Win"] = Key.LWin;
        map["Return"] = Key.Return;
        map["Escape"] = Key.Escape;
        map["Del"] = Key.Delete;
        map["Ins"] = Key.Insert;
        for (int d = 0; d <= 9; d++)
            map[d.ToString()] = Key.D0 + d;
        return map;
    }

    public static bool IsModifier(Key key)
        => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    /// <summary>Row/status text for a key list, e.g. "LCtrl + C", "A → B", "↓ LShift", "↑ LShift".</summary>
    public static string Summarize(IEnumerable<Key> keys, KeyMode mode)
    {
        string names = string.Join(mode == KeyMode.Sequence ? " → " : " + ", keys.Select(Display));
        return mode switch
        {
            KeyMode.Down => "↓ " + names,
            KeyMode.Up => "↑ " + names,
            _ => names,
        };
    }

    public static int ToVirtualKey(Key key) => KeyInterop.VirtualKeyFromKey(key);

    /// <summary>Readable name that <see cref="TryParse"/> maps back to the same key.</summary>
    public static string Display(Key key)
    {
        if (Friendly.TryGetValue(key, out string? friendly))
            return friendly;
        if (key is >= Key.D0 and <= Key.D9)
            return ((int)(key - Key.D0)).ToString();
        return key.ToString();
    }

    public static bool TryParse(string? name, out Key key)
    {
        key = Key.None;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        string trimmed = name.Trim();
        if (Aliases.TryGetValue(trimmed, out key))
            return true;
        // Reject numeric strings: Enum.TryParse would happily turn "5" into an arbitrary key.
        if (!char.IsLetter(trimmed[0]))
            return false;
        return Enum.TryParse(trimmed, ignoreCase: true, out key)
               && Enum.IsDefined(key)
               && key != Key.None;
    }
}
