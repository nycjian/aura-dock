using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AuraDock.Models;
using AuraDock.Services;

namespace AuraDock.Views;

public partial class FolderStackWindow : Window
{
    private readonly IconExtractor _iconExtractor;
    private DockItemViewModel? _currentItem;
    private bool _isDark;
    private bool _listView;
    private Action? _onChanged;

    public FolderStackWindow(IconExtractor iconExtractor)
    {
        _iconExtractor = iconExtractor;
        InitializeComponent();
    }

    public void ShowStack(
        DockItemViewModel item,
        Point anchorScreenDip,
        DockEdge edge,
        bool isDark,
        Action onChanged)
    {
        _currentItem = item;
        _isDark = isDark;
        _listView = item.StackListView;
        _onChanged = onChanged;

        ApplyTheme();
        LoadEntries();

        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : 392;
        double h = ActualHeight > 0 ? ActualHeight : 320;

        switch (edge)
        {
            case DockEdge.Bottom:
                Left = anchorScreenDip.X - w / 2;
                Top = anchorScreenDip.Y - h - 6;
                break;
            case DockEdge.Top:
                Left = anchorScreenDip.X - w / 2;
                Top = anchorScreenDip.Y + 6;
                break;
            case DockEdge.Left:
                Left = anchorScreenDip.X + 6;
                Top = anchorScreenDip.Y - h / 2;
                break;
            case DockEdge.Right:
                Left = anchorScreenDip.X - w - 6;
                Top = anchorScreenDip.Y - h / 2;
                break;
        }

        var wa = SystemParameters.WorkArea;
        if (Left < wa.Left + 6) Left = wa.Left + 6;
        if (Left + w > wa.Right - 6) Left = wa.Right - w - 6;
        if (Top < wa.Top + 6) Top = wa.Top + 6;
        if (Top + h > wa.Bottom - 6) Top = wa.Bottom - h - 6;

        Show();
        Activate();
    }

    private void ApplyTheme()
    {
        var fg = new SolidColorBrush(_isDark ? Color.FromRgb(236, 240, 248) : Color.FromRgb(30, 41, 59));
        RootBorder.Background = new SolidColorBrush(_isDark
            ? Color.FromArgb(236, 28, 32, 42)
            : Color.FromArgb(242, 244, 247, 252));
        RootBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(72, 255, 255, 255)
            : Color.FromArgb(160, 255, 255, 255));
        TitleText.Foreground = fg;
        FooterText.Foreground = fg;
        ToggleViewBtn.Foreground = fg;
    }

    private void LoadEntries()
    {
        if (_currentItem == null) return;
        string dir = _currentItem.Path;
        TitleText.Text = _currentItem.Name;
        ToggleViewBtn.Content = _listView ? "网格" : "列表";

        FilesControl.Items.Clear();

        if (!Directory.Exists(dir))
        {
            FooterText.Text = "文件夹路径不存在";
            return;
        }

        try
        {
            var entries = new DirectoryInfo(dir)
                .EnumerateFileSystemInfos()
                .Where(e => !e.Attributes.HasFlag(FileAttributes.Hidden))
                .OrderByDescending(e => e.LastWriteTimeUtc)
                .Take(48)
                .ToList();

            var panelFactory = _listView
                ? new FrameworkElementFactory(typeof(StackPanel))
                : new FrameworkElementFactory(typeof(UniformGrid));
            if (!_listView)
            {
                panelFactory.SetValue(UniformGrid.ColumnsProperty, 4);
            }
            FilesControl.ItemsPanel = new ItemsPanelTemplate(panelFactory);

            var hoverBrush = new SolidColorBrush(_isDark
                ? Color.FromArgb(36, 255, 255, 255)
                : Color.FromArgb(28, 15, 23, 42));
            var fg = new SolidColorBrush(_isDark
                ? Color.FromRgb(230, 236, 246)
                : Color.FromRgb(30, 41, 59));

            foreach (var entry in entries)
            {
                var icon = _iconExtractor.GetPathIcon(entry.FullName);
                var container = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = _listView ? new Thickness(8, 6, 8, 6) : new Thickness(4, 8, 4, 6),
                    Margin = new Thickness(2),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = entry.Name
                };

                if (_listView)
                {
                    var row = new DockPanel();
                    var img = new Image { Source = icon, Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(img, Dock.Left);
                    row.Children.Add(img);
                    var date = new TextBlock
                    {
                        Text = entry.LastWriteTime.ToString("MM/dd HH:mm"),
                        FontSize = 10.5,
                        Foreground = fg,
                        Opacity = 0.55,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    DockPanel.SetDock(date, Dock.Right);
                    row.Children.Add(date);
                    var name = new TextBlock
                    {
                        Text = entry.Name,
                        FontSize = 12,
                        Foreground = fg,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    row.Children.Add(name);
                    container.Child = row;
                }
                else
                {
                    var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    cell.Children.Add(new Image
                    {
                        Source = icon,
                        Width = 42,
                        Height = 42,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });
                    cell.Children.Add(new TextBlock
                    {
                        Text = entry.Name,
                        FontSize = 10.5,
                        Foreground = fg,
                        TextAlignment = TextAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                        MaxWidth = 76,
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                    container.Child = cell;
                }

                container.MouseEnter += (_, _) => container.Background = hoverBrush;
                container.MouseLeave += (_, _) => container.Background = Brushes.Transparent;
                string fullPath = entry.FullName;
                container.MouseLeftButtonUp += (_, _) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true });
                    }
                    catch { }
                    Hide();
                };

                FilesControl.Items.Add(container);
            }

            FooterText.Text = entries.Count == 0
                ? "空文件夹"
                : $"最近 {entries.Count} 项 · 单击直接打开";
        }
        catch (Exception ex)
        {
            FooterText.Text = $"无法读取: {ex.Message}";
        }
    }

    private void ToggleViewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItem == null) return;
        _listView = !_listView;
        _currentItem.StackListView = _listView;
        _onChanged?.Invoke();
        LoadEntries();
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItem == null) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_currentItem.Path}\"",
                UseShellExecute = true
            });
        }
        catch { }
        Hide();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (IsVisible) Hide();
    }
}
