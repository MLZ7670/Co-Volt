using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CoVolt.Core.Hardware;

/// <summary>按 CPU 名称解析微架构与桌面代数（machine.py 的 cpu_arch / cpu_generation 移植）。</summary>
public static class CpuIdent
{
    private static readonly Dictionary<int, string> Codenames = new()
    {
        [1] = "Nehalem", [2] = "Sandy Bridge", [3] = "Ivy Bridge", [4] = "Haswell", [5] = "Broadwell",
        [6] = "Skylake", [7] = "Kaby Lake", [8] = "Coffee Lake", [9] = "Coffee Lake Refresh",
        [10] = "Comet Lake", [11] = "Tiger Lake", [12] = "Alder Lake", [13] = "Raptor Lake",
        [14] = "Raptor Lake Refresh",
    };

    private static readonly Dictionary<int, (string Arch, string Label)> XeonE3Versions = new()
    {
        [1] = ("sandybridge", "Sandy Bridge"), [2] = ("ivybridge", "Ivy Bridge"),
        [3] = ("haswell", "Haswell"), [4] = ("broadwell", "Broadwell"),
        [5] = ("skylake", "Skylake"), [6] = ("skylake", "Skylake"),
    };

    private static readonly Dictionary<int, (string Arch, string Label)> XeonE57Versions = new()
    {
        [1] = ("sandybridge", "Sandy Bridge"), [2] = ("ivybridge", "Ivy Bridge"),
        [3] = ("haswell", "Haswell"), [4] = ("broadwell", "Broadwell"),
    };

    private static readonly Dictionary<int, (string Arch, string Label)> XeonScalable = new()
    {
        [1] = ("skylakex", "Skylake-X"), [2] = ("cascadelakex", "Cascade Lake-X"), [3] = ("icelake", "Ice Lake"),
    };

    private static (string Arch, string Label) XeonArch(string upper)
    {
        var m = Regex.Match(upper, @"\bE3-\d{4}\s*V(\d)");
        if (m.Success) return XeonE3Versions.GetValueOrDefault(int.Parse(m.Groups[1].Value), ("skylake", "Skylake"));
        if (Regex.IsMatch(upper, @"\bE3-\d{4}")) return ("sandybridge", "Sandy Bridge");

        m = Regex.Match(upper, @"\bE[57]-\d{4}\s*V(\d)");
        if (m.Success) return XeonE57Versions.GetValueOrDefault(int.Parse(m.Groups[1].Value), ("broadwell", "Broadwell"));
        if (Regex.IsMatch(upper, @"\bE[57]-\d{4}")) return ("sandybridge", "Sandy Bridge");

        m = Regex.Match(upper, @"\bE-(\d{2})\d{2}[A-Z]{0,2}\b");
        if (m.Success) return int.Parse(m.Groups[1].Value) >= 23 ? ("rocketlake", "Rocket Lake") : ("coffeelake", "Coffee Lake");

        m = Regex.Match(upper, @"\bW-(\d{2})\d{2}[A-Z]{0,2}\b");
        if (m.Success)
        {
            return int.Parse(m.Groups[1].Value) switch
            {
                21 => ("skylakex", "Skylake-X"), 22 => ("cascadelakex", "Cascade Lake-X"), 33 => ("icelake", "Ice Lake"),
                _ => ("sapphirerapids", "Sapphire Rapids"),
            };
        }

        m = Regex.Match(upper, @"\bD-(\d{2})\d{2}[A-Z]{0,2}\b");
        if (m.Success)
        {
            return int.Parse(m.Groups[1].Value) switch
            {
                15 => ("broadwell", "Broadwell"), 21 => ("skylake", "Skylake"), 27 => ("icelake", "Ice Lake"),
                _ => ("icelake", "Ice Lake"),
            };
        }

        m = Regex.Match(upper, @"(PLATINUM|GOLD|SILVER|BRONZE)\s+\d(\d)\d{2}");
        if (m.Success) return XeonScalable.GetValueOrDefault(int.Parse(m.Groups[2].Value), ("sapphirerapids", "Sapphire Rapids"));

        if (Regex.IsMatch(upper, @"\b[EXWL]?[357]\d{3}\b")) return ("nehalem", "Nehalem");
        return ("xeon", "Xeon");
    }

    private static (string Arch, string Label) EntryArch(string upper)
    {
        if (upper.Contains("ATOM")) return ("atom", "Atom");
        var m = Regex.Match(upper, @"\bN(\d{2,4})\b");
        if (m.Success) return int.Parse(m.Groups[1].Value) <= 350 ? ("alderlaken", "Alder Lake-N") : ("jasperlake", "Jasper Lake");
        if (Regex.IsMatch(upper, @"\bG[67]\d{3}\b")) return ("alderlake", "Alder Lake");
        if (upper.Contains("PENTIUM") || upper.Contains("CELERON"))
        {
            if (Regex.IsMatch(upper, @"PENTIUM\(R\)\s*(4|D)\b") || upper.Contains("PENTIUM 4") || upper.Contains("PENTIUM D"))
                return ("netburst", "NetBurst");
            return ("core2", "Core 2");
        }
        return ("unknown", "");
    }

