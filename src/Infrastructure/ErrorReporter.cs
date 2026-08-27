using System.Windows;

namespace Clicky.Infrastructure;

public static class ErrorReporter
{
    private const int MaxStatusLength = 300;
    private static Action<string>? _uiSink;

    public static void Initialize(Action<string> uiSink) => _uiSink = uiSink;

    public static void Report(Services.LogService log, string message, Exception? ex = null,
        bool showDialog = false)
    {
        log.Error(message, ex);

        var sink = Volatile.Read(ref _uiSink);
        if (sink is null)
            return;
        try
        {
            sink(Truncate(ex is null ? message : $"{message} ({ex.Message})"));
        }
        catch
        {
        }

        if (showDialog)
        {
            try
            {
                MessageBox.Show(
                    Truncate(ex is null ? message : $"{message}\n\n{ex}"),
                    "Clicky", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
            }
        }
    }

    public static void Warn(Services.LogService log, string message)
    {
        log.Warn(message);
        var sink = Volatile.Read(ref _uiSink);
        if (sink is null)
            return;
        try { sink(Truncate(message)); } catch { }
    }

    private static string Truncate(string text)
        => text.Length <= MaxStatusLength ? text : text[..MaxStatusLength];
}
