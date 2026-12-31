using System.Diagnostics;
using System.Runtime.InteropServices;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;

namespace CoVolt.Core.Sampling;

public sealed class CoreSample
{
    public int Cpu { get; set; }
    public bool IsP { get; set; }
    public double Mhz { get; set; }
    public double Load { get; set; }
    public int Temp { get; set; }
    public double C0 { get; set; }
    public double VoltageV { get; set; }
}

public sealed class Sample
{
    public List<CoreSample> Cores { get; } = new();
    public double PkgPowerW { get; set; }
    public double Pp0PowerW { get; set; } = -1;
    public double Pp1PowerW { get; set; } = -1;
    public double VoltageV { get; set; }
    public double BclkMhz { get; set; } = 100.0;
    public double RingMhz { get; set; }
    public int PkgTempC { get; set; }
    public int Tjmax { get; set; } = 100;
    public ulong LimitReasons { get; set; }
    public ulong RingLimitReasons { get; set; }
    public ulong GfxLimitReasons { get; set; }
    public ulong LimitHistory { get; set; }
    public int PCount { get; set; }
    public int ECount { get; set; }
}

/// <summary>每核频率/负载/温度/电压、封装功耗与限制原因采集。</summary>
public sealed class Sampler
{
    private readonly MsrBackendBase _backend;
    public int Generation { get; set; }
    public string Arch { get; set; } = "";

    public int CpuCount { get; }
    public List<int> PIndices { get; }
    public List<int> EIndices { get; }
    public int PCount => PIndices.Count;
    public int ECount => EIndices.Count;
    public int PPhysicalCores { get; }
    public int EPhysicalCores { get; }

    private readonly Dictionary<int, int> _smtRep;
    private readonly ulong[] _lastMperf;
    private readonly long[] _lastIdle;
    private readonly long[] _lastTotal;
    private readonly ulong[] _lastAperf;
    private double _lastTick;
    private bool _initialized;
    private ulong _lastEnergy, _lastPp0, _lastPp1;
    private double _lastEnergyTick, _lastPp0Tick, _lastPp1Tick;
    // 采样缓冲区复用：避免每秒采样都分配/释放非托管内存
    private IntPtr _timesBuf;
    private int _timesBufSize;

    public double BclkMhz { get; set; } = 100.0;
    public Func<double?>? BclkSource { get; set; }
    private double? _bclkExternal;

    public Sampler(MsrBackendBase backend, int generation = 0)
    {
        _backend = backend;
        Generation = generation;
        CpuCount = Environment.ProcessorCount;
        var (p, e, pCores, eCores) = Topology.Query();
        if (p is null)
        {
            p = Enumerable.Range(0, CpuCount).ToList();
            e = new List<int>();
            pCores = CpuCount;
            eCores = 0;
        }
        PIndices = p.OrderBy(x => x).ToList();
        EIndices = e.OrderBy(x => x).ToList();
        PPhysicalCores = pCores > 0 ? pCores : PIndices.Count;
        EPhysicalCores = eCores;
        _smtRep = Topology.SmtRepresentatives();
        _lastMperf = new ulong[Math.Max(CpuCount, 1)];
        _lastIdle = new long[Math.Max(CpuCount, 1)];
        _lastTotal = new long[Math.Max(CpuCount, 1)];
        _lastAperf = new ulong[Math.Max(CpuCount, 1)];
    }

