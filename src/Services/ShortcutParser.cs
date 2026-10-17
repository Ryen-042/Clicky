using System.Windows.Input;

namespace Clicky.Services;

/// <summary>Parses and formats profile shortcuts such as "Ctrl+Alt+1" or "Shift+F5".</summary>
public static class ShortcutParser
{
    public static bool TryParse(string? text, out HotkeyModifiers mods, out uint virtualKey,
        out string normalized, out string error)
    {
        mods = HotkeyModifiers.None;
        virtualKey = 0;
        normalized = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Shortcut is empty.";
            return false;
        }

        Key? main = null;
        foreach (string token in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= HotkeyModifiers.Control; continue;
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win" or "windows": mods |= HotkeyModifiers.Win; continue;
            }
            if (main is not null || !KeyNames.TryParse(token, out var key) || KeyNames.IsModifier(key))
            {
                error = $"'{text}' is not a valid shortcut (use e.g. Ctrl+Alt+1 or Shift+F5).";
                return false;
            }
            main = key;
        }

        if (main is not { } mainKey)
        {
            error = "Shortcut needs a non-modifier key (e.g. Ctrl+Alt+1).";
            return false;
        }

        bool isFunctionKey = mainKey is >= Key.F1 and <= Key.F24;
        if (mods == HotkeyModifiers.None && !isFunctionKey)
        {
            error = "Shortcut needs at least one modifier (Ctrl, Alt, Shift or Win) unless it is an F-key.";
            return false;
        }

        virtualKey = (uint)KeyNames.ToVirtualKey(mainKey);
        normalized = Format(mods, mainKey);
        return virtualKey != 0;
    }

    public static string Format(HotkeyModifiers mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (mods.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyNames.Display(key));
        return string.Join('+', parts);
    }
}
