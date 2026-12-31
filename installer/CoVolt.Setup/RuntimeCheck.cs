using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Windows.Forms;

namespace CoVolt.Setup;

/// <summary>检测目标机是否已安装 .NET 10 桌面运行时（Co-Volt 主程序与 WPF OSD 依赖）。</summary>
internal static class RuntimeCheck
{
    private const string RuntimeKey = @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App";
    // .NET 10 为 LTS（支持至 2028-11-14）；直链对应 Microsoft.WindowsDesktop.App 10.0.16 x64，
    // 点「是」直接下载官方安装包，无需在网页上再挑选组件与架构。
    private const string Net10DesktopX64Url =
        "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe";

    /// <summary>主程序为 x64 net10.0 且未开启 Major 回滚，必须精确存在 10.x x64 桌面运行时。</summary>
    public static bool HasNet10Desktop()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RuntimeKey);
            if (key is not null)
            {
                foreach (string ver in key.GetValueNames())
                {
                    if (Version.TryParse(ver, out var v) && v.Major == 10) return true;
                }
            }
        }
        catch { }
        // 注册表缺失时按 64 位安装目录兜底
        try
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            if (Directory.Exists(root))
            {
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    if (Version.TryParse(name, out var v) && v.Major == 10) return true;
                }
            }
        }
        catch { }
        return false;
    }

    public static bool Ensure()
    {
        if (HasNet10Desktop()) return true;
        var result = MessageBox.Show(
            "未检测到 .NET 10 桌面运行时（Microsoft.WindowsDesktop.App 10.x x64）。\n\n" +
            "Co-Volt 主程序需要该运行时才能启动。请先下载并安装 .NET 10 桌面运行时，\n" +
            "安装完成后再重新运行本安装程序。\n\n" +
            "是否现在下载 .NET 10 桌面运行时（x64）？",
            "缺少 .NET 10 桌面运行时",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (result == DialogResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Net10DesktopX64Url) { UseShellExecute = true });
            }
            catch { }
        }
        return false;
    }
}
