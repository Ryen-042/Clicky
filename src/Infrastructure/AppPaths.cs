using System.IO;

namespace Clicky.Infrastructure;

public static class AppPaths
{
    public static string BaseDirectory { get; } = AppContext.BaseDirectory;

    public static string ProfilesDirectory => Path.Combine(BaseDirectory, "Profiles");

    public static string LogsDirectory => Path.Combine(BaseDirectory, "Logs");

    public static string EnsureProfilesDirectory()
    {
        Directory.CreateDirectory(ProfilesDirectory);
        return ProfilesDirectory;
    }

    public static string EnsureLogsDirectory()
    {
        Directory.CreateDirectory(LogsDirectory);
        return LogsDirectory;
    }
}
