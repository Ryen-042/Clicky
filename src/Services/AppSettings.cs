using System.IO;
using System.Text.Json;
using Clicky.Infrastructure;

namespace Clicky.Services;

/// <summary>
/// App-wide preferences (theme, always-on-top, keyboard shortcuts). They are not part of a
/// profile; they live in <c>settings.json</c> next to the executable.
/// </summary>
public static class AppSettings
{
    private sealed class Data
    {
        public bool DarkMode { get; set; } = true;
        public bool AlwaysOnTop { get; set; } = true;

        /// <summary>Overrides of the built-in shortcuts, keyed by <see cref="HotkeyId"/> name.</summary>
        public Dictionary<string, string> Shortcuts { get; set; } = new();
    }

    private static Data _data = new();

    private static string SettingsPath => Path.Combine(AppPaths.BaseDirectory, "settings.json");

    public static bool DarkMode
    {
        get => _data.DarkMode;
        set { _data.DarkMode = value; Save(); }
    }

    public static bool AlwaysOnTop
    {
        get => _data.AlwaysOnTop;
        set { _data.AlwaysOnTop = value; Save(); }
    }

    /// <summary>Reads the file; a missing or unreadable file leaves the defaults.</summary>
    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(SettingsPath)) ?? new Data();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _data = new Data();
        }
        _data.Shortcuts ??= new();
    }

    /// <summary>Shortcut text for <paramref name="id"/> ("F9", "Ctrl+Shift+R", ...).</summary>
    public static string Shortcut(HotkeyId id)
        => _data.Shortcuts.TryGetValue(id.ToString(), out string? text)
            && ShortcutParser.TryParse(text, out _, out _, out string normalized, out _)
            ? normalized
            : HotkeyMap.DefaultText(id);

    /// <summary>Stores a custom shortcut; <c>null</c> restores the default.</summary>
    public static void SetShortcut(HotkeyId id, string? text)
    {
        if (text is null || text == HotkeyMap.DefaultText(id))
            _data.Shortcuts.Remove(id.ToString());
        else
            _data.Shortcuts[id.ToString()] = text;
        Save();
    }

    /// <summary>Global-hotkey bindings for every built-in action using the current shortcuts.</summary>
    public static IReadOnlyList<VKBinding> BuildBindings()
        => Enum.GetValues<HotkeyId>().Select(id =>
        {
            ShortcutParser.TryParse(Shortcut(id), out var mods, out uint vk, out string text, out _);
            return new VKBinding(id, text, vk, mods);
        }).ToList();

    private static void Save()
    {
        try { File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_data)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