    public Sample Next()
    {
        var s = new Sample
        {
            Tjmax = MsrAccess.ReadTjmax(_backend),
            PCount = PCount,
            ECount = ECount,
        };
        // 每次采样尝试一次实测 BCLK（InpOut 未开时回调立即返回 null，开销可忽略）；
        // 这样运行中打开 InpOutX64 后下一次刷新即可拿到真实值，关闭后继续沿用最近一次实测/缓存值。
        if (BclkSource is not null)
        {
            try
            {
                var v = BclkSource();
                if (v is > 0) { _bclkExternal = v; BclkMhz = v.Value; }
            }
            catch { }
        }
        s.BclkMhz = BclkMhz;

        int? uncore = MsrAccess.ReadUncoreRatio(_backend);
        if (uncore is not null) s.RingMhz = uncore.Value * BclkMhz;

        int count = CpuCount;
        int size = Marshal.SizeOf<NativeMethods.PROCESSOR_PERF_INFORMATION>();
        int need = size * count;
        if (_timesBufSize < need)
        {
            if (_timesBuf != IntPtr.Zero) Marshal.FreeHGlobal(_timesBuf);
            _timesBuf = Marshal.AllocHGlobal(need);
            _timesBufSize = need;
        }
        IntPtr buf = _timesBuf;
        bool haveTimes;
        try
        {
            haveTimes = NativeMethods.NtQuerySystemInformation(NativeMethods.SystemProcessorPerformanceInformation,
                buf, (uint)(size * count), out _) == 0;
        }
        catch { haveTimes = false; }

        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        double elapsed = _initialized && _lastTick > 0 ? now - _lastTick : 0.0;

        var pSet = new HashSet<int>(PIndices);
        var coreShared = new Dictionary<int, (ulong? Therm, ulong? PStatus)>();

        try
        {
            for (int i = 0; i < count; i++)
            {
                var cs = new CoreSample { Cpu = i, IsP = pSet.Contains(i) };
                int rep = _smtRep.TryGetValue(i, out int r) ? r : i;
                UIntPtr old = MsrBackendBase.PinCpu(i);
                ulong? mperf, therm, pstatus;
                try
                {
                    mperf = _backend.Read(MsrRegisters.MPERF);
                    if (rep == i)
                    {
                        therm = _backend.Read(MsrRegisters.THERM_STATUS);
                        pstatus = _backend.Read(MsrRegisters.PERF_STATUS);
                        coreShared[rep] = (therm, pstatus);
                    }
                    else if (coreShared.TryGetValue(rep, out var shared))
                    {
                        therm = shared.Therm; pstatus = shared.PStatus;
                    }
                    else
                    {
                        therm = _backend.Read(MsrRegisters.THERM_STATUS);
                        pstatus = _backend.Read(MsrRegisters.PERF_STATUS);
                    }
                }
                finally { MsrBackendBase.RestoreAffinity(old); }

                if (therm is not null)
                {
                    int readout = (int)((therm.Value >> 16) & 0x7F);
                    int temp = s.Tjmax - readout;
                    cs.Temp = temp is >= 0 and <= 120 ? temp : 0;
                }
                cs.VoltageV = MsrAccess.DecodeVoltage(pstatus);
                if (pstatus is not null)
                {
                    int ratio = (int)((pstatus.Value >> 8) & 0xFF);
                    if (ratio is > 0 and < 90) cs.Mhz = ratio * BclkMhz;
                }
                if (_initialized && mperf is not null && elapsed > 0.05)
                {
                    ulong dm = mperf.Value - _lastMperf[i];
                    if (dm > 0xFFFFFFFFUL) dm &= 0xFFFFFFFFUL;
                    double c0 = dm / elapsed / 1e6 / 10.0;
                    cs.C0 = Math.Max(0.0, Math.Min(100.0, c0));
                }
                _lastMperf[i] = mperf ?? 0;

                if (haveTimes)
                {
                    var info = Marshal.PtrToStructure<NativeMethods.PROCESSOR_PERF_INFORMATION>(buf + i * size);
                    long total = info.KernelTime + info.UserTime;
                    if (_initialized)
                    {
                        long didle = info.IdleTime - _lastIdle[i];
                        long dtotal = total - _lastTotal[i];
                        if (dtotal > 0) cs.Load = Math.Max(0.0, Math.Min(100.0, 100.0 * (dtotal - didle) / dtotal));
                    }
                    _lastIdle[i] = info.IdleTime;
                    _lastTotal[i] = total;
                }
                s.Cores.Add(cs);
            }
        }
        finally { /* 缓冲区复用，进程生命周期内不释放 */ }

        var pkgTherm = _backend.Read(MsrRegisters.PKG_THERM_STATUS);
        if (pkgTherm is not null) s.PkgTempC = s.Tjmax - (int)((pkgTherm.Value >> 16) & 0x7F);
        s.VoltageV = MsrAccess.ReadVoltage(_backend);

        double energyUnit = 1.0 / 16384.0;
        var units = _backend.Read(MsrRegisters.RAPL_UNIT);
        if (units is not null) energyUnit = Math.Pow(2, -(int)((units.Value >> 8) & 0x1F));

        var energy = _backend.Read(MsrRegisters.PKG_ENERGY);
        if (energy is not null)
        {
            if (_initialized && _lastEnergyTick > 0)
            {
                double dt = now - _lastEnergyTick;
                ulong delta = (energy.Value - _lastEnergy) & 0xFFFFFFFFUL;
                if (dt > 0) s.PkgPowerW = delta * energyUnit / dt;
            }
            _lastEnergy = energy.Value;
            _lastEnergyTick = now;
        }

        var pp0 = _backend.Read(MsrRegisters.PP0_ENERGY);
        if (pp0 is not null)
        {
            if (_initialized && _lastPp0Tick > 0)
            {
                double dt = now - _lastPp0Tick;
                ulong delta = (pp0.Value - _lastPp0) & 0xFFFFFFFFUL;
                if (dt > 0) s.Pp0PowerW = delta * energyUnit / dt;
            }
            _lastPp0 = pp0.Value;
            _lastPp0Tick = now;
        }

        var pp1 = _backend.Read(MsrRegisters.PP1_ENERGY);
        if (pp1 is not null)
        {
            if (_initialized && _lastPp1Tick > 0)
            {
                double dt = now - _lastPp1Tick;
                ulong delta = (pp1.Value - _lastPp1) & 0xFFFFFFFFUL;
                if (dt > 0) s.Pp1PowerW = delta * energyUnit / dt;
            }
            _lastPp1 = pp1.Value;
            _lastPp1Tick = now;
        }

        var (coreMsr, gfxMsr, ringMsr) = LimitReasons.LimitMsrs(Generation, Arch);
        s.LimitReasons = coreMsr is not null ? _backend.Read(coreMsr.Value) ?? 0 : 0;
        s.GfxLimitReasons = gfxMsr is not null ? _backend.Read(gfxMsr.Value) ?? 0 : 0;
        s.RingLimitReasons = ringMsr is not null ? _backend.Read(ringMsr.Value) ?? 0 : 0;

        _lastTick = now;
        _initialized = true;
        return s;
    }
}

