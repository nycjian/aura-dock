using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using AuraDock.Interop;
using AuraDock.Models;

namespace AuraDock.Services;

public class IconExtractor
{
    private readonly DockConfigStore _configStore;
    private readonly ConcurrentDictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);

    private readonly ImageSource _recycleEmpty;
    private readonly ImageSource _recycleFull;
    private readonly ImageSource _folderFallback;
    private readonly ImageSource _appFallback;

    public IconExtractor(DockConfigStore configStore)
    {
        _configStore = configStore;
        _recycleEmpty = BuildRecycleBinIcon(false);
        _recycleFull = BuildRecycleBinIcon(true);
        _folderFallback = BuildFolderIcon();
        _appFallback = BuildAppFallbackIcon();
    }

    public ImageSource GetItemIcon(DockItemViewModel item)
    {
        if (!string.IsNullOrWhiteSpace(item.CustomIconPath))
        {
            string resolved = _configStore.ResolveIconPath(item.CustomIconPath);
            if (_cache.TryGetValue(resolved, out var cachedCustom) && cachedCustom != null)
                return cachedCustom;

            var custom = IconInterop.LoadImageFile(resolved);
            if (custom != null)
            {
                _cache[resolved] = custom;
                return custom;
            }
        }

        if (item.Kind == DockItemKind.RecycleBin)
        {
            return item.IsRecycleBinFull ? _recycleFull : _recycleEmpty;
        }

        if (item.Kind == DockItemKind.FolderStack)
        {
            var folderIcon = GetPathIcon(item.Path);
            return folderIcon ?? _folderFallback;
        }

        var icon = GetPathIcon(item.Path);
        return icon ?? _appFallback;
    }

    public ImageSource? GetPathIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_cache.TryGetValue(path, out var cached)) return cached;

        var img = IconInterop.GetHighResShellIcon(path, 128);
        if (img != null)
        {
            _cache[path] = img;
        }
        return img;
    }

    public void Invalidate(string? key = null)
    {
        if (string.IsNullOrWhiteSpace(key)) _cache.Clear();
        else _cache.TryRemove(key, out _);
    }

    private static ImageSource BuildRecycleBinIcon(bool full)
    {
        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            // 柔和圆角玻璃底座
            var bgBrush = new LinearGradientBrush(
                Color.FromArgb(245, 240, 244, 250),
                Color.FromArgb(245, 212, 220, 232),
                new Point(0, 0), new Point(0, 1));
            var bgPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1.5);
            ctx.DrawRoundedRectangle(bgBrush, bgPen, new Rect(6, 6, 84, 84), 22, 22);

            // 桶身
            var binBrush = new LinearGradientBrush(
                full ? Color.FromRgb(220, 227, 238) : Color.FromRgb(234, 239, 246),
                full ? Color.FromRgb(166, 178, 198) : Color.FromRgb(190, 200, 216),
                new Point(0, 0), new Point(1, 1));
            var binPen = new Pen(new SolidColorBrush(Color.FromRgb(138, 150, 170)), 2.2);

            var binGeo = new StreamGeometry();
            using (var gc = binGeo.Open())
            {
                gc.BeginFigure(new Point(28, 30), true, true);
                gc.LineTo(new Point(68, 30), true, false);
                gc.LineTo(new Point(62, 74), true, false);
                gc.LineTo(new Point(34, 74), true, false);
            }
            binGeo.Freeze();
            ctx.DrawGeometry(binBrush, binPen, binGeo);

            // 满桶纸团指示
            if (full)
            {
                var paper1 = new SolidColorBrush(Color.FromRgb(255, 255, 255));
                var paper2 = new SolidColorBrush(Color.FromRgb(235, 243, 255));
                var paperPen = new Pen(new SolidColorBrush(Color.FromRgb(160, 174, 196)), 1.2);
                ctx.DrawEllipse(paper1, paperPen, new Point(40, 28), 9, 6);
                ctx.DrawEllipse(paper2, paperPen, new Point(54, 27), 10, 7);
                ctx.DrawEllipse(paper1, paperPen, new Point(47, 23), 8, 5);
            }

            // 桶口椭圆
            ctx.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(245, 248, 252)),
                binPen,
                new Point(48, 30), 20, 4.5);

            // 极简竖条纹理
            var linePen = new Pen(new SolidColorBrush(Color.FromArgb(140, 120, 134, 156)), 2.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            ctx.DrawLine(linePen, new Point(40, 41), new Point(41.5, 65));
            ctx.DrawLine(linePen, new Point(48, 41), new Point(48, 65));
            ctx.DrawLine(linePen, new Point(56, 41), new Point(54.5, 65));
        }
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static ImageSource BuildFolderIcon()
    {
        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            var tabBrush = new SolidColorBrush(Color.FromRgb(74, 158, 245));
            ctx.DrawRoundedRectangle(tabBrush, null, new Rect(10, 20, 34, 18), 6, 6);
            var bodyBrush = new LinearGradientBrush(
                Color.FromRgb(116, 188, 255),
                Color.FromRgb(56, 138, 236),
                new Point(0, 0), new Point(0, 1));
            ctx.DrawRoundedRectangle(bodyBrush, null, new Rect(10, 28, 76, 52), 10, 10);
        }
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static ImageSource BuildAppFallbackIcon()
    {
        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(110, 130, 175),
                Color.FromRgb(70, 88, 128),
                new Point(0, 0), new Point(1, 1));
            ctx.DrawRoundedRectangle(bgBrush, null, new Rect(10, 10, 76, 76), 20, 20);
            ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), null, new Point(48, 48), 16, 16);
        }
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }
}
