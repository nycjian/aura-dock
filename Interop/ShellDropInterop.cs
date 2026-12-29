using System.IO;
using System.Runtime.InteropServices;

namespace AuraDock.Interop;

internal sealed class DroppedShellItem
{
    public string DisplayName { get; init; } = string.Empty;
    public string LaunchPath { get; init; } = string.Empty;
    public string? IconPath { get; init; }
    public bool IsVirtualApp { get; init; }
}

internal static class ShellDropInterop
{
    private const uint SIGDN_NORMALDISPLAY = 0x00000000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);

    public static List<DroppedShellItem> ExtractShellItems(System.Windows.IDataObject data)
    {
        var items = new List<DroppedShellItem>();

        if (!data.GetDataPresent("Shell IDList Array"))
            return items;

        try
        {
            object? raw = data.GetData("Shell IDList Array");
            if (raw is not MemoryStream ms)
                return items;

            byte[] buffer = ms.ToArray();
            if (buffer.Length < 8)
                return items;

            uint count = BitConverter.ToUInt32(buffer, 0);
            if (count == 0 || buffer.Length < 4 * (count + 2))
                return items;

            uint parentOffset = BitConverter.ToUInt32(buffer, 4);
            if (parentOffset >= buffer.Length)
                return items;

            GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                IntPtr basePtr = handle.AddrOfPinnedObject();
                IntPtr parentPidl = IntPtr.Add(basePtr, (int)parentOffset);

                for (int i = 0; i < count; i++)
                {
                    uint childOffset = BitConverter.ToUInt32(buffer, 4 + (i + 1) * 4);
                    if (childOffset >= buffer.Length) continue;

                    IntPtr childPidl = IntPtr.Add(basePtr, (int)childOffset);
                    IntPtr fullPidl = ILCombine(parentPidl, childPidl);
                    if (fullPidl == IntPtr.Zero) continue;

                    try
                    {
                        string? fsPath = GetName(fullPidl, SIGDN_FILESYSPATH);
                        string? display = GetName(fullPidl, SIGDN_NORMALDISPLAY);
                        string? parsing = GetName(fullPidl, SIGDN_DESKTOPABSOLUTEPARSING);

                        if (!string.IsNullOrWhiteSpace(fsPath) && (File.Exists(fsPath) || Directory.Exists(fsPath)))
                        {
                            items.Add(new DroppedShellItem
                            {
                                DisplayName = !string.IsNullOrWhiteSpace(display)
                                    ? display
                                    : Path.GetFileNameWithoutExtension(fsPath),
                                LaunchPath = fsPath,
                                IconPath = fsPath,
                                IsVirtualApp = false
                            });
                        }
                        else if (!string.IsNullOrWhiteSpace(parsing))
                        {
                            // 处理 Windows 开始菜单 UWP / 虚拟应用 (shell:AppsFolder\<AUMID>)
                            string launchTarget = parsing.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                                ? parsing
                                : NormalizeAppsFolderPath(parsing);

                            items.Add(new DroppedShellItem
                            {
                                DisplayName = !string.IsNullOrWhiteSpace(display) ? display : parsing,
                                LaunchPath = launchTarget,
                                IconPath = launchTarget,
                                IsVirtualApp = true
                            });
                        }
                    }
                    finally
                    {
                        ILFree(fullPidl);
                    }
                }
            }
            finally
            {
                handle.Free();
            }
        }
        catch
        {
            // ignore malformed drag payload
        }

        return items;
    }

    private static string NormalizeAppsFolderPath(string parsing)
    {
        if (parsing.StartsWith("::", StringComparison.Ordinal))
        {
            // 若已经是 ::{GUID}\AUMID 格式，转换为 shell:AppsFolder\... 或原样保留供 IShellItem 使用
            int slash = parsing.IndexOf('\\');
            if (slash > 0 && slash + 1 < parsing.Length)
            {
                string sub = parsing[(slash + 1)..];
                if (!sub.Contains('\\'))
                    return $"shell:AppsFolder\\{sub}";
            }
            return parsing;
        }
        if (parsing.Contains('!') && !parsing.Contains('\\'))
        {
            return $"shell:AppsFolder\\{parsing}";
        }
        return parsing;
    }

    private static string? GetName(IntPtr pidl, uint sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out IntPtr ppsz) == 0 && ppsz != IntPtr.Zero)
        {
            try
            {
                return Marshal.PtrToStringUni(ppsz);
            }
            finally
            {
                Marshal.FreeCoTaskMem(ppsz);
            }
        }
        return null;
    }
}
