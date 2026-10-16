using System.Runtime.InteropServices;

namespace Clicky.Services;

/// <summary>Raises the system timer resolution for the lifetime of the instance.</summary>
internal sealed class TimerResolution : IDisposable
{
    private readonly uint _milliseconds;

    public TimerResolution(uint milliseconds)
    {
        _milliseconds = milliseconds;
        _ = timeBeginPeriod(_milliseconds);
    }

    public void Dispose() => _ = timeEndPeriod(_milliseconds);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);
}
