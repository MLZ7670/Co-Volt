using System.Text.RegularExpressions;

namespace CoVolt.WinUI.Services;

/// <summary>
/// 按 CPU 名称从 resources/icons（Intel 官方原版徽章 55 张共享合并版）匹配对应徽章。
/// 仅匹配图标文件，不改动任何硬件识别信息；找不到时返回 null（隐藏徽章）。
/// </summary>
public static class CpuBadgeResolver
{
    private static string[]? _files;

    private static string[] Files()
    {
        if (_files is not null) return _files;
        string dir = Path.Combine(AppContext.BaseDirectory, "resources", "icons");
        try { _files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.png") : Array.Empty<string>(); }
        catch { _files = Array.Empty<string>(); }
        return _files;
    }

    /// <summary>返回相对 resources 目录的路径，供 Ui.LoadImage 加载。</summary>
    public static string? Resolve(string cpuName)
    {
        string[] files = Files();
        if (files.Length == 0 || string.IsNullOrWhiteSpace(cpuName)) return null;
        // 去掉 Intel 原厂字符串里的 (R)/(TM) 商标标记，避免打断 CORE / I7 的匹配
        string name = Regex.Replace(cpuName, @"\((?:R|TM)\)", "", RegexOptions.IgnoreCase).ToUpperInvariant();

        string? Find(params string[] tokens)
        {
            foreach (string f in files)
            {
                string fn = Path.GetFileName(f);
                bool ok = true;
                foreach (string t in tokens)
                    if (!fn.Contains(t, StringComparison.OrdinalIgnoreCase)) { ok = false; break; }
                if (ok) return "icons/" + fn;
            }
            return null;
        }

        // 从型号数字提取代际：i7-13620H → 13；i7-14650HX → 14；i7-9750H → 9；i7-980X → 1
        int gen = 0;
        var mGen = Regex.Match(name, @"\b(\d{1,2})(?:ST|ND|RD|TH)\s+GEN\b");
        if (mGen.Success) gen = int.Parse(mGen.Groups[1].Value);
        else
        {
            foreach (Match m in Regex.Matches(name, @"\b(\d{4,5})[A-Z]{0,3}\b"))
            {
                string digits = m.Groups[1].Value;
                int g = digits.Length >= 5 ? int.Parse(digits[..2]) : int.Parse(digits[..1]);
                if (g is >= 1 and <= 14) { gen = g; break; }
            }
        }
        string GenToken() => gen switch
        {
            >= 11 and <= 14 => "11th-14th",
            10 => "10th",
            9 => "9th",
            8 => "8th",
            7 => "7th",
            6 => "6th",
            4 or 5 => "4th-5th",
            2 or 3 => "2nd-3rd",
            1 => "1st",
            _ => "",
        };

        // Core Ultra（Series 3 为 Panther Lake 2026，其余 Series 1-2 为 MTL/ARL/LNL）
        var ultra = Regex.Match(name, @"CORE\s+ULTRA\s+(X?)([579])\b");
        if (ultra.Success)
        {
            string series = Regex.IsMatch(name, @"SERIES\s*3|\b3\d{2}[A-Z]")
                ? "Series 3" : "Series 1-2";
            return Find("Core Ultra " + ultra.Groups[1].Value + ultra.Groups[2].Value, series)
                ?? Find("Core Ultra " + ultra.Groups[1].Value + ultra.Groups[2].Value);
        }

        // 经典 Core i3/i5/i7/i9
        var coreI = Regex.Match(name, @"CORE\s+I([3579])\b");
        if (coreI.Success)
        {
            string tier = "Core i" + coreI.Groups[1].Value;
            string gt = GenToken();
            if (gt.Length > 0)
            {
                var hit = Find(tier, gt);
                if (hit is not null) return hit;
            }
            return Find(tier);
        }

        // 新命名 Core 3/5/7（无 i 前缀）
        var coreNew = Regex.Match(name, @"\bCORE\s+([357])\b");
        if (coreNew.Success)
            return Find("Core " + coreNew.Groups[1].Value + " Series")
                ?? Find("Core " + coreNew.Groups[1].Value);

        if (name.Contains("CORE 2 DUO")) return Find("Core 2 Duo");
        if (name.Contains("CORE 2 QUAD")) return Find("Core 2 Quad");

        // Xeon 细分
        var xeonW = Regex.Match(name, @"XEON\s+W([357])\b");
        if (xeonW.Success) return Find("Xeon W" + xeonW.Groups[1].Value);
        if (name.Contains("XEON 6")) return Find("Xeon 6");
        if (name.Contains("XEON") && name.Contains("SCALABLE"))
            return Find("Xeon Scalable", "4th-5th") ?? Find("Xeon Scalable", "1st-3rd");
        if (name.Contains("XEON")) return Find("Xeon E3-E5-E7");

        if (name.Contains("PENTIUM")) return Find("Pentium");
        if (name.Contains("CELERON")) return Find("Celeron");
        if (name.Contains("ATOM")) return Find("Atom");
        if (name.Contains("CENTRINO")) return Find("Centrino");

        return null;
    }
}
