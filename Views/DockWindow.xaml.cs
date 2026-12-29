using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuraDock.Interop;
using AuraDock.Models;
using AuraDock.Services;
using Microsoft.Win32;

namespace AuraDock.Views;

public partial class DockWindow : Window
{
    private readonly DockConfigStore _configStore;
    private readonly DockConfiguration _config;
    private readonly IconExtractor _iconExtractor;
    private readonly RunningAppsTracker _appsTracker;
    private readonly AutoHideController _autoHide = new();
    private readonly ThumbnailPreviewWindow _previewWindow;
    private readonly FolderStackWindow _stackWindow;
    private SettingsWindow? _settingsWindow;

    private readonly List<DockItemViewModel> _pinnedItems = new();
    private readonly List<DockItemViewModel> _runningItems = new();
    private readonly Dictionary<string, FrameworkElement> _itemVisuals = new();
    private readonly Dictionary<string, Image> _itemImages = new();
    private readonly Dictionary<string, Ellipse> _itemDots = new();
    private readonly Dictionary<string, DateTime> _bounceStartTimes = new();

    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _recycleTimer;
    private readonly DispatcherTimer _hoverPreviewTimer;

    private bool _isPointerInside;
    private bool _isContextMenuOpen;
    private bool _isHidden;
    private bool _isShuttingDown;
    private double _hideProgress; // 0 = shown, 1 = hidden
    private bool _isAnimating;

    private Point _lastPointerPos;
    private DockItemViewModel? _hoveredItem;
    private DockItemViewModel? _previewCandidate;

    private DockItemViewModel? _dragItem;
    private Point _dragStartScreen;
    private bool _isReordering;

    private NativeMethods.RECT _dockPhysicalRect;
    private bool _currentIsDark;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;

    private double _padX => 14;
    private double _padY => 9;

    public DockWindow(DockConfigStore configStore, DockConfiguration config)
    {
        _configStore = configStore;
        _config = config;
        _iconExtractor = new IconExtractor(_configStore);
        _appsTracker = new RunningAppsTracker(Dispatcher);
        _previewWindow = new ThumbnailPreviewWindow();
        _stackWindow = new FolderStackWindow(_iconExtractor);

        InitializeComponent();

        foreach (var cfgItem in _config.Items)
        {
            var vm = DockItemViewModel.FromConfig(cfgItem);
            vm.Icon = _iconExtractor.GetItemIcon(vm);
            _pinnedItems.Add(vm);
        }

        _previewWindow.PointerLeft += () =>
        {
            if (!_isPointerInside) _previewWindow.HideAndClear();
        };
        _previewWindow.WindowClosedByUser += () => _appsTracker.RefreshNow();

        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(140)
        };
        _autoHideTimer.Tick += AutoHideTimer_Tick;

        _recycleTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        _recycleTimer.Tick += (_, _) => RefreshRecycleBinState();

        _hoverPreviewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _hoverPreviewTimer.Tick += HoverPreviewTimer_Tick;

        _appsTracker.WindowsChanged += OnWindowsChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.ApplyToolWindowNoActivate(hwnd);
        UpdateDpi();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateTheme();
        RebuildVisuals();
        RefreshRecycleBinState();
        ApplyTaskbarSetting();
        LayoutAndPosition();

