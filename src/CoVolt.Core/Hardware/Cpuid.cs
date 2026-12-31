using System.Runtime.InteropServices;

namespace CoVolt.Core.Hardware;

/// <summary>
/// CPUID 硬件级识别（Python cpuid.py 的 1:1 移植）：CPU 名称被改/读不到时的兜底。
/// Windows x64 上通过 VirtualAlloc 分配可执行内存，放入一小段机器码执行 cpuid 指令。
/// </summary>
public static class Cpuid
{
    private static readonly Dictionary<int, (string Arch, string Label)> Fam6Models = new()
    {
        // Core 2 / Nehalem / Westmere
        [0x0E] = ("core2", "Core 2"), [0x0F] = ("core2", "Core 2"),
        [0x16] = ("core2", "Core 2"), [0x17] = ("core2", "Core 2"),
        [0x1D] = ("core2", "Core 2"),
        [0x1E] = ("nehalem", "Nehalem"), [0x1F] = ("nehalem", "Nehalem"),
        [0x2E] = ("nehalem", "Nehalem"), [0x25] = ("nehalem", "Westmere"),
        [0x2C] = ("nehalem", "Westmere"), [0x2F] = ("nehalem", "Westmere"),
        // Sandy / Ivy
        [0x2A] = ("sandybridge", "Sandy Bridge"), [0x2D] = ("sandybridge", "Sandy Bridge"),
        [0x3A] = ("ivybridge", "Ivy Bridge"), [0x3E] = ("ivybridge", "Ivy Bridge"),
        // Haswell / Broadwell
        [0x3C] = ("haswell", "Haswell"), [0x3F] = ("haswell", "Haswell"),
        [0x45] = ("haswell", "Haswell"), [0x46] = ("haswell", "Haswell"),
        [0x3D] = ("broadwell", "Broadwell"), [0x4F] = ("broadwell", "Broadwell"),
        [0x47] = ("broadwell", "Broadwell"), [0x56] = ("broadwell", "Broadwell"),
        // Skylake 系（含 Kaby/Coffee/Comet）
        [0x4E] = ("skylake", "Skylake"), [0x5E] = ("skylake", "Skylake"),
        [0x55] = ("skylakex", "Skylake-X"),
        [0x8E] = ("kabylake", "Kaby Lake"), [0x9E] = ("kabylake", "Kaby Lake"),
        [0xA5] = ("cometlake", "Comet Lake"), [0xA6] = ("cometlake", "Comet Lake"),
        [0x66] = ("skylake", "Cannon Lake"),
        // Ice / Tiger / Rocket Lake
        [0x6A] = ("icelake", "Ice Lake"), [0x6C] = ("icelake", "Ice Lake"),
        [0x7D] = ("icelake", "Ice Lake"), [0x7E] = ("icelake", "Ice Lake"),
        [0x9D] = ("icelake", "Ice Lake"),
        [0x8C] = ("tigerlake", "Tiger Lake"), [0x8D] = ("tigerlake", "Tiger Lake"),
        [0xA7] = ("rocketlake", "Rocket Lake"),
        // 12/13/14 代
        [0x97] = ("alderlake", "Alder Lake"), [0x9A] = ("alderlake", "Alder Lake"),
        [0xB7] = ("raptorlake", "Raptor Lake"), [0xBA] = ("raptorlake", "Raptor Lake"),
        [0xBF] = ("raptorlake", "Raptor Lake"),
        // Core Ultra
        [0xAC] = ("meteorlake", "Meteor Lake"), [0xAA] = ("meteorlake", "Meteor Lake"),
        [0xC5] = ("arrowlake", "Arrow Lake"), [0xC6] = ("arrowlake", "Arrow Lake"),
        [0xB5] = ("arrowlake", "Arrow Lake"),
        [0xBD] = ("lunarlake", "Lunar Lake"),
        // Xeon Scalable / Sapphire Rapids
        [0x8F] = ("sapphirerapids", "Sapphire Rapids"),
        [0xCF] = ("sapphirerapids", "Sapphire Rapids"),
        [0xAD] = ("sapphirerapids", "Granite Rapids"),
        // Atom 衍生（低功耗，功能受限）
        [0x1C] = ("atom", "Atom"), [0x26] = ("atom", "Atom"),
        [0x36] = ("atom", "Atom"), [0x27] = ("atom", "Atom"),
        [0x35] = ("atom", "Atom"), [0x37] = ("atom", "Atom"),
        [0x4D] = ("atom", "Atom"), [0x4A] = ("atom", "Atom"),
        [0x5A] = ("atom", "Atom"), [0x4C] = ("atom", "Atom"),
        [0x75] = ("atom", "Atom"), [0x5C] = ("atom", "Atom"),
        [0x5F] = ("atom", "Atom"), [0x7A] = ("jasperlake", "Jasper Lake"),
        [0x86] = ("atom", "Atom"), [0x96] = ("atom", "Atom"),
        [0x9C] = ("jasperlake", "Jasper Lake"),
        [0xBE] = ("alderlaken", "Alder Lake-N"), [0xB6] = ("atom", "Atom"),
        [0xAF] = ("atom", "Atom"),
    };

    // x64 CPUID stub: push rbx; mov rax,rcx; mov rcx,rdx; cpuid;
    // mov [r8],eax; mov [r8+4],ebx; mov [r8+8],ecx; mov [r8+12],edx; pop rbx; ret
    private static readonly byte[] CpuidCode =
    {
        0x53, 0x48, 0x89, 0xC8, 0x48, 0x89, 0xD1, 0x0F, 0xA2, 0x41, 0x89, 0x00,
        0x41, 0x89, 0x58, 0x04, 0x41, 0x89, 0x48, 0x08, 0x41, 0x89, 0x50, 0x0C,
        0x5B, 0xC3,
    };

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void FnCpuid(uint leaf, uint subleaf, IntPtr outRegs);

