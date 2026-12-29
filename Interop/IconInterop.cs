using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AuraDock.Interop;

internal static class IconInterop
{
    [Flags]
    public enum SIIGBF
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage([MarshalAs(UnmanagedType.Struct)] NativeSize size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    private static readonly Guid IShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public static ImageSource? GetHighResShellIcon(string path, int size = 128)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, IShellItemImageFactoryGuid, out var factory);
            if (hr == 0 && factory != null)
            {
                try
                {
                    var nativeSize = new NativeSize { Width = size, Height = size };
                    hr = factory.GetImage(nativeSize, SIIGBF.IconOnly | SIIGBF.BiggerSizeOk, out IntPtr hBitmap);
                    if (hr != 0 || hBitmap == IntPtr.Zero)
                    {
                        hr = factory.GetImage(nativeSize, SIIGBF.BiggerSizeOk, out hBitmap);
                    }
                    if (hr == 0 && hBitmap != IntPtr.Zero)
                    {
                        try
                        {
                            var source = Imaging.CreateBitmapSourceFromHBitmap(
                                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            source.Freeze();
                            return source;
                        }
                        finally
                        {
                            NativeMethods.DeleteObject(hBitmap);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
        }
        catch
        {
            // Fallback below
        }

        try
        {
            if (File.Exists(path))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(size, size));
                    source.Freeze();
                    return source;
                }
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    public static ImageSource? LoadImageFile(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return null;
        try
        {
            var ext = Path.GetExtension(imagePath).ToLowerInvariant();
            if (ext == ".ico")
            {
                var decoder = BitmapDecoder.Create(
                    new Uri(imagePath, UriKind.Absolute),
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
                if (best != null)
                {
                    best.Freeze();
                    return best;
                }
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(imagePath, UriKind.Absolute);
            bmp.DecodePixelWidth = 192;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static (string TargetPath, string Arguments, string WorkingDirectory, string IconLocation) ResolveShortcut(string lnkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return (lnkPath, string.Empty, string.Empty, string.Empty);
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return (lnkPath, string.Empty, string.Empty, string.Empty);
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            string target = shortcut.TargetPath ?? lnkPath;
            string args = shortcut.Arguments ?? string.Empty;
            string workDir = shortcut.WorkingDirectory ?? string.Empty;
            string iconLoc = shortcut.IconLocation ?? string.Empty;
            Marshal.ReleaseComObject(shortcut);
            Marshal.ReleaseComObject(shell);
            return (target, args, workDir, iconLoc);
        }
        catch
        {
            return (lnkPath, string.Empty, string.Empty, string.Empty);
        }
    }
}
