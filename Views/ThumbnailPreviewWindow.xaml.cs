using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AuraDock.Interop;
using AuraDock.Models;
using AuraDock.Services;

namespace AuraDock.Views;

public partial class ThumbnailPreviewWindow : Window
{
    private readonly List<IntPtr> _registeredThumbs = new();
    private readonly List<(Border Slot, IntPtr Thumb, IntPtr SrcHwnd)> _thumbSlots = new();
    private bool _isDark;

    public bool IsPointerInside { get; private set; }
    public event Action? PointerLeft;
    public event Action? WindowClosedByUser;

    public ThumbnailPreviewWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ApplyToolWindowNoActivate(hwnd);
        };
        LayoutUpdated += (_, _) => UpdateAllThumbnailRects();
        Closed += (_, _) => ClearThumbnails();
    }

    public void ShowForItem(
        DockItemViewModel item,
        Point anchorScreenCenterDip,
        DockEdge edge,
        bool isDark)
    {
        _isDark = isDark;
        ApplyTheme(isDark);
        ClearThumbnails();

        AppTitleText.Text = item.Windows.Count > 1
            ? $"{item.Name} · {item.Windows.Count} 个窗口"
            : item.Name;

        CardsPanel.Children.Clear();
        const double cardW = 196;
        const double thumbH = 118;

        // 限制同时展示最多 5 个实时缩略图
        var windows = item.Windows.Take(5).ToList();

        var hwndDest = new WindowInteropHelper(this).EnsureHandle();

        foreach (var win in windows)
        {
            var card = new Border
            {
                Width = cardW,
                Margin = new Thickness(4, 0, 4, 0),
                Padding = new Thickness(8, 6, 8, 8),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(isDark
                    ? Color.FromArgb(140, 255, 255, 255)
                    : Color.FromArgb(170, 255, 255, 255))
            };
            // 暗色下保持柔和卡片背景
            if (isDark)
            {
                card.Background = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
                card.BorderBrush = new SolidColorBrush(win.IsForeground
                    ? Color.FromArgb(180, 96, 165, 250)
                    : Color.FromArgb(40, 255, 255, 255));
            }
            else
            {
                card.Background = new SolidColorBrush(Color.FromArgb(185, 255, 255, 255));
                card.BorderBrush = new SolidColorBrush(win.IsForeground
                    ? Color.FromArgb(180, 59, 130, 246)
                    : Color.FromArgb(45, 15, 23, 42));
            }

            var stack = new StackPanel();

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var closeBtn = new TextBlock
            {
                Text = "✕",
                FontSize = 10,
                Width = 18,
                Height = 18,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(isDark
                    ? Color.FromArgb(190, 226, 232, 240)
                    : Color.FromArgb(180, 71, 85, 105)),
                Cursor = Cursors.Hand,
                ToolTip = "关闭窗口"
            };
            DockPanel.SetDock(closeBtn, Dock.Right);
            IntPtr targetHwnd = win.Hwnd;
            closeBtn.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                RunningAppsTracker.CloseWindow(targetHwnd);
                WindowClosedByUser?.Invoke();
                HideAndClear();
            };
            header.Children.Add(closeBtn);

            var title = new TextBlock
            {
                Text = win.Title,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(isDark
                    ? Color.FromRgb(236, 240, 248)
                    : Color.FromRgb(30, 41, 59))
            };
            header.Children.Add(title);
            stack.Children.Add(header);

            var thumbSlot = new Border
            {
                Width = cardW - 16,
                Height = thumbH,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(isDark
                    ? Color.FromArgb(90, 0, 0, 0)
                    : Color.FromArgb(24, 15, 23, 42))
            };
            stack.Children.Add(thumbSlot);
            card.Child = stack;

            card.MouseLeftButtonUp += (_, _) =>
            {
                RunningAppsTracker.BringWindowToFront(targetHwnd);
                HideAndClear();
            };
            card.MouseEnter += (_, _) =>
            {
                card.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            };
            card.MouseLeave += (_, _) =>
            {
                card.BorderBrush = new SolidColorBrush(win.IsForeground
                    ? Color.FromArgb(180, 59, 130, 246)
                    : (isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(45, 15, 23, 42)));
            };

            CardsPanel.Children.Add(card);

            if (NativeMethods.DwmRegisterThumbnail(hwndDest, targetHwnd, out IntPtr hThumb) == 0 && hThumb != IntPtr.Zero)
            {
                _registeredThumbs.Add(hThumb);
                _thumbSlots.Add((thumbSlot, hThumb, targetHwnd));
            }
        }

        UpdateLayout();

        // 计算定位
        double w = ActualWidth > 0 ? ActualWidth : (windows.Count * (cardW + 8) + 44);
        double h = ActualHeight > 0 ? ActualHeight : (thumbH + 92);

        switch (edge)
        {
            case DockEdge.Bottom:
                Left = anchorScreenCenterDip.X - w / 2;
                Top = anchorScreenCenterDip.Y - h - 4;
                break;
            case DockEdge.Top:
                Left = anchorScreenCenterDip.X - w / 2;
                Top = anchorScreenCenterDip.Y + 4;
                break;
            case DockEdge.Left:
                Left = anchorScreenCenterDip.X + 4;
                Top = anchorScreenCenterDip.Y - h / 2;
                break;
            case DockEdge.Right:
                Left = anchorScreenCenterDip.X - w - 4;
                Top = anchorScreenCenterDip.Y - h / 2;
                break;
        }

        ClampToWorkArea();

        if (!IsVisible) Show();
        UpdateLayout();
        UpdateAllThumbnailRects();
    }

    private void ClampToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (Left < wa.Left + 4) Left = wa.Left + 4;
        if (Left + ActualWidth > wa.Right - 4) Left = wa.Right - ActualWidth - 4;
        if (Top < wa.Top + 4) Top = wa.Top + 4;
    }

    private void UpdateAllThumbnailRects()
    {
        if (!IsVisible || _thumbSlots.Count == 0) return;

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        foreach (var (slot, thumb, _) in _thumbSlots)
        {
            if (slot.ActualWidth <= 1 || slot.ActualHeight <= 1) continue;
            Point topLeft = slot.TranslatePoint(new Point(0, 0), this);

            double slotW = slot.ActualWidth * dpiX;
            double slotH = slot.ActualHeight * dpiY;
            double slotX = topLeft.X * dpiX;
            double slotY = topLeft.Y * dpiY;

            double dstX = slotX, dstY = slotY, dstW = slotW, dstH = slotH;

            if (NativeMethods.DwmQueryThumbnailSourceSize(thumb, out var srcSize) == 0 &&
                srcSize.Width > 0 && srcSize.Height > 0)
            {
                double scale = Math.Min(slotW / srcSize.Width, slotH / srcSize.Height);
                dstW = srcSize.Width * scale;
                dstH = srcSize.Height * scale;
                dstX = slotX + (slotW - dstW) / 2;
                dstY = slotY + (slotH - dstH) / 2;
            }

            var props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_RECTDESTINATION | NativeMethods.DWM_TNP_VISIBLE |
                          NativeMethods.DWM_TNP_OPACITY | NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new NativeMethods.RECT
                {
                    Left = (int)Math.Round(dstX),
                    Top = (int)Math.Round(dstY),
                    Right = (int)Math.Round(dstX + dstW),
                    Bottom = (int)Math.Round(dstY + dstH)
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };

            NativeMethods.DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void ApplyTheme(bool isDark)
    {
        if (isDark)
        {
            RootBorder.Background = new SolidColorBrush(Color.FromArgb(228, 30, 34, 44));
            RootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
            AppTitleText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        }
        else
        {
            RootBorder.Background = new SolidColorBrush(Color.FromArgb(236, 244, 247, 252));
            RootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
            AppTitleText.Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        }
    }

    public void HideAndClear()
    {
        IsPointerInside = false;
        ClearThumbnails();
        Hide();
    }

    private void ClearThumbnails()
    {
        foreach (var h in _registeredThumbs)
        {
            NativeMethods.DwmUnregisterThumbnail(h);
        }
        _registeredThumbs.Clear();
        _thumbSlots.Clear();
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e) => IsPointerInside = true;

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        IsPointerInside = false;
        PointerLeft?.Invoke();
    }
}