/// <summary>CPU 拓扑查询（P/E 核划分 + SMT 代表核）。</summary>
public static class Topology
{
    public static (List<int>? P, List<int>? E, int PCores, int ECores) Query()
    {
        var entries = ReadCoreRelations(out _);
        if (entries.Count == 0) return (null, null, 0, 0);
        bool hybrid = entries.Select(e => e.Efficiency).Distinct().Count() > 1;
        var p = new List<int>(); var e = new List<int>();
        int pCores = 0, eCores = 0;
        foreach (var (eff, cpus) in entries)
        {
            if (!hybrid || eff > 0) { p.AddRange(cpus); pCores++; }
            else { e.AddRange(cpus); eCores++; }
        }
        return (p, e, pCores, eCores);
    }

    public static Dictionary<int, int> SmtRepresentatives()
    {
        var map = new Dictionary<int, int>();
        foreach (var (_, cpus) in ReadCoreRelations(out _))
        {
            if (cpus.Count == 0) continue;
            int rep = cpus.Min();
            foreach (int cpu in cpus) map[cpu] = rep;
        }
        return map;
    }

    private static List<(byte Efficiency, List<int> Cpus)> ReadCoreRelations(out uint totalLength)
    {
        var result = new List<(byte, List<int>)>();
        totalLength = 0;
        uint len = 0;
        NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, IntPtr.Zero, ref len);
        if (len == 0) return result;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, buf, ref len))
                return result;
            totalLength = len;
            int off = 0;
            int total = (int)len;
            while (off + 8 <= total)
            {
                uint rel = unchecked((uint)Marshal.ReadInt32(buf, off));
                uint size = unchecked((uint)Marshal.ReadInt32(buf, off + 4));
                if (size == 0) break;
                if (rel == NativeMethods.RelationProcessorCore)
                {
                    byte eff = Marshal.ReadByte(buf, off + 9);
                    ushort groupCount = unchecked((ushort)Marshal.ReadInt16(buf, off + 30));
                    var cpus = new List<int>();
                    for (int g = 0; g < groupCount; g++)
                    {
                        ulong mask = unchecked((ulong)Marshal.ReadInt64(buf, off + 32 + g * 16));
                        for (int cpu = 0; cpu < 64; cpu++)
                            if ((mask & (1UL << cpu)) != 0) cpus.Add(g * 64 + cpu);
                    }
                    result.Add((eff, cpus));
                }
                off += (int)size;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }
}