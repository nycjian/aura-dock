using AuraDock.Interop;

namespace AuraDock.Services;

public static class TaskbarManager
{
    public static bool IsHiddenByUs { get; private set; }

    public static void SetTaskbarVisible(bool visible)
    {
        int cmd = visible ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE;

        IntPtr primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(primary, cmd);
        }

        // 同时处理副屏任务栏
        IntPtr secondary = IntPtr.Zero;
        while ((secondary = NativeMethods.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(secondary, cmd);
        }

        IsHiddenByUs = !visible;
    }

    public static void RestoreSafety()
    {
        try
        {
            SetTaskbarVisible(true);
        }
        catch
        {
            // never throw on emergency restore
        }
    }
}
