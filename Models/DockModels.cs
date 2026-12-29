using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace AuraDock.Models;

public enum DockItemKind
{
    PinnedApp,
    RunningOnlyApp,
    FolderStack,
    Separator,
    RecycleBin
}

public enum DockEdge
{
    Bottom,
    Top,
    Left,
    Right
}

public enum DockThemeMode
{
    System,
    Light,
    Dark
}

public enum MonitorMode
{
    Primary,
    FollowMouse,
    Specific
}

public class DockItemConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DockItemKind Kind { get; set; } = DockItemKind.PinnedApp;
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string? CustomIconPath { get; set; }
    public string? AppId { get; set; }
    public bool StackListView { get; set; } = false;
}

public class DockSettings
{
    public DockThemeMode ThemeMode { get; set; } = DockThemeMode.System;
    public double Opacity { get; set; } = 0.68;
    public double CornerRadius { get; set; } = 22;
    public double IconBaseSize { get; set; } = 50;
    public double MaxScale { get; set; } = 1.48;
    public double IconSpacing { get; set; } = 6;
    public double EdgeMargin { get; set; } = 8;

    public DockEdge Edge { get; set; } = DockEdge.Bottom;
    public MonitorMode MonitorMode { get; set; } = MonitorMode.Primary;
    public string? SpecificMonitorName { get; set; }

    public bool AutoHide { get; set; } = true;
    public bool HideNativeTaskbar { get; set; } = false;
    public bool AutoLaunch { get; set; } = false;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowPreviewThumbnail { get; set; } = true;
    public bool BounceOnLaunch { get; set; } = true;
    public bool ShowTooltips { get; set; } = true;

    public bool LastHidTaskbar { get; set; } = false;
}

public class DockConfiguration
{
    public DockSettings Settings { get; set; } = new();
    public List<DockItemConfig> Items { get; set; } = new();
}

public class RunningWindowInfo
{
    public IntPtr Hwnd { get; init; }
    public string Title { get; init; } = string.Empty;
    public uint ProcessId { get; init; }
    public string ExecutablePath { get; init; } = string.Empty;
    public string AppKey { get; init; } = string.Empty;
    public bool IsMinimized { get; init; }
    public bool IsForeground { get; init; }
}

public class DockItemViewModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private ImageSource? _icon;
    private int _runningCount;
    private bool _isActive;
    private double _currentScale = 1.0;
    private double _targetScale = 1.0;
    private double _bounceOffset = 0.0;
    private bool _isRecycleBinFull;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DockItemKind Kind { get; set; } = DockItemKind.PinnedApp;
    public string Path { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string? CustomIconPath { get; set; }
    public string? AppId { get; set; }
    public bool StackListView { get; set; }

    [JsonIgnore]
    public List<RunningWindowInfo> Windows { get; set; } = new();

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set { if (_icon != value) { _icon = value; OnPropertyChanged(); } }
    }

    public int RunningCount
    {
        get => _runningCount;
        set
        {
            if (_runningCount != value)
            {
                _runningCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRunning));
            }
        }
    }

    public bool IsRunning => _runningCount > 0;

    public bool IsActive
    {
        get => _isActive;
        set { if (_isActive != value) { _isActive = value; OnPropertyChanged(); } }
    }

    public double CurrentScale
    {
        get => _currentScale;
        set { if (Math.Abs(_currentScale - value) > 0.0005) { _currentScale = value; OnPropertyChanged(); } }
    }

    public double TargetScale
    {
        get => _targetScale;
        set { _targetScale = value; }
    }

    public double BounceOffset
    {
        get => _bounceOffset;
        set { if (Math.Abs(_bounceOffset - value) > 0.05) { _bounceOffset = value; OnPropertyChanged(); } }
    }

    public bool IsRecycleBinFull
    {
        get => _isRecycleBinFull;
        set { if (_isRecycleBinFull != value) { _isRecycleBinFull = value; OnPropertyChanged(); } }
    }

    public DockItemConfig ToConfig() => new()
    {
        Id = Id,
        Kind = Kind,
        Name = Name,
        Path = Path,
        Arguments = Arguments,
        WorkingDirectory = WorkingDirectory,
        CustomIconPath = CustomIconPath,
        AppId = AppId,
        StackListView = StackListView
    };

    public static DockItemViewModel FromConfig(DockItemConfig cfg) => new()
    {
        Id = cfg.Id,
        Kind = cfg.Kind,
        Name = cfg.Name,
        Path = cfg.Path,
        Arguments = cfg.Arguments,
        WorkingDirectory = cfg.WorkingDirectory,
        CustomIconPath = cfg.CustomIconPath,
        AppId = cfg.AppId,
        StackListView = cfg.StackListView
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}
