using System;
using System.Runtime.InteropServices;

internal static class DpiUtil
{
    // Windows 10+ : PerMonitorV2
    // -4 = DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
    private static readonly IntPtr PER_MONITOR_V2 = new IntPtr(-4);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    // Windows 8.1 fallback
    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(PROCESS_DPI_AWARENESS value);

    private enum PROCESS_DPI_AWARENESS
    {
        Process_DPI_Unaware = 0,
        Process_System_DPI_Aware = 1,
        Process_Per_Monitor_DPI_Aware = 2
    }

    // Windows 7 fallback
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    public static void EnableDpiAwareness()
    {
        // Try Win10+ PerMonitorV2
        try
        {
            if (SetProcessDpiAwarenessContext(PER_MONITOR_V2))
                return;
        }
        catch { }

        // Try Win8.1 PerMonitor
        try
        {
            SetProcessDpiAwareness(PROCESS_DPI_AWARENESS.Process_Per_Monitor_DPI_Aware);
            return;
        }
        catch { }

        // Try Win7 System DPI aware
        try
        {
            SetProcessDPIAware();
        }
        catch { }
    }
}
