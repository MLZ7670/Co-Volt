namespace CoVolt.Core.Msr;

/// <summary>Intel MSR 地址常量。</summary>
public static class MsrRegisters
{
    public const uint FIVR = 0x150;
    public const uint RAPL_UNIT = 0x606;
    public const uint PKG_POWER_LIMIT = 0x610;
    public const uint PKG_ENERGY = 0x611;
    public const uint PP0_ENERGY = 0x639;
    public const uint PP1_ENERGY = 0x641;
    public const uint PL4_CONTROL = 0x601;
    public const uint ECORE_RATIO = 0x650;
    public const uint PERF_STATUS = 0x198;
    public const uint THERM_STATUS = 0x19C;
    public const uint PKG_THERM_STATUS = 0x1B1;
    public const uint CLOCK_MOD = 0x19A;
    public const uint TEMP_TARGET = 0x1A2;
    public const uint TURBO_RATIO = 0x1AD;
    public const uint TURBO_RATIO_CORES = 0x1AE;
    public const uint ECORE_RATIO_CORES = 0x651;
    public const uint MISC_ENABLE = 0x1A0;
    public const uint ENERGY_PERF_BIAS = 0x1B0;
    public const uint POWER_CTL = 0x1FC;
    public const uint APERF = 0xE8;
    public const uint MPERF = 0xE7;
    public const uint PKG_CST_CONFIG = 0xE2;
    public const uint RING_RATIO = 0x620;
    public const uint UNCORE_PERF_STATUS = 0x621;
    public const uint PERF_CTL = 0x199;
    public const uint HWP_ENABLE = 0x770;
    public const uint HWP_CAPABILITY = 0x771;
    public const uint HWP_REQUEST_PKG = 0x772;
    public const uint HWP_REQUEST = 0x774;
    public const uint LIMIT_REASONS = 0x64F;
    public const uint CORE_LIMIT_REASONS_HSW = 0x690;
    public const uint GFX_LIMIT_REASONS = 0x6B0;
    public const uint RING_LIMIT_REASONS = 0x6B1;

    public const ulong LIMIT_STATUS_MASK = 0x7FFF;
    public const ulong LIMIT_LOG_MASK = 0x7FFF0000;

    public const ulong MCHBAR_BASE = 0xFEDC0000;
    public const ulong MMIO_RAPL_LIMIT = 0x59A0;
    public const ulong MMIO_RAPL_UNIT = 0x5938;

    public const ulong ICC_VOLT_OFFSET_MASK = 0x7FFUL << 21;
    public const ulong ICC_VOLT_TARGET_MASK = 0xFFFUL << 8;
    public const ulong ICC_VOLT_MODE_MASK = 1UL << 20;
}

public readonly record struct PowerLimit(
    double Pl1, double Pl2, double Tau1, double Tau2, bool En1, bool En2, bool Locked, bool UnitFallback = false);

public readonly record struct FivrDomainInfo(int Domain, int MaxRatio, int VoltMode, int OffsetMv, bool Valid);

public readonly record struct VfPoint(int Index, int Ratio, int OffsetMv);

public readonly record struct Pl4Info(double Watts, bool Locked, bool Supported);

public readonly record struct HwpRequest(byte Min, byte Max, byte Desired, byte Epp, bool Enabled);

public readonly record struct HwpCapability(byte Highest, byte Guaranteed, byte Efficient, byte Lowest);

public readonly record struct MmioWriteResult(bool Ok, string Message);

public enum LimitDomain { Core, Gfx, Ring }