    public static (string Arch, string Label) CpuArch(string name)
    {
        string upper = (name ?? "").ToUpperInvariant();
        if (upper.Contains("AMD") || upper.Contains("RYZEN")) return ("amd", "AMD");
        if (upper.Contains("ULTRA"))
        {
            var digits = Regex.Match(upper, @"ULTRA\s*\d\s*(\d{3})");
            int model = digits.Success ? int.Parse(digits.Groups[1].Value) : 0;
            var suffix = Regex.Match(upper, @"ULTRA\s*\d\s*\d{3}\s*([A-Z]+)");
            string suffixText = suffix.Success ? suffix.Groups[1].Value : "";
            if (suffixText.StartsWith("V")) return ("lunarlake", "Lunar Lake");
            if (model >= 200) return ("arrowlake", "Arrow Lake");
            return ("meteorlake", "Meteor Lake");
        }
        if (upper.Contains("XEON")) return XeonArch(upper);
        if (upper.Contains("CORE(TM)2") || upper.Contains("CORE 2") || upper.Contains("CORE2")) return ("core2", "Core 2");

        var newBrand = Regex.Match(upper, @"CORE(?:\(TM\))?\s*[3579]\s+(\d{3})[A-Z]");
        if (newBrand.Success)
        {
            int modelNum = int.Parse(newBrand.Groups[1].Value);
            return modelNum >= 200 ? ("raptorlake", "Raptor Lake Refresh") : ("raptorlake", "Raptor Lake");
        }

        var match = Regex.Match(upper, @"I[3579]-(\d{3,5})([A-Z]*)");
        if (!match.Success) return EntryArch(upper);
        string digits2 = match.Groups[1].Value;
        string suffix2 = match.Groups[2].Value;
        int generation;
        if (digits2.Length >= 5) generation = int.Parse(digits2[..2]);
        else if (digits2.Length == 4)
            generation = new[] { "10", "11", "12", "13", "14" }.Contains(digits2[..2]) ? int.Parse(digits2[..2]) : int.Parse(digits2[..1]);
        else generation = 1;

        if ((suffix2 == "X" || suffix2 == "XE") && generation is >= 7 and <= 10)
            return generation == 10 ? ("cascadelakex", "Cascade Lake-X") : ("skylakex", "Skylake-X");
        if (suffix2 == "X" && generation == 4) return ("ivybridge", "Ivy Bridge");
        if (generation == 5 && (digits2.StartsWith("58") || digits2.StartsWith("59"))) return ("haswell", "Haswell");
        if (generation == 6 && (digits2.StartsWith("68") || digits2.StartsWith("69"))) return ("broadwell", "Broadwell");
        if (generation == 10) return suffix2.Contains("G") ? ("icelake", "Ice Lake") : ("cometlake", "Comet Lake");
        if (generation == 11)
        {
            if (suffix2.Contains("G") || suffix2.Contains("H")) return ("tigerlake", "Tiger Lake");
            return ("rocketlake", "Rocket Lake");
        }
        return generation switch
        {
            1 => ("nehalem", "Nehalem"), 2 => ("sandybridge", "Sandy Bridge"), 3 => ("ivybridge", "Ivy Bridge"),
            4 => ("haswell", "Haswell"), 5 => ("broadwell", "Broadwell"), 6 => ("skylake", "Skylake"),
            7 => ("kabylake", "Kaby Lake"), 8 => ("coffeelake", "Coffee Lake"), 9 => ("coffeelake", "Coffee Lake Refresh"),
            12 => ("alderlake", "Alder Lake"), 13 => ("raptorlake", "Raptor Lake"), 14 => ("raptorlake", "Raptor Lake Refresh"),
            _ => ("unknown", ""),
        };
    }

    /// <summary>返回 (代数或 null, 代号)；AMD / Core Ultra 时 Generation 为 -1（代表字符串标记）。</summary>
    public static (int? Generation, string? Codename, bool IsUltra, bool IsAmd) CpuGeneration(string name)
    {
        string upper = (name ?? "").ToUpperInvariant();
        if (upper.Contains("AMD") || upper.Contains("RYZEN")) return (null, "AMD", false, true);
        if (upper.Contains("ULTRA")) return (null, "Core Ultra", true, false);
        var newBrand = Regex.Match(upper, @"CORE(?:\(TM\))?\s*[3579]\s+(\d{3})[A-Z]");
        if (newBrand.Success)
        {
            int gen = int.Parse(newBrand.Groups[1].Value) >= 200 ? 14 : 13;
            return (gen, Codenames.GetValueOrDefault(gen), false, false);
        }
        var match = Regex.Match(upper, @"I[3579]-(\d{3,5})");
        if (!match.Success) return (null, null, false, false);
        string digits = match.Groups[1].Value;
        int generation;
        if (digits.Length >= 5) generation = int.Parse(digits[..2]);
        else if (digits.Length == 4)
            generation = new[] { "10", "11", "12", "13", "14" }.Contains(digits[..2]) ? int.Parse(digits[..2]) : int.Parse(digits[..1]);
        else generation = 1;
        return (generation, Codenames.GetValueOrDefault(generation), false, false);
    }

    /// <summary>统一识别：返回 (archKey, generation, label, source)。</summary>
    public static (string Arch, int Generation, string Label, string Source) DetectArch(string name)
    {
        var (arch, label) = CpuArch(name);
        var (gen, _, _, _) = CpuGeneration(name);
        int? genNum = gen;
        if (!string.IsNullOrEmpty(arch) && arch != "unknown")
            return (arch, genNum ?? 0, label, "name");
        // 与 Python machine.detect_arch 一致：名称识别失败时用 CPUID 硬件信息兜底，
        // 避免 CPU 名称被改/读不到时整机能级判断降级。
        try
        {
            var (cpArch, cpLabel) = Cpuid.ArchByCpuid();
            if (!string.IsNullOrEmpty(cpArch) && cpArch != "unknown")
            {
                genNum ??= Cpuid.GenerationByArch(cpArch);
                return (cpArch, genNum ?? 0, string.IsNullOrEmpty(cpLabel) ? label : cpLabel!, "cpuid");
            }
        }
        catch { }
        return (arch.Length > 0 ? arch : "unknown", genNum ?? 0, label, "unknown");
    }

    public static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string ?? "Intel CPU").Trim();
        }
        catch { return "Intel CPU"; }
    }
}