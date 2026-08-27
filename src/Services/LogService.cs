using System.IO;
using System.Text;
using System.Threading.Channels;

namespace Clicky.Services;

public interface ILogService
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
}

public sealed class LogService : ILogService, IDisposable
{
    private const int RetentionDays = 7;
    private readonly Channel<Entry> _channel = Channel.CreateUnbounded<Entry>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writerTask;
    private readonly string _logsDirectory;

    private sealed record Entry(string Level, string Message);

    public LogService()
    {
        _logsDirectory = Infrastructure.AppPaths.LogsDirectory;
        TryCleanupRetention();
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void Info(string message) => Post("INFO", message);

    public void Warn(string message) => Post("WARN", message);

    public void Error(string message, Exception? ex = null)
        => Post("ERROR", ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");

    private void Post(string level, string message)
    {
        try
        {
            _channel.Writer.TryWrite(new Entry(level, message));
        }
        catch
        {
        }
    }

    private async Task WriteLoopAsync()
    {
        string? currentDate = null;
        FileStream? stream = null;
        try
        {
            await foreach (var entry in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    var now = DateTimeOffset.UtcNow;
                    string date = now.ToString("yyyyMMdd");
                    if (stream is null || !string.Equals(date, currentDate, StringComparison.Ordinal))
                    {
                        stream?.Dispose();
                        stream = null;
                        Directory.CreateDirectory(_logsDirectory);
                        string path = Path.Combine(_logsDirectory, $"clicky-{date}.log");
                        stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                        currentDate = date;
                    }
                    byte[] line = Encoding.UTF8.GetBytes(
                        $"{now:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} [{entry.Level}] {entry.Message}{Environment.NewLine}");
                    await stream.WriteAsync(line).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        finally
        {
            try { stream?.Dispose(); } catch { }
        }
    }

    private void TryCleanupRetention()
    {
        try
        {
            if (!Directory.Exists(_logsDirectory))
                return;
            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
            foreach (string file in Directory.GetFiles(_logsDirectory, "clicky-*.log"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length >= 13 && DateTimeOffset.TryParseExact(
                        name.AsSpan(7, 8), "yyyyMMdd", null,
                        System.Globalization.DateTimeStyles.AssumeUniversal,
                        out DateTimeOffset date) && date < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        try
        {
            _channel.Writer.TryComplete();
            _writerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }
    }
}