/// <summary>IA / GT / Ring Performance Limit Reasons 位定义与文本化。</summary>
public static class LimitReasons
{
    public static readonly Dictionary<int, string> Core = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [4] = "可靠性限制", [5] = "平均温度墙", [6] = "VR 过热",
        [7] = "VR 电流墙", [8] = "EDP 其他", [9] = "DLVR 电流", [10] = "PL1", [11] = "PL2",
        [12] = "最大睿频", [13] = "多核衰减",
    };

    public static readonly Dictionary<int, string> CoreHaswell = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [4] = "核显驱动限制", [5] = "自主利用率限制", [6] = "VR 过热",
        [8] = "EDP 其他", [9] = "核心功耗限制", [10] = "PL1", [11] = "PL2", [12] = "最大睿频", [13] = "睿频切换",
    };

    public static readonly Dictionary<int, string> CoreLegacy = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [2] = "PL1", [3] = "PL2", [9] = "核心功耗限制", [10] = "VR 温度警告",
        [11] = "最大睿频", [12] = "EDP 限制", [13] = "睿频切换", [14] = "能效限制",
    };

    public static readonly Dictionary<int, string> Gfx = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [5] = "平均温度墙", [6] = "VR 过热", [7] = "VR 电流墙",
        [8] = "EDP 其他", [10] = "PL1", [11] = "PL2", [12] = "能效偏低",
    };

    public static readonly Dictionary<int, string> GfxMtl = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [2] = "内存功耗", [3] = "PECI 功耗", [5] = "平均温度墙",
        [6] = "VR 过热", [7] = "VR 电流墙", [8] = "EDP 其他", [10] = "PL1", [11] = "PL2",
        [12] = "能效偏低", [13] = "最大睿频", [14] = "最低功耗",
    };

    public static readonly Dictionary<int, string> GfxHaswell = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [4] = "核显驱动限制", [5] = "自主利用率限制", [6] = "VR 过热",
        [8] = "EDP 其他", [9] = "核显功耗限制", [10] = "PL1", [11] = "PL2",
    };

    public static readonly Dictionary<int, string> Ring = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [5] = "平均温度墙", [6] = "VR 过热", [7] = "VR 电流墙",
        [8] = "EDP 其他", [10] = "PL1", [11] = "PL2",
    };

    public static readonly Dictionary<int, string> RingHaswell = new()
    {
        [0] = "PROCHOT", [1] = "温度墙", [6] = "VR 过热", [8] = "EDP 其他", [10] = "PL1", [11] = "PL2",
    };

    private static readonly HashSet<string> OldArch = new() { "nehalem", "sandybridge", "ivybridge" };
    private static readonly HashSet<string> HaswellArch = new() { "haswell", "broadwell" };
    public static readonly HashSet<string> UltraArch = new() { "meteorlake", "arrowlake", "lunarlake" };
    public static readonly HashSet<string> UnsupportedArch = new() { "core2", "atom", "netburst" };
    private static readonly HashSet<string> NoFivrArch = new(OldArch.Concat(new[] { "jasperlake", "alderlaken" }).Concat(UnsupportedArch));
    private static readonly HashSet<string> NoHwpArch = new(OldArch.Concat(HaswellArch).Concat(UnsupportedArch).Concat(new[] { "jasperlake", "alderlaken" }));

    public static string ArchKey(int generation, string arch)
    {
        if (!string.IsNullOrEmpty(arch)) return arch;
        if (generation == 0) return "modern";
        if (generation <= 1) return "nehalem";
        if (generation <= 3) return "sandybridge";
        if (generation <= 5) return "haswell";
        return "skylake";
    }

    public static bool SupportsFivr(int generation, string arch)
    {
        string key = ArchKey(generation, arch);
        return !NoFivrArch.Contains(key) && key != "amd";
    }

    public static bool SupportsHwp(int generation, string arch)
    {
        string key = ArchKey(generation, arch);
        if (key == "amd" || NoHwpArch.Contains(key)) return false;
        if (generation > 0) return generation >= 6;
        if (UltraArch.Contains(key)) return true;
        return key == "modern" || key == "skylake";
    }

    public static (uint? Core, uint? Gfx, uint? Ring) LimitMsrs(int generation, string arch)
    {
        string key = ArchKey(generation, arch);
        if (key == "amd" || UnsupportedArch.Contains(key)) return (null, null, null);
        if (OldArch.Contains(key)) return (MsrRegisters.LIMIT_REASONS, null, null);
        if (HaswellArch.Contains(key))
            return (MsrRegisters.CORE_LIMIT_REASONS_HSW, MsrRegisters.GFX_LIMIT_REASONS, MsrRegisters.RING_LIMIT_REASONS);
        return (MsrRegisters.LIMIT_REASONS, MsrRegisters.GFX_LIMIT_REASONS, MsrRegisters.RING_LIMIT_REASONS);
    }

    public static Dictionary<int, string> Table(LimitDomain domain, int generation, string arch)
    {
        string key = ArchKey(generation, arch);
        switch (domain)
        {
            case LimitDomain.Gfx:
                if (HaswellArch.Contains(key)) return GfxHaswell;
                if (UltraArch.Contains(key)) return GfxMtl;
                return Gfx;
            case LimitDomain.Ring:
                return HaswellArch.Contains(key) ? RingHaswell : Ring;
            default:
                if (HaswellArch.Contains(key)) return CoreHaswell;
                if (OldArch.Contains(key)) return CoreLegacy;
                return Core;
        }
    }

    public static ulong Status(ulong value) => value & MsrRegisters.LIMIT_STATUS_MASK;

    public static ulong Log(ulong value) => (value >> 16) & MsrRegisters.LIMIT_STATUS_MASK;

    public static List<string> Names(ulong value, LimitDomain domain, int generation, string arch)
    {
        var table = Table(domain, generation, arch);
        var names = new List<string>();
        ulong known = 0;
        foreach (var kv in table)
        {
            known |= 1UL << kv.Key;
            if (((value >> kv.Key) & 1) != 0) names.Add(kv.Value);
        }
        if ((value & ~known & MsrRegisters.LIMIT_STATUS_MASK) != 0) names.Add("其他");
        return names;
    }

    public static string Text(ulong value, int maxItems, LimitDomain domain, int generation, string arch)
    {
        var names = Names(value, domain, generation, arch);
        if (names.Count == 0) return "无";
        if (names.Count > maxItems) return string.Join(" / ", names.Take(maxItems)) + " 等";
        return string.Join(" / ", names);
    }
}