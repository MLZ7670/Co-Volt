using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using System.Windows.Forms;

namespace CoVolt.Setup;

/// <summary>按屏幕 DPI 手动缩放布局尺寸（字体由 WinForms 按 DPI 自行渲染，无需再乘比例）。</summary>
internal static class UiScale
{
    private static readonly double Ratio = GetRatio();
    public static int Px(double dip) => (int)Math.Round(dip * Ratio);
    public static Padding Pad(int l, int t, int r, int b) => new(Px(l), Px(t), Px(r), Px(b));
    public static Size Sz(int w, int h) => new(Px(w), Px(h));
    private static double GetRatio()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Max(1.0, g.DpiX / 96.0);
        }
        catch { return 1.0; }
    }
}

internal static class InstallerUtil
{
    public const string AppName = "Co-Volt";
    public const string Version = "2.0.0";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Co-Volt";
    private const string AppRegKey = @"Software\Co-Volt";
    // 与 CoVolt.Core.Interop.SingleInstance.AppId 保持一致
    private const string AppUserModelId = @"CoVolt.MSR.Panel";
    private const string ExeName = "Co-Volt.exe";
    private const string UninstallerName = "Uninstall.exe";

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string DefaultInstallDir()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(pf, AppName);
    }

    public static string? ReadInstallDir()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(UninstallKey);
            string? dir = k?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return dir;
        }
        catch { }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(AppRegKey);
            string? dir = k?.GetValue("InstallDir") as string;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return dir;
        }
        catch { }
        return null;
    }

    public static string ExePath(string dir) => Path.Combine(dir, ExeName);

    public static bool HasInstalledUninstaller(string dir) => File.Exists(Path.Combine(dir, UninstallerName));

    /// <summary>安装目录内的独立卸载程序；复制失败时退回当前运行的安装器。</summary>
    public static string UninstallerPath(string dir) =>
        HasInstalledUninstaller(dir) ? Path.Combine(dir, UninstallerName) : Application.ExecutablePath;

    /// <summary>把安装器复制一份到安装目录，避免原安装包被删除或移动后卸载入口失效。</summary>
    public static bool InstallUninstaller(string dir)
    {
        try
        {
            string src = Path.GetFullPath(Application.ExecutablePath);
            string dst = Path.GetFullPath(Path.Combine(dir, UninstallerName));
            // 清除旧卸载遗留的「重启后删除本路径」标记，避免重装后一重启就把新 Uninstall.exe 删掉
            ClearPendingDelete(dst);
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) return File.Exists(dst);
            long srcSize = new FileInfo(src).Length;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { File.Copy(src, dst, true); }
                catch { System.Threading.Thread.Sleep(200); }
                // 以实际落盘结果为准：安全软件扫描可能造成瞬时锁异常但文件已写入，避免误报失败
                if (File.Exists(dst) && new FileInfo(dst).Length == srcSize) return true;
            }
            return false;
        }
        catch { return false; }
    }

    /// <summary>只移除 PendingFileRenameOperations 中针对目标路径的删除条目，不动任何其他条目。</summary>
    private static void ClearPendingDelete(string targetPath)
    {
        const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(sub, true);
            if (key is null) return;
            var raw = key.GetValue("PendingFileRenameOperations") as string[];
            if (raw is null || raw.Length < 2) return;
            string needle = @"\??\" + targetPath;
            var kept = new List<string>();
            bool changed = false;
            for (int i = 0; i + 1 < raw.Length; i += 2)
            {
                string src = raw[i], dst = raw[i + 1];
                bool isOurDelete = dst.Length == 0 &&
                    src.StartsWith(@"!\??\", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(src.Substring(1), needle, StringComparison.OrdinalIgnoreCase);
                if (isOurDelete) { changed = true; continue; }
                kept.Add(src); kept.Add(dst);
            }
            if (raw.Length % 2 != 0) kept.Add(raw[raw.Length - 1]);
            if (changed) key.SetValue("PendingFileRenameOperations", kept.ToArray(), RegistryValueKind.MultiString);
        }
        catch { }
    }

    /// <summary>
    /// 卸载后不再自删除 Uninstall.exe：Windows 不允许移动/删除正在运行的自身，
    /// 而 MoveFileEx 重启删除标记又会导致「卸载后未重启即重装」时新文件被误删。
    /// 这里只清理旧版本可能残留的重启删除标记，卸载程序保留在目录中，用户可随目录一起手动删除。
    /// </summary>
    public static void ScheduleSelfDelete(string dir)
    {
        try
        {
            string target = Path.GetFullPath(Path.Combine(dir, UninstallerName));
            ClearPendingDelete(target);
        }
        catch { }
    }

    /// <summary>从内嵌 app.ico 读取大尺寸图标，供向导右上角显示。</summary>
    public static Image? AppLogo(int size)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CoVolt.Setup.app.ico");
            if (stream is null) return null;
            using var icon = new Icon(stream);
            using var bmp = icon.ToBitmap();
            return new Bitmap(bmp, size, size);
        }
        catch { return null; }
    }

    /// <summary>GNU GPL v3 官方全文（内嵌文本资源）。</summary>
    public static string GplText()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CoVolt.Setup.GPL-3.0.txt");
            if (s is not null)
            {
                using var r = new StreamReader(s, System.Text.Encoding.UTF8);
                return r.ReadToEnd();
            }
        }
        catch { }
        return "";
    }

    public const string LicenseText =
        "Co-Volt 处理器调校面板 v2.0.0\n" +
        "免责声明与使用条款\n" +
        "\n" +
        "【一】按「原样」提供，无任何担保\n" +
        "  1. 本程序以「现状 / AS IS」方式提供，不附带任何明示或默示的担保与承诺，包括但不限于适销性、特定用途适用性、准确性、完整性、不侵权，以及任何功能在您的硬件、BIOS / UEFI、固件、操作系统或驱动版本上可用、生效或稳定的保证。\n" +
        "  2. 作者与联合开发者不承诺持续维护、修复、更新或提供技术支持。\n" +
        "\n" +
        "【二】风险自担，责任免除\n" +
        "  1. 本程序仅提供软件层面（MSR / OC Mailbox / MMIO）的处理器与内存调校能力，直接修改电压、倍频、功耗墙、温度阈值等硬件设置。此类操作存在固有的且不可预测的风险，可能导致系统不稳定、死机、无法启动、数据丢失、处理器 / 主板 / 内存 / 其他硬件永久损坏、保修失效或违反整机与部件厂商的规定。\n" +
        "  2. 您必须在充分评估风险、自行备份重要数据并自行进行稳定性测试后，自行决定是否使用及如何设置。\n" +
        "  3. 在法律允许的最大范围内，作者、联合开发者及分发者对因使用或无法使用本程序（含安装、卸载、升级、配置恢复、驱动注册、与其他调校软件共存等）而产生的任何直接、间接、偶然、特殊、惩罚性或后果性损失，包括但不限于硬件损坏、数据丢失、利润损失或业务中断，均不承担任何责任，即使已被告知发生此类损失的可能性。\n" +
        "\n" +
        "【三】非官方工具，无关联无背书\n" +
        "  1. 本程序与 Intel及其他硬件或软件厂商毫无关联，未获得任何授权、认可或背书，亦不替代任何原厂调校工具。\n" +
        "  2. 所有商标、商号及产品名称归其各自权利人所有。\n" +
        "  3. 与 Intel XTU 等第三方软件同时运行可能互相影响或产生不可预期的结果，本程序不保证与之兼容或共存无冲突。\n" +
        "\n" +
        "【四】随包组件与专有文件\n" +
        "  · WinRing0（BSD-3-Clause，附带许可文本）\n" +
        "  · InpOutX64（附带许可文本）\n" +
        "  · PawnIO / IntelMSR.bin（按其原始许可）\n" +
        "  · resources\\iocbios2 与 resources\\ipf 中随包附带 iocbios2 驱动与 IPF 运行库 / 驱动，仅用于本机自动注册驱动服务，请勿对外分发这些 Intel 专有文件；因再分发或自行修改本程序及其依赖引起的一切后果由实施者自行承担。\n" +
        "\n" +
        "【五】安装与同意\n" +
        "  1. 程序不会在安装时注册内核驱动，相关驱动由程序首次以管理员身份运行时按需注册；升级安装保留 config\\、logs\\ 与 profiles\\ 用户数据，卸载时亦默认保留上述数据。\n" +
        "  2. 点击「我同意此协议」并继续安装，即表示您已完整阅读、充分理解并自愿接受上述全部条款及下方 GNU GPL v3 许可文本；如不同意，请勿安装并立即卸载本程序。\n" +
        "\n" +
        "联合开发\n" +
        "矿场疾风 ｜ DeepSeek-4.1F-1214 ｜ Tencent Hunyuan-Hy4.1-flash\n" +
        "作者联系方式：QQ 1137079393";

    /// <summary>从内嵌 Payload.zip 解压到目标目录；兼容 Compress-Archive 的反斜杠路径。</summary>
    public static int ExtractPayload(string dir, Action<int, int, string>? progress = null)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("CoVolt.Setup.Payload.zip")
                           ?? throw new InvalidOperationException("找不到内置安装数据");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Directory.CreateDirectory(dir);
        int total = zip.Entries.Count;
        int done = 0;
        foreach (var entry in zip.Entries)
        {
            string rel = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(rel) || rel.EndsWith("/", StringComparison.Ordinal)) continue;
            string target = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("压缩包内存在非法路径：" + rel);
            string top = rel.Split(new[] { '/' })[0].ToLowerInvariant();
            if (top is "config" or "logs" or "profiles") continue; // 升级安装不覆盖用户设置、配置与日志
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            done++;
            progress?.Invoke(done, total, rel);
        }
        return done;
    }

    public static void WriteRegistry(string dir)
    {
        string exe = ExePath(dir);
        using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", exe);
            k.SetValue("UninstallString", $"\"{UninstallerPath(dir)}\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(AppRegKey))
            k.SetValue("InstallDir", dir);
        // 托盘通知顶部的应用名/图标取自 AppUserModelID 注册项；安装即注册，程序运行时随语言更新
        try
        {
            string icon = Path.Combine(dir, "resources", "CoVolt.png");
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppUserModelId);
            k.SetValue("DisplayName", "MSR调校面板");
            if (File.Exists(icon)) k.SetValue("IconUri", new Uri(icon).AbsoluteUri);
        }
        catch { }
    }

    public static void RemoveRegistry()
    {
        try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(AppRegKey, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\AppUserModelId\" + AppUserModelId, false); } catch { }
        // 清理程序为原生 Toast 创建的用户级开始菜单快捷方式
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
            if (File.Exists(lnk)) File.Delete(lnk);
        }
        catch { }
    }

    /// <summary>卸载时移除本安装目录 exe 的 Windows 图形首选项（程序在独显直连机型上写入的「高性能」）；精确按 exe 路径删一个值。</summary>
    public static void RemoveGpuPreference(string dir)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences", writable: true);
            k?.DeleteValue(ExePath(dir), throwOnMissingValue: false);
        }
        catch { }
    }

    /// <summary>卸载时删除本应用创建的开机自启计划任务（无论自启开关当时是否开启，均精确按任务名删除）。</summary>
    public static void RemoveAutostartTask()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                Arguments = "/Delete /TN \"Co-Volt Autostart\" /F",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return;
            p.WaitForExit(10000);
        }
        catch { }
    }

    /// <summary>仅在安装页主动勾选时调用：把本安装目录加入 Windows Defender 排除项，失败静默容错。</summary>
    public static bool AddDefenderExclusion(string dir) => SetDefenderExclusion(dir, add: true);

    /// <summary>卸载时精确移除本安装目录的排除项，不动用户已有的其它排除项。</summary>
    public static void RemoveDefenderExclusion(string dir)
    {
        try { SetDefenderExclusion(dir, add: false); } catch { }
    }

    private static bool SetDefenderExclusion(string dir, bool add)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\');
            var psi = new ProcessStartInfo("powershell.exe")
            {
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" +
                    (add ? "Add-MpPreference" : "Remove-MpPreference") +
                    " -ExclusionPath '" + full.Replace("'", "''") + "'\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            string err = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return false; }
            return p.ExitCode == 0 && string.IsNullOrWhiteSpace(err);
        }
        catch { return false; }
    }

    public static void CreateShortcuts(string dir, bool desktop, bool startMenu)
    {
        string exe = ExePath(dir);
        string icon = Path.Combine(dir, "resources", "CoVolt.ico");
        if (!File.Exists(icon)) icon = exe;
        if (startMenu)
        {
            string menuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName);
            Directory.CreateDirectory(menuDir);
            CreateShortcut(Path.Combine(menuDir, $"{AppName}.lnk"), exe, dir, icon, "Co-Volt CPU Tuning");
        }
        if (desktop)
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppName}.lnk"),
                exe, dir, icon, "Co-Volt CPU Tuning");
    }

    public static string PawnIoSetupPath(string dir) =>
        Path.Combine(dir, "resources", "pawnio", "PawnIO_setup.exe");

    public static void RemoveShortcuts()
    {
        string startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName);
        TryDelete(Path.Combine(startMenu, $"{AppName}.lnk"));
        TryDelete(Path.Combine(startMenu, $"卸载 {AppName}.lnk"));
        TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppName}.lnk"));
        try { if (Directory.Exists(startMenu) && Directory.GetFileSystemEntries(startMenu).Length == 0) Directory.Delete(startMenu); } catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>是否有 Co-Volt 主程序（含托盘后台进程）在运行。</summary>
    public static bool IsAppRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("Co-Volt");
            bool any = procs.Length > 0;
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
            return any;
        }
        catch { return false; }
    }

    public static void CloseRunningApp()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("Co-Volt"))
            {
                try { p.Kill(); p.WaitForExit(3000); }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch { }
    }

    /// <summary>删除程序文件；保留 config\、logs\、profiles\ 中的用户数据。</summary>
    public static void DeleteProgramFiles(string dir, bool keepUserData)
    {
        if (!Directory.Exists(dir)) return;
        string[] keep = keepUserData ? new[] { "config", "logs", "profiles" } : Array.Empty<string>();
        foreach (var file in Directory.GetFiles(dir))
        {
            if (Path.GetFileName(file).Equals(UninstallerName, StringComparison.OrdinalIgnoreCase)) continue;
            TryDelete(file);
        }
        foreach (var sub in Directory.GetDirectories(dir))
        {
            string name = Path.GetFileName(sub).ToLowerInvariant();
            if (Array.IndexOf(keep, name) >= 0) continue;
            try { Directory.Delete(sub, true); } catch { }
        }
        if (!keepUserData)
        {
            try { if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch { }
        }
    }

    private static void CreateShortcut(string lnk, string target, string args, string icon, string desc)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            link.SetPath(target);
            if (!string.IsNullOrEmpty(args)) link.SetArguments(args);
            link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            link.SetIconLocation(icon, 0);
            link.SetDescription(desc);
            ((IPersistFile)link).Save(lnk, false);
        }
        catch { }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile(out IntPtr ppszFileName);
    }
}
