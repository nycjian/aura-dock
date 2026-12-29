using System.Windows;
using AuraDock.Services;
using AuraDock.Views;

namespace AuraDock;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private DockWindow? _dockWindow;
    private DockConfigStore? _configStore;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "AuraDock_SingleInstance_Mutex_v1", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        // 安全兜底：未处理异常与进程退出时强制恢复 Windows 原生任务栏
        AppDomain.CurrentDomain.UnhandledException += (_, _) => TaskbarManager.RestoreSafety();
        DispatcherUnhandledException += (_, args) =>
        {
            TaskbarManager.RestoreSafety();
            args.Handled = true;
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TaskbarManager.RestoreSafety();

        _configStore = new DockConfigStore();
        var config = _configStore.Load();

        // 上次若意外隐藏了任务栏而这次未开启隐藏，自动恢复
        if (config.Settings.LastHidTaskbar && !config.Settings.HideNativeTaskbar)
        {
            TaskbarManager.RestoreSafety();
            config.Settings.LastHidTaskbar = false;
            _configStore.Save(config);
        }

        _dockWindow = new DockWindow(_configStore, config);
        _dockWindow.Show();

        SetupTrayIcon();
    }

    private void SetupTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示 / 唤醒 Dock", null, (_, _) => _dockWindow?.ForceShow());
        menu.Items.Add("偏好设置...", null, (_, _) => _dockWindow?.OpenSettings());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("急救：恢复系统任务栏", null, (_, _) =>
        {
            TaskbarManager.RestoreSafety();
            if (_dockWindow != null) _dockWindow.SetHideTaskbar(false);
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出灵犀 Dock", null, (_, _) => ExitCleanly());

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Text = "灵犀 Dock (AuraDock)",
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => _dockWindow?.OpenSettings();
    }

    private static System.Drawing.Icon CreateTrayIcon()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);

            using var pillBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(235, 38, 42, 54));
            using var pillPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 255, 255, 255), 1.5f);
            g.FillRectangle(pillBrush, 2, 10, 28, 14);
            g.DrawRectangle(pillPen, 2, 10, 28, 14);

            using var dot1 = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 96, 165, 250));
            using var dot2 = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 251, 146, 60));
            using var dot3 = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 74, 222, 128));
            g.FillEllipse(dot1, 6, 14, 5, 5);
            g.FillEllipse(dot2, 13.5f, 14, 5, 5);
            g.FillEllipse(dot3, 21, 14, 5, 5);
        }
        IntPtr hIcon = bmp.GetHicon();
        return System.Drawing.Icon.FromHandle(hIcon);
    }

    public void ExitCleanly()
    {
        TaskbarManager.RestoreSafety();
        if (_dockWindow != null)
        {
            _dockWindow.PrepareShutdown();
            _dockWindow.Close();
        }
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TaskbarManager.RestoreSafety();
        base.OnExit(e);
    }
}