        _appsTracker.Start();
        _autoHideTimer.Start();
        _recycleTimer.Start();
        EnsureAnimationLoop();
    }

    private void UpdateDpi()
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            _dpiX = src.CompositionTarget.TransformToDevice.M11;
            _dpiY = src.CompositionTarget.TransformToDevice.M22;
        }
    }

    private bool ResolveIsDark()
    {
        return _config.Settings.ThemeMode switch
        {
            DockThemeMode.Dark => true,
            DockThemeMode.Light => false,
            _ => DockConfigStore.IsSystemDarkTheme()
        };
    }

    private void UpdateTheme()
    {
        _currentIsDark = ResolveIsDark();
        byte alpha = (byte)Math.Clamp((int)Math.Round(_config.Settings.Opacity * 255), 40, 250);

        if (_currentIsDark)
        {
            DockBackdrop.Background = new SolidColorBrush(Color.FromArgb(alpha, 26, 30, 40));
            DockBackdrop.BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
            TooltipPill.Background = new SolidColorBrush(Color.FromArgb(232, 32, 36, 48));
            TooltipPill.BorderBrush = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255));
            TooltipText.Foreground = new SolidColorBrush(Color.FromRgb(236, 240, 248));
        }
        else
        {
            DockBackdrop.Background = new SolidColorBrush(Color.FromArgb(alpha, 246, 249, 253));
            DockBackdrop.BorderBrush = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255));
            TooltipPill.Background = new SolidColorBrush(Color.FromArgb(240, 248, 250, 253));
            TooltipPill.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
            TooltipText.Foreground = new SolidColorBrush(Color.FromRgb(28, 36, 52));
        }

        DockBackdrop.CornerRadius = new CornerRadius(_config.Settings.CornerRadius);
    }

    private IEnumerable<DockItemViewModel> GetDisplayItems()
    {
        if (!_config.Settings.ShowRunningApps || _runningItems.Count == 0)
            return _pinnedItems;

        // 把临时运行中程序插在分隔线（或回收站）前
        int insertAt = _pinnedItems.FindIndex(i => i.Kind is DockItemKind.Separator or DockItemKind.RecycleBin or DockItemKind.FolderStack);
        if (insertAt < 0)
        {
            return _pinnedItems.Concat(_runningItems);
        }

        var combined = new List<DockItemViewModel>(_pinnedItems.Count + _runningItems.Count + 1);
        for (int i = 0; i < insertAt; i++) combined.Add(_pinnedItems[i]);
        combined.AddRange(_runningItems);
        for (int i = insertAt; i < _pinnedItems.Count; i++) combined.Add(_pinnedItems[i]);
        return combined;
    }

    private void RebuildVisuals()
    {
        IconsLayer.Children.Clear();
        _itemVisuals.Clear();
        _itemImages.Clear();
        _itemDots.Clear();

        var dotBrush = new SolidColorBrush(_currentIsDark
            ? Color.FromRgb(226, 232, 240)
            : Color.FromRgb(51, 65, 85));
        var sepBrush = new SolidColorBrush(_currentIsDark
            ? Color.FromArgb(75, 255, 255, 255)
            : Color.FromArgb(60, 15, 23, 42));

        foreach (var item in GetDisplayItems())
        {
            if (item.Kind == DockItemKind.Separator)
            {
                var sep = new Rectangle
                {
                    Fill = sepBrush,
                    RadiusX = 1,
                    RadiusY = 1,
                    Tag = item,
                    Cursor = Cursors.Arrow
                };
                sep.ContextMenu = BuildItemContextMenu(item);
                IconsLayer.Children.Add(sep);
                _itemVisuals[item.Id] = sep;
                continue;
            }

            item.Icon ??= _iconExtractor.GetItemIcon(item);

            var container = new Canvas
            {
                Background = Brushes.Transparent,
                Tag = item,
                Cursor = Cursors.Hand
            };

            var img = new Image
            {
                Source = item.Icon,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = true
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            container.Children.Add(img);

            var dot = new Ellipse
            {
                Width = 4.5,
                Height = 4.5,
                Fill = dotBrush,
                Visibility = item.IsRunning ? Visibility.Visible : Visibility.Collapsed,
                Opacity = item.IsActive ? 1.0 : 0.65
            };
            container.Children.Add(dot);

            container.MouseLeftButtonDown += Item_MouseLeftButtonDown;
            container.MouseLeftButtonUp += Item_MouseLeftButtonUp;
            container.MouseRightButtonUp += (s, e) =>
            {
                _isContextMenuOpen = true;
                var menu = BuildItemContextMenu(item);
                menu.Closed += (_, _) => _isContextMenuOpen = false;
                menu.PlacementTarget = container;
                menu.IsOpen = true;
                e.Handled = true;
            };
            container.MouseEnter += (_, _) => OnItemHoverEnter(item);
            container.MouseLeave += (_, _) => OnItemHoverLeave(item);

            if (item.Kind == DockItemKind.RecycleBin)
            {
                container.AllowDrop = true;
                container.DragOver += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effects = DragDropEffects.Move;
                        e.Handled = true;
                    }
                };
                container.Drop += (s, e) =>
                {
                    if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                    {
                        RecycleBinService.SendToRecycleBin(files);
                        RefreshRecycleBinState();
                        TriggerBounce(item);
                        e.Handled = true;
                    }
                };
            }

            IconsLayer.Children.Add(container);
            _itemVisuals[item.Id] = container;
            _itemImages[item.Id] = img;
            _itemDots[item.Id] = dot;
        }
    }

    private void OnWindowsChanged(List<RunningWindowInfo> windows)
    {
        if (_isShuttingDown) return;

        // 重置所有固定项的关联窗口
        foreach (var p in _pinnedItems)
        {
            p.Windows = new List<RunningWindowInfo>();
            p.RunningCount = 0;
            p.IsActive = false;
        }

        var unpinnedGroups = new Dictionary<string, List<RunningWindowInfo>>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in windows)
        {
            var matchedPinned = _pinnedItems.FirstOrDefault(p =>
                p.Kind == DockItemKind.PinnedApp &&
                !string.IsNullOrWhiteSpace(p.Path) &&
                string.Equals(RunningAppsTracker.NormalizeAppKey(p.Path), w.AppKey, StringComparison.OrdinalIgnoreCase));

            if (matchedPinned != null)
            {
                matchedPinned.Windows.Add(w);
            }
            else if (_config.Settings.ShowRunningApps)
            {
                if (!unpinnedGroups.TryGetValue(w.AppKey, out var grp))
                {
                    grp = new List<RunningWindowInfo>();
                    unpinnedGroups[w.AppKey] = grp;
                }
                grp.Add(w);
            }
        }

        foreach (var p in _pinnedItems)
        {
            p.RunningCount = p.Windows.Count;
            p.IsActive = p.Windows.Any(w => w.IsForeground);
            if (_itemDots.TryGetValue(p.Id, out var dot))
            {
                dot.Visibility = p.IsRunning ? Visibility.Visible : Visibility.Collapsed;
                dot.Opacity = p.IsActive ? 1.0 : 0.6;
            }
        }

        bool listChanged = unpinnedGroups.Count != _runningItems.Count ||
            unpinnedGroups.Keys.Any(k => _runningItems.All(r => !string.Equals(RunningAppsTracker.NormalizeAppKey(r.Path), k, StringComparison.OrdinalIgnoreCase)));

        if (listChanged)
        {
            _runningItems.Clear();
            foreach (var kv in unpinnedGroups)
            {
                var first = kv.Value[0];
                var vm = new DockItemViewModel
                {
                    Id = $"run_{kv.Key}",
                    Kind = DockItemKind.RunningOnlyApp,
                    Name = System.IO.Path.GetFileNameWithoutExtension(first.ExecutablePath),
                    Path = first.ExecutablePath,
                    Windows = kv.Value,
                    RunningCount = kv.Value.Count,
                    IsActive = kv.Value.Any(w => w.IsForeground)
                };
                vm.Icon = _iconExtractor.GetItemIcon(vm);
                _runningItems.Add(vm);
            }
            RebuildVisuals();
            LayoutAndPosition();
        }
        else
        {
            foreach (var r in _runningItems)
            {
                string key = RunningAppsTracker.NormalizeAppKey(r.Path);
                if (unpinnedGroups.TryGetValue(key, out var grp))
                {
                    r.Windows = grp;
                    r.RunningCount = grp.Count;
                    r.IsActive = grp.Any(w => w.IsForeground);
                    if (_itemDots.TryGetValue(r.Id, out var dot))
                    {
                        dot.Visibility = Visibility.Visible;
                        dot.Opacity = r.IsActive ? 1.0 : 0.6;
                    }
                }
            }
        }
    }

    private void RefreshRecycleBinState()
    {
        bool full = RecycleBinService.GetItemCount() > 0;
        var bin = _pinnedItems.FirstOrDefault(i => i.Kind == DockItemKind.RecycleBin);
        if (bin != null && bin.IsRecycleBinFull != full)
        {
            bin.IsRecycleBinFull = full;
            bin.Icon = _iconExtractor.GetItemIcon(bin);
            if (_itemImages.TryGetValue(bin.Id, out var img))
            {
                img.Source = bin.Icon;
            }
        }
    }

    private void OnItemHoverEnter(DockItemViewModel item)
    {
        _hoveredItem = item;
        if (_config.Settings.ShowPreviewThumbnail && item.IsRunning && item.Windows.Count > 0)
        {
            _previewCandidate = item;
            _hoverPreviewTimer.Stop();
            _hoverPreviewTimer.Start();
        }
        else
        {
            _hoverPreviewTimer.Stop();
            _previewCandidate = null;
            if (!_previewWindow.IsPointerInside) _previewWindow.HideAndClear();
        }
    }

    private void OnItemHoverLeave(DockItemViewModel item)
    {
        if (_hoveredItem == item) _hoveredItem = null;
        _hoverPreviewTimer.Stop();
    }

    private void HoverPreviewTimer_Tick(object? sender, EventArgs e)
    {
        _hoverPreviewTimer.Stop();
        if (_previewCandidate == null || !_previewCandidate.IsRunning || !_isPointerInside || _isContextMenuOpen || _isReordering)
            return;

        if (!_itemVisuals.TryGetValue(_previewCandidate.Id, out var visual)) return;

        double vx = Canvas.GetLeft(visual);
        double vy = Canvas.GetTop(visual);
        double vw = visual.Width;
        double vh = visual.Height;

        Point anchorLocal = _config.Settings.Edge switch
        {
            DockEdge.Bottom => new Point(vx + vw / 2, Canvas.GetTop(DockBackdrop)),
            DockEdge.Top => new Point(vx + vw / 2, Canvas.GetTop(DockBackdrop) + DockBackdrop.Height),
            DockEdge.Left => new Point(Canvas.GetLeft(DockBackdrop) + DockBackdrop.Width, vy + vh / 2),
            DockEdge.Right => new Point(Canvas.GetLeft(DockBackdrop), vy + vh / 2),
            _ => new Point(vx + vw / 2, vy)
        };

        Point anchorScreen = new Point(Left + anchorLocal.X, Top + anchorLocal.Y);
        _previewWindow.ShowForItem(_previewCandidate, anchorScreen, _config.Settings.Edge, _currentIsDark);
    }

    private void Item_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not DockItemViewModel item) return;
        _dragItem = item;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _isReordering = false;
        fe.CaptureMouse();
        e.Handled = true;
    }

    private void Item_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe) fe.ReleaseMouseCapture();
        if (_dragItem == null) return;

        var clicked = _dragItem;
        _dragItem = null;

        if (_isReordering)
        {
            _isReordering = false;
            Point upScreen = PointToScreen(e.GetPosition(this));
            // 拖离 Dock 较远距离即移除
            if (clicked.Kind is DockItemKind.PinnedApp or DockItemKind.FolderStack or DockItemKind.Separator)
            {
                bool outsideFar = _config.Settings.Edge switch
                {
                    DockEdge.Bottom => upScreen.Y < _dockPhysicalRect.Top - 95 * _dpiY,
                    DockEdge.Top => upScreen.Y > _dockPhysicalRect.Bottom + 95 * _dpiY,
                    DockEdge.Left => upScreen.X > _dockPhysicalRect.Right + 95 * _dpiX,
                    DockEdge.Right => upScreen.X < _dockPhysicalRect.Left - 95 * _dpiX,
                    _ => false
                };
                if (outsideFar)
                {
                    _pinnedItems.Remove(clicked);
                    SaveConfig();
                    RebuildVisuals();
                    LayoutAndPosition();
                }
            }
            return;
        }

        HandleItemClick(clicked);
        e.Handled = true;
    }

    private void HandleItemClick(DockItemViewModel item)
    {
        _previewWindow.HideAndClear();

        switch (item.Kind)
        {
            case DockItemKind.RecycleBin:
                RecycleBinService.Open();
                TriggerBounce(item);
                break;

            case DockItemKind.FolderStack:
                if (_stackWindow.IsVisible)
                {
                    _stackWindow.Hide();
                    return;
                }
                if (_itemVisuals.TryGetValue(item.Id, out var vis))
                {
                    double vx = Canvas.GetLeft(vis), vy = Canvas.GetTop(vis);
                    Point local = _config.Settings.Edge switch
                    {
                        DockEdge.Bottom => new Point(vx + vis.Width / 2, Canvas.GetTop(DockBackdrop)),
                        DockEdge.Top => new Point(vx + vis.Width / 2, Canvas.GetTop(DockBackdrop) + DockBackdrop.Height),
                        DockEdge.Left => new Point(Canvas.GetLeft(DockBackdrop) + DockBackdrop.Width, vy + vis.Height / 2),
                        DockEdge.Right => new Point(Canvas.GetLeft(DockBackdrop), vy + vis.Height / 2),
                        _ => new Point(vx + vis.Width / 2, vy)
                    };
                    _stackWindow.ShowStack(item, new Point(Left + local.X, Top + local.Y),
                        _config.Settings.Edge, _currentIsDark, SaveConfig);
                }
                break;

            case DockItemKind.PinnedApp:
            case DockItemKind.RunningOnlyApp:
                if (item.IsRunning && item.Windows.Count > 0)
                {
                    RunningAppsTracker.ActivateOrToggleWindow(item.Windows);
                }
                else
                {
                    LaunchApp(item);
                }
                break;
        }
    }

    private void LaunchApp(DockItemViewModel item)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(item.Path)) return;
            var psi = item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = item.Path,
                    UseShellExecute = true
                }
                : new ProcessStartInfo
                {
                    FileName = item.Path,
                    Arguments = item.Arguments,
                    UseShellExecute = true
                };
            if (!string.IsNullOrWhiteSpace(item.WorkingDirectory) && Directory.Exists(item.WorkingDirectory))
            {
                psi.WorkingDirectory = item.WorkingDirectory;
            }
            Process.Start(psi);
            TriggerBounce(item);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法启动 \"{item.Name}\":\n{ex.Message}", "灵犀 Dock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TriggerBounce(DockItemViewModel item)
    {
        if (!_config.Settings.BounceOnLaunch) return;
        _bounceStartTimes[item.Id] = DateTime.UtcNow;
        EnsureAnimationLoop();
    }

    private void Dock_MouseEnter(object sender, MouseEventArgs e)
    {
        _isPointerInside = true;
        _isHidden = false;
        EnsureAnimationLoop();
    }

    private void Dock_MouseLeave(object sender, MouseEventArgs e)
    {
        _isPointerInside = false;
        _hoveredItem = null;
        TooltipPill.Visibility = Visibility.Collapsed;
        _hoverPreviewTimer.Stop();
        if (!_previewWindow.IsPointerInside) _previewWindow.HideAndClear();
        EnsureAnimationLoop();
    }

    private void Dock_MouseMove(object sender, MouseEventArgs e)
    {
        _lastPointerPos = e.GetPosition(IconsLayer);

        if (_dragItem != null && e.LeftButton == MouseButtonState.Pressed &&
            _dragItem.Kind is DockItemKind.PinnedApp or DockItemKind.FolderStack or DockItemKind.Separator)
        {
            Point curScreen = PointToScreen(e.GetPosition(this));
            if (!_isReordering && (curScreen - _dragStartScreen).Length > 10)
            {
                _isReordering = true;
                _previewWindow.HideAndClear();
            }

            if (_isReordering)
            {
                ReorderDraggedItem(_lastPointerPos);
            }
        }

        EnsureAnimationLoop();
    }

    private void ReorderDraggedItem(Point pointerInLayer)
    {
        if (_dragItem == null) return;
        int curIdx = _pinnedItems.IndexOf(_dragItem);
        if (curIdx < 0) return;

        bool vertical = _config.Settings.Edge is DockEdge.Left or DockEdge.Right;
        double cursorCoord = vertical ? pointerInLayer.Y : pointerInLayer.X;

        int targetIdx = curIdx;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _pinnedItems.Count; i++)
        {
            var cand = _pinnedItems[i];
            if (!_itemVisuals.TryGetValue(cand.Id, out var vis)) continue;
            double center = vertical
                ? Canvas.GetTop(vis) + vis.Height / 2
                : Canvas.GetLeft(vis) + vis.Width / 2;
            double dist = Math.Abs(cursorCoord - center);
            if (dist < bestDist)
            {
                bestDist = dist;
                targetIdx = i;
            }
        }

        if (targetIdx != curIdx)
        {
            _pinnedItems.RemoveAt(curIdx);
            _pinnedItems.Insert(targetIdx, _dragItem);
            SaveConfig();
            RebuildVisuals();
            LayoutAndPosition();
        }
    }

    private void Dock_DragOver(object sender, DragEventArgs e)
    {
        if (CanAcceptDrop(e.Data))
        {
            _isHidden = false;
            EnsureAnimationLoop();
            e.Effects = DragDropEffects.Copy | DragDropEffects.Link;
            DockBackdrop.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            DockBackdrop.BorderThickness = new Thickness(2);
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Dock_DragLeave(object sender, DragEventArgs e)
    {
        DockBackdrop.BorderThickness = new Thickness(1);
        DockBackdrop.BorderBrush = new SolidColorBrush(_currentIsDark
            ? Color.FromArgb(72, 255, 255, 255)
            : Color.FromArgb(170, 255, 255, 255));
    }

    private static bool CanAcceptDrop(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop)) return true;
        if (data.GetDataPresent("UniformResourceLocatorW") || data.GetDataPresent("UniformResourceLocator")) return true;
        if (data.GetDataPresent("Shell IDList Array")) return true;
        if (data.GetDataPresent(DataFormats.UnicodeText))
        {
            var text = data.GetData(DataFormats.UnicodeText) as string;
            if (!string.IsNullOrWhiteSpace(text) && (File.Exists(text.Trim()) || Directory.Exists(text.Trim())))
                return true;
        }
        return false;
    }

    private static List<string> ExtractDroppedPaths(IDataObject data)
    {
        var result = new List<string>();
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            result.AddRange(files.Where(f => !string.IsNullOrWhiteSpace(f)));
        }

        if (result.Count == 0 && data.GetDataPresent(DataFormats.UnicodeText))
        {
            var text = (data.GetData(DataFormats.UnicodeText) as string)?.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(text) && (File.Exists(text) || Directory.Exists(text)))
            {
                result.Add(text);
            }
        }

        return result;
    }

    private void Dock_Drop(object sender, DragEventArgs e)
    {
        Dock_DragLeave(sender, e);

        // 如果拖放到回收站图标上，交给回收站自己的 Drop 处理（避免误添加为固定项）
        if (e.OriginalSource is DependencyObject dep)
        {
            var cur = dep;
            while (cur != null)
            {
                if (cur is FrameworkElement fe && fe.Tag is DockItemViewModel vm && vm.Kind == DockItemKind.RecycleBin)
                {
                    return;
                }
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        var paths = ExtractDroppedPaths(e.Data);
        bool added = false;

        if (paths.Count > 0)
        {
            foreach (string rawPath in paths)
            {
                if (AddDroppedEntry(rawPath)) added = true;
            }
        }
        else
        {
            // 兼容 Windows 10/11 开始菜单拖拽（无 FileDrop，仅提供 Shell IDList Array）
            var shellItems = ShellDropInterop.ExtractShellItems(e.Data);
            foreach (var si in shellItems)
            {
                if (!si.IsVirtualApp && (File.Exists(si.LaunchPath) || Directory.Exists(si.LaunchPath)))
                {
                    if (AddDroppedEntry(si.LaunchPath)) added = true;
                }
                else if (!string.IsNullOrWhiteSpace(si.LaunchPath))
                {
                    var vm = new DockItemViewModel
                    {
                        Kind = DockItemKind.PinnedApp,
                        Name = si.DisplayName,
                        Path = si.LaunchPath
                    };
                    vm.Icon = _iconExtractor.GetPathIcon(si.IconPath ?? si.LaunchPath) ?? _iconExtractor.GetItemIcon(vm);
                    InsertBeforeSeparator(vm);
                    added = true;
                }
            }
        }

        if (added)
        {
            SaveConfig();
            RebuildVisuals();
            LayoutAndPosition();
        }
        e.Handled = true;
    }

    private bool AddDroppedEntry(string rawPath)
    {
        if (Directory.Exists(rawPath))
        {
            var item = new DockItemViewModel
            {
                Kind = DockItemKind.FolderStack,
                Name = new DirectoryInfo(rawPath).Name,
                Path = rawPath
            };
            item.Icon = _iconExtractor.GetItemIcon(item);
            InsertBeforeRecycleBin(item);
            return true;
        }

        if (!File.Exists(rawPath)) return false;

        string target = rawPath;
        string args = string.Empty;
        string workDir = string.Empty;
        string name = System.IO.Path.GetFileNameWithoutExtension(rawPath);
        string? customIconPath = null;

        string ext = System.IO.Path.GetExtension(rawPath).ToLowerInvariant();
        if (ext == ".lnk")
        {
            var resolved = IconInterop.ResolveShortcut(rawPath);
            // 若快捷方式目标为真实文件且不是空路径（排除 UWP / 开始菜单虚拟应用），使用目标路径便于与运行窗口关联；
            // 否则直接保留 .lnk 本身，确保 UseShellExecute=true 与高清图标解析 100% 可用
            bool isRealTarget = !string.IsNullOrWhiteSpace(resolved.TargetPath) &&
                                File.Exists(resolved.TargetPath) &&
                                !resolved.TargetPath.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

            if (isRealTarget)
            {
                target = resolved.TargetPath;
                args = resolved.Arguments;
                workDir = resolved.WorkingDirectory;
            }
            else if (!string.IsNullOrWhiteSpace(resolved.TargetPath) && Directory.Exists(resolved.TargetPath))
            {
                var folderItem = new DockItemViewModel
                {
                    Kind = DockItemKind.FolderStack,
                    Name = string.IsNullOrWhiteSpace(name) ? new DirectoryInfo(resolved.TargetPath).Name : name,
                    Path = resolved.TargetPath
                };
                folderItem.Icon = _iconExtractor.GetItemIcon(folderItem);
                InsertBeforeRecycleBin(folderItem);
                return true;
            }
            else
            {
                target = rawPath;
            }
        }

        var itemVm = new DockItemViewModel
        {
            Kind = DockItemKind.PinnedApp,
            Name = name,
            Path = target,
            Arguments = args,
            WorkingDirectory = workDir,
            CustomIconPath = customIconPath
        };
        // 快捷方式优先取原 .lnk 的图标，避免某些自定义快捷方式丢失图标
        itemVm.Icon = (ext == ".lnk" ? _iconExtractor.GetPathIcon(rawPath) : null) ?? _iconExtractor.GetItemIcon(itemVm);
        InsertBeforeSeparator(itemVm);
        return true;
    }

    private void InsertBeforeSeparator(DockItemViewModel item)
    {
        int idx = _pinnedItems.FindIndex(i => i.Kind is DockItemKind.Separator or DockItemKind.RecycleBin);
        if (idx >= 0) _pinnedItems.Insert(idx, item);
        else _pinnedItems.Add(item);
    }

    private void InsertBeforeRecycleBin(DockItemViewModel item)
    {
        int idx = _pinnedItems.FindIndex(i => i.Kind == DockItemKind.RecycleBin);
        if (idx >= 0) _pinnedItems.Insert(idx, item);
        else _pinnedItems.Add(item);
    }

    private ContextMenu BuildItemContextMenu(DockItemViewModel item)
    {
        var menu = new ContextMenu();

        if (item.Kind == DockItemKind.RecycleBin)
        {
            var open = new MenuItem { Header = "打开回收站" };
            open.Click += (_, _) => RecycleBinService.Open();
            menu.Items.Add(open);

            var empty = new MenuItem { Header = "清空回收站" };
            empty.Click += (_, _) =>
            {
                RecycleBinService.Empty(new WindowInteropHelper(this).Handle);
                RefreshRecycleBinState();
            };
            menu.Items.Add(empty);
            menu.Items.Add(new Separator());
        }
        else if (item.Kind is DockItemKind.PinnedApp or DockItemKind.RunningOnlyApp)
        {
            var open = new MenuItem { Header = item.IsRunning ? "新建窗口 / 打开" : "打开" };
            open.Click += (_, _) => LaunchApp(item);
            menu.Items.Add(open);

            if (item.Kind == DockItemKind.RunningOnlyApp)
            {
                var pin = new MenuItem { Header = "固定到 Dock" };
                pin.Click += (_, _) =>
                {
                    var pinned = new DockItemViewModel
                    {
                        Kind = DockItemKind.PinnedApp,
                        Name = item.Name,
                        Path = item.Path
                    };
                    pinned.Icon = _iconExtractor.GetItemIcon(pinned);
                    InsertBeforeSeparator(pinned);
                    SaveConfig();
                    _appsTracker.RefreshNow();
                };
                menu.Items.Add(pin);
            }
            else
            {
                var unpin = new MenuItem { Header = "从 Dock 移除" };
                unpin.Click += (_, _) =>
                {
                    _pinnedItems.Remove(item);
                    SaveConfig();
                    RebuildVisuals();
                    LayoutAndPosition();
                };
                menu.Items.Add(unpin);
            }

            if (File.Exists(item.Path))
            {
                var reveal = new MenuItem { Header = "打开所在文件夹" };
                reveal.Click += (_, _) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"/select,\"{item.Path}\"",
                            UseShellExecute = true
                        });
                    }
                    catch { }
                };
                menu.Items.Add(reveal);
            }
            menu.Items.Add(new Separator());
        }
        else if (item.Kind == DockItemKind.FolderStack)
        {
            var open = new MenuItem { Header = "在资源管理器中打开" };
            open.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{item.Path}\"", UseShellExecute = true });
                }
                catch { }
            };
            menu.Items.Add(open);

            var rem = new MenuItem { Header = "从 Dock 移除" };
            rem.Click += (_, _) =>
            {
                _pinnedItems.Remove(item);
                SaveConfig();
                RebuildVisuals();
                LayoutAndPosition();
            };
            menu.Items.Add(rem);
            menu.Items.Add(new Separator());
        }
        else if (item.Kind == DockItemKind.Separator)
        {
            var rem = new MenuItem { Header = "移除此分隔线" };
            rem.Click += (_, _) =>
            {
                _pinnedItems.Remove(item);
                SaveConfig();
                RebuildVisuals();
                LayoutAndPosition();
            };
            menu.Items.Add(rem);
            menu.Items.Add(new Separator());
        }

        if (item.Kind is DockItemKind.PinnedApp or DockItemKind.FolderStack or DockItemKind.RecycleBin)
        {
            var replaceIcon = new MenuItem { Header = "替换自定义图标 (.ico/.png)..." };
            replaceIcon.Click += (_, _) => PickCustomIcon(item);
            menu.Items.Add(replaceIcon);

            if (!string.IsNullOrWhiteSpace(item.CustomIconPath))
            {
                var resetIcon = new MenuItem { Header = "还原默认图标" };
                resetIcon.Click += (_, _) =>
                {
                    item.CustomIconPath = null;
                    item.Icon = _iconExtractor.GetItemIcon(item);
                    if (_itemImages.TryGetValue(item.Id, out var img)) img.Source = item.Icon;
                    SaveConfig();
                };
                menu.Items.Add(resetIcon);
            }
            menu.Items.Add(new Separator());
        }

        var addFromStart = new MenuItem { Header = "从开始菜单添加应用..." };
        addFromStart.Click += (_, _) => PickFromStartMenu();
        menu.Items.Add(addFromStart);

        var addSep = new MenuItem { Header = "添加分隔线" };
        addSep.Click += (_, _) =>
        {
            InsertBeforeRecycleBin(new DockItemViewModel { Kind = DockItemKind.Separator, Name = "分隔线" });
            SaveConfig();
            RebuildVisuals();
            LayoutAndPosition();
        };
        menu.Items.Add(addSep);

        var settingsItem = new MenuItem { Header = "Dock 偏好设置..." };
        settingsItem.Click += (_, _) => OpenSettings();
        menu.Items.Add(settingsItem);

        var exitItem = new MenuItem { Header = "退出灵犀 Dock" };
        exitItem.Click += (_, _) => (Application.Current as App)?.ExitCleanly();
        menu.Items.Add(exitItem);

        return menu;
    }

    private void PickFromStartMenu()
    {
        string userStart = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        var dlg = new OpenFileDialog
        {
            Title = "选择开始菜单快捷方式或应用",
            InitialDirectory = Directory.Exists(userStart) ? userStart : null,
            Filter = "应用与快捷方式 (*.lnk;*.exe;*.url)|*.lnk;*.exe;*.url|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true)
        {
            bool added = false;
            foreach (var file in dlg.FileNames)
            {
                if (AddDroppedEntry(file)) added = true;
            }
            if (added)
            {
                SaveConfig();
                RebuildVisuals();
                LayoutAndPosition();
            }
        }
    }

    private void PickCustomIcon(DockItemViewModel item)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择自定义图标",
            Filter = "图标与图片 (*.ico;*.png;*.jpg)|*.ico;*.png;*.jpg|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            string? stored = _configStore.ImportCustomIcon(dlg.FileName);
            if (!string.IsNullOrWhiteSpace(stored))
            {
                item.CustomIconPath = stored;
                _iconExtractor.Invalidate(_configStore.ResolveIconPath(stored));
                item.Icon = _iconExtractor.GetItemIcon(item);
                if (_itemImages.TryGetValue(item.Id, out var img)) img.Source = item.Icon;
                SaveConfig();
            }
        }
    }

    private void EnsureAnimationLoop()
    {
        if (!_isAnimating)
        {
            _isAnimating = true;
            CompositionTarget.Rendering += OnAnimationFrame;
        }
    }

    private void OnAnimationFrame(object? sender, EventArgs e)
    {
        double baseSize = _config.Settings.IconBaseSize;
        double maxScale = _config.Settings.MaxScale;
        double radius = baseSize * 2.55;
        bool vertical = _config.Settings.Edge is DockEdge.Left or DockEdge.Right;
        bool stillActive = false;

        // 1. 计算目标鱼眼缩放
        var items = GetDisplayItems().ToList();
        double pointerCoord = vertical ? _lastPointerPos.Y : _lastPointerPos.X;

        foreach (var item in items)
        {
            if (item.Kind == DockItemKind.Separator)
            {
                item.TargetScale = 1.0;
                item.CurrentScale = 1.0;
                continue;
            }

            if (_isPointerInside && !_isReordering && maxScale > 1.01 &&
                _itemVisuals.TryGetValue(item.Id, out var vis))
            {
                double center = vertical
                    ? Canvas.GetTop(vis) + vis.Height / 2
                    : Canvas.GetLeft(vis) + vis.Width / 2;
                double dist = Math.Abs(pointerCoord - center);
                if (dist < radius)
                {
                    double t = Math.Cos((dist / radius) * (Math.PI / 2));
                    item.TargetScale = 1.0 + (maxScale - 1.0) * (t * t);
                }
                else
                {
                    item.TargetScale = 1.0;
                }
            }
            else
            {
                item.TargetScale = 1.0;
            }

            // 阻尼插值
            double next = item.CurrentScale + (item.TargetScale - item.CurrentScale) * 0.24;
            if (Math.Abs(next - item.TargetScale) > 0.004) stillActive = true;
            else next = item.TargetScale;
            item.CurrentScale = next;

            // 启动跳动动画
            if (_bounceStartTimes.TryGetValue(item.Id, out var startTime))
            {
                double elapsed = (DateTime.UtcNow - startTime).TotalSeconds;
                if (elapsed >= 1.1)
                {
                    item.BounceOffset = 0;
                    _bounceStartTimes.Remove(item.Id);
                }
                else
                {
                    double damping = Math.Exp(-elapsed * 2.2);
                    item.BounceOffset = Math.Abs(Math.Sin(elapsed * Math.PI * 3.0)) * (baseSize * 0.48) * damping;
                    stillActive = true;
                }
            }
            else
            {
                item.BounceOffset = 0;
            }
        }

        // 2. 自动隐藏滑出动画
        double targetHide = _isHidden ? 1.0 : 0.0;
        double nextHide = _hideProgress + (targetHide - _hideProgress) * 0.20;
        if (Math.Abs(nextHide - targetHide) > 0.005) stillActive = true;
        else nextHide = targetHide;
        _hideProgress = nextHide;

        LayoutAndPosition();

        if (!stillActive)
        {
            _isAnimating = false;
            CompositionTarget.Rendering -= OnAnimationFrame;
        }
    }

    private void LayoutAndPosition()
    {
        var items = GetDisplayItems().ToList();
        double baseSize = _config.Settings.IconBaseSize;
        double maxScale = _config.Settings.MaxScale;
        double spacing = _config.Settings.IconSpacing;
        double edgeMargin = _config.Settings.EdgeMargin;
        bool vertical = _config.Settings.Edge is DockEdge.Left or DockEdge.Right;

        // 预留放大余量 + 提示标签余量
        double headRoom = baseSize * (maxScale - 1.0) + 52;
        double sideRoom = baseSize * 0.9 + 28;
        double sepThick = 1.5;

        double totalPrimary = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            totalPrimary += it.Kind == DockItemKind.Separator ? sepThick + 8 : baseSize * it.CurrentScale;
            if (i < items.Count - 1) totalPrimary += spacing;
        }

        double maxPrimary = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            maxPrimary += it.Kind == DockItemKind.Separator ? sepThick + 8 : baseSize * Math.Min(maxScale, 1.38);
            if (i < items.Count - 1) maxPrimary += spacing;
        }

        double backdropPrimary = totalPrimary + (vertical ? _padY * 2 : _padX * 2);
        double backdropSecondary = baseSize + (vertical ? _padX * 2 : _padY * 2);

        double winW = vertical ? backdropSecondary + headRoom + edgeMargin : Math.Max(backdropPrimary, maxPrimary + _padX * 2) + sideRoom * 2;
        double winH = vertical ? Math.Max(backdropPrimary, maxPrimary + _padY * 2) + sideRoom * 2 : backdropSecondary + headRoom + edgeMargin;

        Width = winW;
        Height = winH;
        RootCanvas.Width = winW;
        RootCanvas.Height = winH;
        IconsLayer.Width = winW;
        IconsLayer.Height = winH;

        var screen = _autoHide.ResolveTargetScreen(_config.Settings);
        UpdateDpi();
        double scrLeft = screen.Bounds.Left / _dpiX;
        double scrTop = screen.Bounds.Top / _dpiY;
        double scrW = screen.Bounds.Width / _dpiX;
        double scrH = screen.Bounds.Height / _dpiY;

        double hideSlide = _hideProgress * (backdropSecondary + edgeMargin + 2);

        switch (_config.Settings.Edge)
        {
            case DockEdge.Bottom:
                Left = scrLeft + (scrW - winW) / 2;
                Top = scrTop + scrH - winH + hideSlide;
                break;
            case DockEdge.Top:
                Left = scrLeft + (scrW - winW) / 2;
                Top = scrTop - hideSlide;
                break;
            case DockEdge.Left:
                Left = scrLeft - hideSlide;
                Top = scrTop + (scrH - winH) / 2;
                break;
            case DockEdge.Right:
                Left = scrLeft + scrW - winW + hideSlide;
                Top = scrTop + (scrH - winH) / 2;
                break;
        }

        double bx = 0, by = 0, bw = 0, bh = 0;
        switch (_config.Settings.Edge)
        {
            case DockEdge.Bottom:
                bw = backdropPrimary;
                bh = backdropSecondary;
                bx = (winW - bw) / 2;
                by = winH - edgeMargin - bh;
                break;
            case DockEdge.Top:
                bw = backdropPrimary;
                bh = backdropSecondary;
                bx = (winW - bw) / 2;
                by = edgeMargin;
                break;
            case DockEdge.Left:
                bw = backdropSecondary;
                bh = backdropPrimary;
                bx = edgeMargin;
                by = (winH - bh) / 2;
                break;
            case DockEdge.Right:
                bw = backdropSecondary;
                bh = backdropPrimary;
                bx = winW - edgeMargin - bw;
                by = (winH - bh) / 2;
                break;
        }

        DockBackdrop.Width = bw;
        DockBackdrop.Height = bh;
        Canvas.SetLeft(DockBackdrop, bx);
        Canvas.SetTop(DockBackdrop, by);

        // 记录无隐藏偏移时的物理屏幕区域，供智能避让检测使用
        double topNoHide = _config.Settings.Edge switch
        {
            DockEdge.Bottom => Top + by - hideSlide,
            DockEdge.Top => Top + by + hideSlide,
            _ => Top + by
        };
        double leftNoHide = _config.Settings.Edge switch
        {
            DockEdge.Left => Left + bx + hideSlide,
            DockEdge.Right => Left + bx - hideSlide,
            _ => Left + bx
        };
        _dockPhysicalRect = new NativeMethods.RECT
        {
            Left = (int)(leftNoHide * _dpiX),
            Top = (int)(topNoHide * _dpiY),
            Right = (int)((leftNoHide + bw) * _dpiX),
            Bottom = (int)((topNoHide + bh) * _dpiY)
        };

        // 排布所有图标与分隔线
        double cursor = vertical ? by + _padY : bx + _padX;
        foreach (var it in items)
        {
            if (!_itemVisuals.TryGetValue(it.Id, out var vis)) continue;

            if (it.Kind == DockItemKind.Separator)
            {
                if (vertical)
                {
                    vis.Width = baseSize * 0.7;
                    vis.Height = sepThick;
                    Canvas.SetLeft(vis, bx + (bw - vis.Width) / 2);
                    Canvas.SetTop(vis, cursor + 4);
                }
                else
                {
                    vis.Width = sepThick;
                    vis.Height = baseSize * 0.7;
                    Canvas.SetLeft(vis, cursor + 4);
                    Canvas.SetTop(vis, by + (bh - vis.Height) / 2);
                }
                cursor += sepThick + 8 + spacing;
                continue;
            }

            double sz = baseSize * it.CurrentScale;
            vis.Width = sz;
            vis.Height = sz;

            if (_itemImages.TryGetValue(it.Id, out var img))
            {
                img.Width = sz;
                img.Height = sz;
                Canvas.SetLeft(img, 0);
                Canvas.SetTop(img, 0);
            }

            if (_itemDots.TryGetValue(it.Id, out var dot))
            {
                if (_config.Settings.Edge == DockEdge.Bottom)
                {
                    Canvas.SetLeft(dot, (sz - dot.Width) / 2);
                    Canvas.SetTop(dot, sz + 2);
                }
                else if (_config.Settings.Edge == DockEdge.Top)
                {
                    Canvas.SetLeft(dot, (sz - dot.Width) / 2);
                    Canvas.SetTop(dot, -6);
                }
                else if (_config.Settings.Edge == DockEdge.Left)
                {
                    Canvas.SetLeft(dot, -6);
                    Canvas.SetTop(dot, (sz - dot.Height) / 2);
                }
                else
                {
                    Canvas.SetLeft(dot, sz + 2);
                    Canvas.SetTop(dot, (sz - dot.Height) / 2);
                }
            }

            double x = 0, y = 0;
            switch (_config.Settings.Edge)
            {
                case DockEdge.Bottom:
                    x = cursor;
                    y = by + bh - _padY - sz - it.BounceOffset;
                    break;
                case DockEdge.Top:
                    x = cursor;
                    y = by + _padY + it.BounceOffset;
                    break;
                case DockEdge.Left:
                    x = bx + _padX + it.BounceOffset;
                    y = cursor;
                    break;
                case DockEdge.Right:
                    x = bx + bw - _padX - sz - it.BounceOffset;
                    y = cursor;
                    break;
            }

            Canvas.SetLeft(vis, x);
            Canvas.SetTop(vis, y);
            cursor += sz + spacing;
        }

        UpdateTooltipPosition();
    }

    private void UpdateTooltipPosition()
    {
        if (!_config.Settings.ShowTooltips || _hoveredItem == null || _isReordering || _previewWindow.IsVisible ||
            !_itemVisuals.TryGetValue(_hoveredItem.Id, out var vis))
        {
            TooltipPill.Visibility = Visibility.Collapsed;
            return;
        }

        TooltipText.Text = _hoveredItem.Name;
        TooltipPill.Visibility = Visibility.Visible;
        TooltipPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tw = TooltipPill.DesiredSize.Width;
        double th = TooltipPill.DesiredSize.Height;

        double vx = Canvas.GetLeft(vis);
        double vy = Canvas.GetTop(vis);
        double vw = vis.Width;
        double vh = vis.Height;

        switch (_config.Settings.Edge)
        {
            case DockEdge.Bottom:
                Canvas.SetLeft(TooltipPill, vx + (vw - tw) / 2);
                Canvas.SetTop(TooltipPill, vy - th - 10);
                break;
            case DockEdge.Top:
                Canvas.SetLeft(TooltipPill, vx + (vw - tw) / 2);
                Canvas.SetTop(TooltipPill, vy + vh + 10);
                break;
            case DockEdge.Left:
                Canvas.SetLeft(TooltipPill, vx + vw + 12);
                Canvas.SetTop(TooltipPill, vy + (vh - th) / 2);
                break;
            case DockEdge.Right:
                Canvas.SetLeft(TooltipPill, vx - tw - 12);
                Canvas.SetTop(TooltipPill, vy + (vh - th) / 2);
                break;
        }
    }

    private void AutoHideTimer_Tick(object? sender, EventArgs e)
    {
        if (_isShuttingDown) return;
        var screen = _autoHide.ResolveTargetScreen(_config.Settings);
        bool shouldHide = _autoHide.ShouldHide(
            _config.Settings,
            screen,
            _dockPhysicalRect,
            _isPointerInside || _previewWindow.IsPointerInside || _stackWindow.IsVisible,
            _isContextMenuOpen || _isReordering);

        if (shouldHide != _isHidden)
        {
            _isHidden = shouldHide;
            if (_isHidden)
            {
                TooltipPill.Visibility = Visibility.Collapsed;
                _previewWindow.HideAndClear();
            }
            EnsureAnimationLoop();
        }
        else if (_config.Settings.MonitorMode == MonitorMode.FollowMouse)
        {
            LayoutAndPosition();
        }
    }

    private void ApplyTaskbarSetting()
    {
        if (_config.Settings.HideNativeTaskbar)
        {
            TaskbarManager.SetTaskbarVisible(false);
            _config.Settings.LastHidTaskbar = true;
        }
        else if (TaskbarManager.IsHiddenByUs)
        {
            TaskbarManager.SetTaskbarVisible(true);
            _config.Settings.LastHidTaskbar = false;
        }
    }

    public void SetHideTaskbar(bool hide)
    {
        _config.Settings.HideNativeTaskbar = hide;
        ApplyTaskbarSetting();
        SaveConfig();
    }

    public void ForceShow()
    {
        _isHidden = false;
        EnsureAnimationLoop();
    }

    public void OpenSettings()
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_config.Settings, _configStore, () =>
        {
            UpdateTheme();
            ApplyTaskbarSetting();
            RebuildVisuals();
            LayoutAndPosition();
            SaveConfig();
            _appsTracker.RefreshNow();
        });
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void SaveConfig()
    {
        _config.Items = _pinnedItems.Select(i => i.ToConfig()).ToList();
        _configStore.Save(_config);
    }

    public void PrepareShutdown()
    {
        _isShuttingDown = true;
        _autoHideTimer.Stop();
        _recycleTimer.Stop();
        _hoverPreviewTimer.Stop();
        _appsTracker.Dispose();
        _previewWindow.Close();
        _stackWindow.Close();
        _settingsWindow?.Close();
        SaveConfig();
    }
}
