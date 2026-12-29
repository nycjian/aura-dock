using System.IO;
using System.Windows.Threading;
using AuraDock.Interop;
using AuraDock.Models;

namespace AuraDock.Services;

public class RunningAppsTracker : IDisposable
{
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly List<IntPtr> _hooks = new();
    private readonly NativeMethods.WinEventDelegate _winEventProc;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _fallbackTimer;

    public event Action<List<RunningWindowInfo>>? WindowsChanged;

    public List<RunningWindowInfo> CurrentWindows { get; private set; } = new();

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "NativeHWNDHost",
        "SysShadow",
        "#32768",
        "MultitaskingViewFrame",
        "ForegroundStaging"
    };

    public RunningAppsTracker(Dispatcher dispatcher)
    {
        _winEventProc = OnWinEvent;
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            RefreshNow();
        };

        _fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _fallbackTimer.Tick += (_, _) => RefreshNow();
    }

    public void Start()
    {
        RegisterHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND);
        RegisterHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND);
        RegisterHook(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_HIDE);
        RegisterHook(NativeMethods.EVENT_OBJECT_NAMECHANGE, NativeMethods.EVENT_OBJECT_NAMECHANGE);

        RefreshNow();
        _fallbackTimer.Start();
    }

    private void RegisterHook(uint minEvent, uint maxEvent)
    {
        IntPtr hook = NativeMethods.SetWinEventHook(
            minEvent, maxEvent, IntPtr.Zero, _winEventProc, 0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        if (hook != IntPtr.Zero)
        {
            _hooks.Add(hook);
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero || idObject != 0) return;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    public void RefreshNow()
    {
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        var list = new List<RunningWindowInfo>();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!IsTaskbarWindow(hwnd)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _ownPid) return true;

            string title = NativeMethods.GetWindowTitleText(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string exePath = NativeMethods.GetProcessExePath(pid);
            if (string.IsNullOrWhiteSpace(exePath)) return true;

            string appKey = NormalizeAppKey(exePath);

            list.Add(new RunningWindowInfo
            {
                Hwnd = hwnd,
                Title = title,
                ProcessId = pid,
                ExecutablePath = exePath,
                AppKey = appKey,
                IsMinimized = NativeMethods.IsIconic(hwnd),
                IsForeground = hwnd == foreground
            });

            return true;
        }, IntPtr.Zero);

        CurrentWindows = list;
        WindowsChanged?.Invoke(list);
    }

    private static bool IsTaskbarWindow(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindowVisible(hwnd)) return false;
        if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero) return false;
        if (NativeMethods.IsWindowCloaked(hwnd)) return false;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return false;

        string className = NativeMethods.GetWindowClassText(hwnd);
        if (IgnoredClasses.Contains(className)) return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return false;
        if (rect.Width < 50 || rect.Height < 30)
        {
            // 允许已最小化窗口
            if (!NativeMethods.IsIconic(hwnd)) return false;
        }

        return true;
    }

    public static string NormalizeAppKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.GetFileName(path).ToLowerInvariant();
        }
        catch
        {
            return path.ToLowerInvariant();
        }
    }

    public static void ActivateOrToggleWindow(IReadOnlyList<RunningWindowInfo> windows)
    {
        if (windows.Count == 0) return;

        if (windows.Count == 1)
        {
            var win = windows[0];
            if (win.IsForeground && !win.IsMinimized)
            {
                NativeMethods.ShowWindowAsync(win.Hwnd, NativeMethods.SW_MINIMIZE);
            }
            else
            {
                BringWindowToFront(win.Hwnd);
            }
            return;
        }

        // 多窗口：若当前有前台窗口则轮询切换到下一个，否则恢复第一个
        int fgIndex = -1;
        for (int i = 0; i < windows.Count; i++)
        {
            if (windows[i].IsForeground)
            {
                fgIndex = i;
                break;
            }
        }
        int nextIndex = fgIndex >= 0 ? (fgIndex + 1) % windows.Count : 0;
        BringWindowToFront(windows[nextIndex].Hwnd);
    }

    public static void BringWindowToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (NativeMethods.IsIconic(hwnd))
        {
            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
        }
        else
        {
            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_SHOW);
        }
        NativeMethods.SetForegroundWindow(hwnd);
    }

    public static void CloseWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        _debounceTimer.Stop();
        _fallbackTimer.Stop();
        foreach (var hook in _hooks)
        {
            NativeMethods.UnhookWinEvent(hook);
        }
        _hooks.Clear();
    }
}
