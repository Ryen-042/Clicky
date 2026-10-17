using System.IO;
using System.Text.Json;
using System.Windows;
using Clicky.Infrastructure;

namespace Clicky.Services;

/// <summary>
/// App-wide light/dark theme. The choice is an app preference (not part of a profile), stored
/// in <c>settings.json</c> next to the executable; dark is the default.
/// </summary>
public static class ThemeService
{
    private sealed record Settings(bool DarkMode = true);

    private static string SettingsPath => Path.Combine(AppPaths.BaseDirectory, "settings.json");

    public static bool IsDark { get; private set; } = true;

    /// <summary>Reads the saved preference (dark if missing or unreadable) and applies it.</summary>
    public static void Initialize()
    {
        try
        {
            if (File.Exists(SettingsPath))
                IsDark = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath))?.DarkMode ?? true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            IsDark = true;
        }
        Apply();
    }

    public static void SetDark(bool dark)
    {
        if (dark == IsDark)
            return;
        IsDark = dark;
        Apply();
        try { File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings(dark))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Apply()
    {
        if (Application.Current is { } app)
            app.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
    }
}
