using System.Runtime.InteropServices;
using System.Windows;

namespace Clicky.Services;

public interface IVirtualDesktopMetrics
{
    Rect PhysicalBounds { get; }
}

public sealed class VirtualDesktopMetrics : IVirtualDesktopMetrics
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public Rect PhysicalBounds
    {
        get
        {
            int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            return new Rect(x, y, w, h);
        }
    }
}
