using System.Globalization;
using System.Windows.Media;
using CoVolt.Core.Sampling;

namespace CoVolt.Osd;

public sealed record OsdConfig(
    int Opacity,
    int FontSize,
    int IntervalMs,
    bool Lock,
    string BgColor,
    string TitleColor,
    string LabelColor,
    string ValueColor,
    string WarnColor,
    string HotColor,
    string[] Items,
    double? X,
    double? Y,
    bool Vertical = false,
    int LabelFontSize = 20)
{
    public static readonly string[] DefaultItems = { "load", "pavg", "eavg", "max", "temp", "power" };
    public const string DefaultBg = "0E131D", DefaultTitle = "7C9CFF", DefaultLabel = "B6C2D8",
        DefaultValue = "FFFFFF", DefaultWarn = "FFD166", DefaultHot = "F87171";

    public static Color ParseHex(string? hex, string fallback)
    {
        string s = (hex ?? "").Trim().Replace("#", "").ToUpperInvariant();
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            s = fallback;
        return Color.FromRgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16));
    }
}

public static class OsdLabels
{
    public static readonly (string Key, string Zh, string En)[] Items =
    {
        ("load",  "利用率",         "Utilization"),
        ("pavg",  "性能核平均频率", "P-core avg"),
        ("eavg",  "能效核平均频率", "E-core avg"),
        ("max",   "最高频率",       "Max frequency"),
        ("temp",  "温度",           "Temperature"),
        ("power", "功耗",           "Power"),
        ("volt",  "电压",           "Voltage"),
        ("ring",  "Ring 频率",      "Ring frequency"),
    };
}

public static class OsdMetrics
{
    public static Dictionary<string, string> Compute(Sample s, out int tempC)
    {
        double maxAll = 0, sumP = 0, sumE = 0, loadSum = 0;
        int nP = 0, nE = 0;
        foreach (var c in s.Cores)
        {
            if (c.Mhz > maxAll) maxAll = c.Mhz;
            loadSum += c.Load;
            if (c.IsP) { sumP += c.Mhz; nP++; }
            else { sumE += c.Mhz; nE++; }
        }
        tempC = s.PkgTempC;
        return new Dictionary<string, string>
        {
            ["load"] = $"{(s.Cores.Count > 0 ? loadSum / s.Cores.Count : 0):F1} %",
            ["pavg"] = nP > 0 ? $"{sumP / nP:F0} MHZ" : "--",
            ["eavg"] = nE > 0 ? $"{sumE / nE:F0} MHZ" : "--",
            ["max"] = maxAll > 0 ? $"{maxAll:F0} MHZ" : "--",
            ["temp"] = s.PkgTempC > 0 ? $"{s.PkgTempC:F1} °C" : "--",
            ["power"] = $"{s.PkgPowerW:F1} W",
            ["volt"] = $"{s.VoltageV:F3} V",
            ["ring"] = s.RingMhz > 0 ? $"{s.RingMhz:F0} MHZ" : "--",
            ["has_e"] = nE > 0 ? "1" : "0",
        };
    }
}
