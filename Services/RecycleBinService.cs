using System.Diagnostics;
using System.Runtime.InteropServices;
using AuraDock.Interop;

namespace AuraDock.Services;

public static class RecycleBinService
{
    public static long GetItemCount()
    {
        try
        {
            var info = new NativeMethods.SHQUERYRBINFO
            {
                cbSize = Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>()
            };
            int hr = NativeMethods.SHQueryRecycleBinW(null, ref info);
            return hr == 0 ? info.i64NumItems : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static void Open()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore
        }
    }

    public static bool Empty(IntPtr ownerHwnd)
    {
        try
        {
            int hr = NativeMethods.SHEmptyRecycleBinW(
                ownerHwnd, null, NativeMethods.SHERB_NOSOUND);
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SendToRecycleBin(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0) return false;

        try
        {
            string pFrom = string.Join('\0', list) + "\0\0";
            var op = new NativeMethods.SHFILEOPSTRUCTW
            {
                wFunc = NativeMethods.FO_DELETE,
                pFrom = pFrom,
                fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_NOERRORUI
            };
            int result = NativeMethods.SHFileOperationW(ref op);
            return result == 0 && !op.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }
}