    [DllImport("kernel32", SetLastError = true)]
    private static extern IntPtr VirtualAlloc(IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool VirtualFree(IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    private static readonly object InitLock = new();
    private static IntPtr _code;
    private static FnCpuid? _fn;

    private static FnCpuid? GetFn()
    {
        if (_fn is not null) return _fn;
        if (IntPtr.Size != 8) return null;
        lock (InitLock)
        {
            if (_fn is not null) return _fn;
            try
            {
                IntPtr addr = VirtualAlloc(IntPtr.Zero, 64, 0x1000 | 0x2000, 0x40);
                if (addr == IntPtr.Zero) return null;
                Marshal.Copy(CpuidCode, 0, addr, CpuidCode.Length);
                _code = addr;
                _fn = Marshal.GetDelegateForFunctionPointer<FnCpuid>(addr);
                return _fn;
            }
            catch { return null; }
        }
    }

    /// <summary>返回 CPUID 的 [eax, ebx, ecx, edx]；失败返回 null。</summary>
    public static uint[]? Call(uint leaf, uint subleaf = 0)
    {
        var fn = GetFn();
        if (fn is null) return null;
        IntPtr buf = Marshal.AllocHGlobal(16);
        try
        {
            fn(leaf, subleaf, buf);
            return new[]
            {
                (uint)Marshal.ReadInt32(buf, 0), (uint)Marshal.ReadInt32(buf, 4),
                (uint)Marshal.ReadInt32(buf, 8), (uint)Marshal.ReadInt32(buf, 12),
            };
        }
        catch { return null; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>返回 (vendor, family, model, stepping)；失败返回 null。</summary>
    public static (string Vendor, int Family, int Model, int Stepping)? Signature()
    {
        var leaf0 = Call(0);
        if (leaf0 is null) return null;
        string Vendor(uint a, uint b, uint c, uint d) =>
            System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(b)) +
            System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(d)) +
            System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(c));
        string vendor = Vendor(leaf0[0], leaf0[1], leaf0[2], leaf0[3]);
        var leaf1 = Call(1);
        if (leaf1 is null) return null;
        uint eax = leaf1[0];
        int stepping = (int)(eax & 0xF);
        int model = (int)((eax >> 4) & 0xF);
        int family = (int)((eax >> 8) & 0xF);
        int extModel = (int)((eax >> 16) & 0xF);
        int extFamily = (int)((eax >> 20) & 0xFF);
        int fullFamily = family == 0xF ? family + extFamily : family;
        int fullModel = family is 0x6 or 0xF ? model + (extModel << 4) : model;
        return (vendor, fullFamily, fullModel, stepping);
    }

    /// <summary>用 CPUID 判定微架构，返回 (arch_key, 显示名)；无法判定返回 (null, null)。</summary>
    public static (string? Arch, string? Label) ArchByCpuid()
    {
        var sig = Signature();
        if (sig is null) return (null, null);
        var (vendor, family, model, _) = sig.Value;
        if (vendor.Contains("AuthenticAMD") || vendor.Contains("AMD")) return ("amd", "AMD");
        if (!vendor.Contains("GenuineIntel") && !vendor.Contains("Intel")) return (null, null);
        if (family == 6) return Fam6Models.TryGetValue(model, out var v) ? v : (null, null);
        return (null, null);
    }

    /// <summary>
    /// 按 XTU10 PlatformInformation 的拓扑算法取逻辑核所属 CCP/Tile：
    /// 在该逻辑核上执行 CPUID 0x1F subleaf 1，Tile = x2APIC ID(EDX) >> (EAX &amp; 0x1F)。
    /// 用于 XTU10 每 CCP TVB 命令的 p2 参数；无法判定返回 null。
    /// </summary>
    public static int? TileOfLogicalCore(int logicalCpu)
    {
        if (logicalCpu < 0 || logicalCpu >= 64) return null;
        UIntPtr old = MsrBackendBase.PinCpu(logicalCpu);
        try
        {
            var r = Call(0x1F, 1);
            if (r is null) return null;
            int shift = (int)(r[0] & 0x1F);
            if (shift >= 32) return null;
            return (int)(r[3] >> shift);
        }
        finally { MsrBackendBase.RestoreAffinity(old); }
    }

    /// <summary>
    /// 按 XTU10 PlatformInformation 取逻辑核 HGS index：CPUID 0x06/0 的 EDX bits31..16。
    /// 供 IPF CoreParkAction 按 hgs_index 寻址，不是 Windows 逻辑处理器号。
    /// </summary>
    public static int? HgsIndexOfLogicalCore(int logicalCpu)
    {
        if (logicalCpu < 0 || logicalCpu >= 64) return null;
        UIntPtr old = MsrBackendBase.PinCpu(logicalCpu);
        try
        {
            var r = Call(6, 0);
            if (r is null) return null;
            return (int)((r[3] & 0xFFFF0000u) >> 16);
        }
        finally { MsrBackendBase.RestoreAffinity(old); }
    }

    /// <summary>从 arch key 反推桌面代数；无桌面代数返回 null。</summary>
    public static int? GenerationByArch(string arch) => arch switch
    {
        "nehalem" => 1, "sandybridge" => 2, "ivybridge" => 3,
        "haswell" => 4, "broadwell" => 5, "skylake" => 6, "kabylake" => 7,
        "coffeelake" => 8, "cometlake" => 10, "icelake" => 10,
        "tigerlake" => 11, "rocketlake" => 11,
        "alderlake" => 12, "raptorlake" => 13,
        _ => null,
    };
}
