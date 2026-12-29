using AuraDock.Interop;
using AuraDock.Models;
using System.Windows.Forms;

namespace AuraDock.Services;

public class AutoHideController
{
    private DateTime? _edgeEnterTime;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    public Screen ResolveTargetScreen(DockSettings settings)
    {
        var all = Screen.AllScreens;
        if (all.Length == 0) return Screen.PrimaryScreen!;

        if (settings.MonitorMode == MonitorMode.FollowMouse)
        {
            if (NativeMethods.GetCursorPos(out var pt))
            {
                return Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            }
        }
        else if (settings.MonitorMode == MonitorMode.Specific && !string.IsNullOrWhiteSpace(settings.SpecificMonitorName))
        {
            var match = all.FirstOrDefault(s =>
                string.Equals(s.DeviceName, settings.SpecificMonitorName, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }

        return Screen.PrimaryScreen ?? all[0];
    }

    internal bool ShouldHide(
        DockSettings settings,
        Screen screen,
        NativeMethods.RECT dockScreenRect,
        bool isMouseOverDockOrPopup,
        bool isDraggingOrContextMenu)
    {
        if (!settings.AutoHide || isMouseOverDockOrPopup || isDraggingOrContextMenu)
        {
            _edgeEnterTime = null;
            return false;
        }

        if (!NativeMethods.GetCursorPos(out var cursor))
            return false;

        // 鼠标贴近目标边缘热区 4px，停留 70ms 即可呼出
        bool nearEdge = IsCursorNearEdge(cursor, screen.Bounds, settings.Edge, 4);
        if (nearEdge)
        {
            _edgeEnterTime ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - _edgeEnterTime.Value).TotalMilliseconds >= 70)
            {
                return false;
            }
        }
        else
        {
            _edgeEnterTime = null;
        }

        // 检查是否存在最大化或覆盖 Dock 区域的常规窗口
        return HasMaximizedOrOverlappingWindow(screen.Bounds, dockScreenRect);
    }

    private static bool IsCursorNearEdge(
        NativeMethods.POINT pt, System.Drawing.Rectangle screenBounds, DockEdge edge, int threshold)
    {
        if (pt.X < screenBounds.Left - 2 || pt.X > screenBounds.Right + 2 ||
            pt.Y < screenBounds.Top - 2 || pt.Y > screenBounds.Bottom + 2)
        {
            return false;
        }

        return edge switch
        {
            DockEdge.Bottom => pt.Y >= screenBounds.Bottom - threshold,
            DockEdge.Top => pt.Y <= screenBounds.Top + threshold,
            DockEdge.Left => pt.X <= screenBounds.Left + threshold,
            DockEdge.Right => pt.X >= screenBounds.Right - threshold,
            _ => false
        };
    }

    private bool HasMaximizedOrOverlappingWindow(
        System.Drawing.Rectangle screenBounds, NativeMethods.RECT dockRect)
    {
        bool overlapped = false;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return true;
            if (NativeMethods.IsWindowCloaked(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _ownPid) return true;

            string cls = NativeMethods.GetWindowClassText(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return true;

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

            if (!NativeMethods.GetWindowRect(hwnd, out var wr)) return true;
            if (wr.Width < 120 || wr.Height < 100) return true;

            // 判断窗口是否位于当前显示器上
            bool onScreen =
                wr.Left < screenBounds.Right &&
                wr.Right > screenBounds.Left &&
                wr.Top < screenBounds.Bottom &&
                wr.Bottom > screenBounds.Top;
            if (!onScreen) return true;

            bool intersectsDock =
                wr.Left < dockRect.Right &&
                wr.Right > dockRect.Left &&
                wr.Top < dockRect.Bottom &&
                wr.Bottom > dockRect.Top;

            if (intersectsDock)
            {
                overlapped = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return overlapped;
    }
}
