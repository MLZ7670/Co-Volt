using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace CoVolt.Core.Hardware;

/// <summary>Windows 电源计划：处理器相关设置（powerplan.py 的移植）。</summary>
public static class PowerPlan
{
    private const string SubProcessor = "SUB_PROCESSOR";
    public const string ProcthrottleMin = "PROCTHROTTLEMIN";
    public const string ProcthrottleMax = "PROCTHROTTLEMAX";
    public const string PerfEpp = "PERFEPP";

    private static (int Code, string StdOut)? Run(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var sb = new StringBuilder();
            sb.Append(p.StandardOutput.ReadToEnd());
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return null; }
            sb.Append(p.StandardError.ReadToEnd());
            return (p.ExitCode, sb.ToString());
        }
        catch { return null; }
    }

    /// <summary>读取交流电源下某子项的百分比值；读不到返回 null。</summary>
    public static int? GetValue(string guid)
    {
        var r = Run("/query", "SCHEME_CURRENT", SubProcessor, guid);
        if (r is null || string.IsNullOrEmpty(r.Value.StdOut)) return null;
        string text = r.Value.StdOut;
        var m = Regex.Match(text, @"交流电源设置索引[:：]\s*0x([0-9A-Fa-f]+)");
        if (!m.Success) m = Regex.Match(text, @"0x([0-9A-Fa-f]{2,})");
        return m.Success ? Convert.ToInt32(m.Groups[1].Value, 16) : null;
    }

    /// <summary>设置交流电源下某子项的百分比值，并立即生效。</summary>
    public static bool SetValue(string guid, int percent)
    {
        string value = Math.Clamp(percent, 0, 100).ToString();
        var p1 = Run("/setacvalueindex", "SCHEME_CURRENT", SubProcessor, guid, value);
        if (p1 is null || p1.Value.Code != 0) return false;
        var p2 = Run("/setactive", "SCHEME_CURRENT");
        return p2 is not null && p2.Value.Code == 0;
    }

    public static int? GetMinState() => GetValue(ProcthrottleMin);
    public static bool SetMinState(int percent) => SetValue(ProcthrottleMin, percent);
}