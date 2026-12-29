using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuraDock.Models;
using Microsoft.Win32;

namespace AuraDock.Services;

public class DockConfigStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "AuraDock";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string BaseDirectory { get; }
    public string ConfigPath { get; }
    public string CustomIconsDirectory { get; }

    public DockConfigStore()
    {
        string exeDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(dir)) exeDir = dir;
        }

        if (IsDirectoryWritable(exeDir))
        {
            BaseDirectory = exeDir;
        }
        else
        {
            BaseDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuraDock");
            Directory.CreateDirectory(BaseDirectory);
        }

        ConfigPath = Path.Combine(BaseDirectory, "dock-config.json");
        CustomIconsDirectory = Path.Combine(BaseDirectory, "icons");
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public DockConfiguration Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<DockConfiguration>(json, JsonOptions);
                if (cfg != null)
                {
                    cfg.Settings ??= new DockSettings();
                    cfg.Items ??= new List<DockItemConfig>();
                    cfg.Settings.AutoLaunch = IsAutoLaunchEnabled();
                    if (cfg.Items.Count == 0)
                    {
                        cfg.Items = CreateDefaultItems();
                    }
                    return cfg;
                }
            }
        }
        catch
        {
            // Fallback to defaults
        }

        var defaultCfg = new DockConfiguration
        {
            Settings = new DockSettings { AutoLaunch = IsAutoLaunchEnabled() },
            Items = CreateDefaultItems()
        };
        Save(defaultCfg);
        return defaultCfg;
    }

    public void Save(DockConfiguration config)
    {
        try
        {
            Directory.CreateDirectory(BaseDirectory);
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // ignore IO error on shutdown
        }
    }

    public string? ImportCustomIcon(string sourceFile)
    {
        try
        {
            if (!File.Exists(sourceFile)) return null;
            Directory.CreateDirectory(CustomIconsDirectory);
            string ext = Path.GetExtension(sourceFile);
            string fileName = $"icon_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
            string dest = Path.Combine(CustomIconsDirectory, fileName);
            File.Copy(sourceFile, dest, overwrite: true);
            return Path.Combine("icons", fileName);
        }
        catch
        {
            return null;
        }
    }

    public string ResolveIconPath(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return string.Empty;
        if (Path.IsPathRooted(iconPath)) return iconPath;
        return Path.Combine(BaseDirectory, iconPath);
    }

    public static bool IsAutoLaunchEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoLaunch(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    key.SetValue(RunValueName, $"\"{exe}\"");
                }
            }
            else
            {
                key.DeleteValue(RunValueName, false);
            }
        }
        catch
        {
            // ignore registry permission issues
        }
    }

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch
        {
            // ignore
        }
        return false;
    }

    private static List<DockItemConfig> CreateDefaultItems()
    {
        var items = new List<DockItemConfig>();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        void TryAddApp(string name, params string[] candidates)
        {
            foreach (var p in candidates)
            {
                if (File.Exists(p))
                {
                    items.Add(new DockItemConfig
                    {
                        Kind = DockItemKind.PinnedApp,
                        Name = name,
                        Path = p
                    });
                    return;
                }
            }
        }

        TryAddApp("文件资源管理器", Path.Combine(winDir, "explorer.exe"));
        TryAddApp("Edge 浏览器",
            Path.Combine(progFilesX86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe"));
        TryAddApp("Chrome",
            Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(progFilesX86, @"Google\Chrome\Application\chrome.exe"));
        TryAddApp("终端",
            Path.Combine(localApp, @"Microsoft\WindowsApps\wt.exe"));
        TryAddApp("记事本",
            Path.Combine(winDir, "notepad.exe"),
            Path.Combine(winDir, @"System32\notepad.exe"));

        // 分隔线
        items.Add(new DockItemConfig
        {
            Kind = DockItemKind.Separator,
            Name = "分隔线"
        });

        // 下载文件夹栈
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads))
        {
            items.Add(new DockItemConfig
            {
                Kind = DockItemKind.FolderStack,
                Name = "下载",
                Path = downloads
            });
        }

        // 动态回收站
        items.Add(new DockItemConfig
        {
            Kind = DockItemKind.RecycleBin,
            Name = "回收站",
            Path = "shell:RecycleBinFolder"
        });

        return items;
    }
}
