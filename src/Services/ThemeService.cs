using System.Windows;

namespace Clicky.Services;

/// <summary>Applies the Fluent light/dark theme chosen in <see cref="AppSettings"/>.</summary>
public static class ThemeService
{
    public static bool IsDark => AppSettings.DarkMode;

    public static void Initialize() => Apply();

    public static void SetDark(bool dark)
    {
        if (dark == AppSettings.DarkMode)
            return;
        AppSettings.DarkMode = dark;
        Apply();
    }

    private static void Apply()
    {
        if (Application.Current is { } app)
            app.ThemeMode = AppSettings.DarkMode ? ThemeMode.Dark : ThemeMode.Light;
    }
}
