using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CoVolt.Core.Msr;

/// <summary>MSR / OC Mailbox 读写与位域换算（Python 版 msr.py 的 1:1 移植）。</summary>
public static class MsrAccess
{
    // ---------------- OC Mailbox ----------------

    private static readonly HashSet<byte> WriteCmds = new()
    {
        0x11, 0x13, 0x15, 0x17, 0x19, 0x1B, 0x1D, 0x1F, 0x21, 0x23, 0x25, 0x27,
    };

    public static (bool Ok, uint OutData, byte Status) OcMailbox(MsrBackendBase backend, byte cmd,
        byte p1 = 0, byte p2 = 0, uint data = 0)
    {
        bool retryEmpty = backend.IsOcmb;
        if (backend.IsOcmb)
        {
            (bool Ok, uint OutData, byte Status) last = (false, 0, 0xFF);
            int attempts = retryEmpty ? 3 : 1;
            for (int i = 0; i < attempts; i++)
            {
                var r = backend.MailboxCommand(cmd, p1, p2, data);
                if (!r.Ok) return (false, 0, 0xFF);
                last = r;
                if (retryEmpty && r.Status == 0 && r.OutData == 0 && !WriteCmds.Contains(cmd)) continue;
                return last;
            }
            return last;
        }

        uint ifce = 0x80000000u | cmd | ((uint)p1 << 8) | ((uint)p2 << 16);
        ulong value = ((ulong)ifce << 32) | data;
        (bool Ok, uint OutData, byte Status)? lastRes = null;
        int tries = retryEmpty ? 3 : 2;
        bool locked = OcMailboxMutex.Acquire();
        try
        {
            for (int attempt = 0; attempt < tries; attempt++)
            {
                if (!backend.Write(MsrRegisters.FIVR, value)) return (false, 0, 0xFF);
                for (int spin = 0; spin < 300; spin++)
                {
                    var cur = backend.Read(MsrRegisters.FIVR);
                    if (cur is null) break;
                    uint curIfce = (uint)(cur.Value >> 32);
                    if ((curIfce & 0x80000000u) == 0)
                    {
                        uint outData = (uint)(cur.Value & 0xFFFFFFFF);
                        byte status = (byte)(curIfce & 0xFF);
                        lastRes = (true, outData, status);
                        if (retryEmpty && status == 0 && outData == 0 && !WriteCmds.Contains(cmd))
                            break; // 空响应，重读
                        return lastRes.Value;
                    }
                    Thread.Sleep(1);
                }
                Thread.Sleep(2);
            }
        }
        finally { if (locked) OcMailboxMutex.Release(); }
        return lastRes ?? (false, 0, 0xFF);
    }

    public static (bool Ok, uint OutData, byte Status) OcMailboxOnCore(MsrBackendBase backend, int logicalCpu,
        byte cmd, byte p1 = 0, byte p2 = 0, uint data = 0)
    {
        ulong g0, g1;
        if (logicalCpu < 64) { g0 = 1UL << logicalCpu; g1 = 0; }
        else { g0 = 0; g1 = 1UL << (logicalCpu - 64); }

        if (backend.IsOcmb)
        {
            var full = backend.MailboxCommandOnCore(cmd, g0, g1, p1, p2, data);
            if (!full.Ok) return (false, full.OutData, full.Status);
            if (full.Status == 0 && full.OutData == 0 && cmd != 0x11 && cmd != 0x1D)
            {
                var again = backend.MailboxCommandOnCore(cmd, g0, g1, p1, p2, data);
                if (again.Ok) return again;
            }
            return full;
        }

        // WinRing0 / PawnIO 的 FIVR 逐核命令靠线程亲和定位目标核：写入与轮询读都必须固定在同一核上。
        UIntPtr oldAffinity = MsrBackendBase.PinCpu(logicalCpu);
        bool locked = OcMailboxMutex.Acquire();
        try
        {
            uint ifce = 0x80000000u | cmd | ((uint)p1 << 8) | ((uint)p2 << 16);
            ulong word = ((ulong)ifce << 32) | data;
            (bool Ok, uint OutData, byte Status)? lastRes = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!backend.WriteMultiMsr(MsrRegisters.FIVR, g0, g1, ulong.MaxValue, word))
                    return (false, 0, 0xFF);
                for (int spin = 0; spin < 300; spin++)
                {
                    var cur = backend.Read(MsrRegisters.FIVR);
                    if (cur is null) break;
                    uint curIfce = (uint)(cur.Value >> 32);
                    if ((curIfce & 0x80000000u) == 0)
                    {
                        uint outData = (uint)(cur.Value & 0xFFFFFFFF);
                        byte status = (byte)(curIfce & 0xFF);
                        lastRes = (true, outData, status);
                        if (status == 0 && outData == 0 && cmd != 0x11 && cmd != 0x1D) break;
                        return lastRes.Value;
                    }
                    Thread.Sleep(1);
                }
                Thread.Sleep(2);
            }
            return lastRes ?? (false, 0, 0xFF);
        }
        finally
        {
            if (locked) OcMailboxMutex.Release();
            MsrBackendBase.RestoreAffinity(oldAffinity);
        }
    }

    private static ulong ComposeFivr(byte cmd, byte p1, byte p2, uint data) =>
        (((ulong)(0x80000000u | cmd | ((uint)p1 << 8) | ((uint)p2 << 16))) << 32) | data;

    public static int? ReadField183(MsrBackendBase backend)
    {
        var r = OcMailbox(backend, 0x14, 0, 0, 0);
        if (!r.Ok || r.Status != 0) return null;
        return (int)((r.OutData >> 3) & 1);
    }

    public static bool WriteField183(MsrBackendBase backend, int value)
    {
        var r = OcMailbox(backend, 0x14, 0, 0, 0);
        if (!r.Ok || r.Status != 0) return false;
        uint newWord = (r.OutData & ~(1u << 3)) | (value != 0 ? (1u << 3) : 0u);
        var w = OcMailbox(backend, 0x15, 0, 0, newWord);
        return w.Ok && w.Status == 0;
    }

    public static int DecodeOffsetMv(uint data)
    {
        int raw = (int)((data >> 21) & 0x7FF);
        int signed = (raw & 0x400) != 0 ? raw - 0x800 : raw;
        return (int)Math.Round(signed * 1000.0 / 1024.0);
    }

    public static uint EncodeOffset(int millivolts)
    {
        int clamped = Math.Min(999, Math.Max(-1000, millivolts));
        return (uint)((int)Math.Round(clamped * 1024.0 / 1000.0) & 0x7FF);
    }

    public static int DecodeTargetMv(uint data) => (int)Math.Round(((data >> 8) & 0xFFF) * 1000.0 / 1024.0);

    public static uint EncodeTargetMv(int millivolts)
    {
        if (millivolts == 0) return 0;
        uint raw = (uint)Math.Round(millivolts * 1024.0 / 1000.0);
        return Math.Min(0xFFFu, raw);
    }

    public static uint? ReadCoreVoltageWord(MsrBackendBase backend, int logicalCpu)
    {
        var r = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
        return r.Ok && r.Status == 0 ? r.OutData : null;
    }

    public static (bool Ok, uint Back, string Error) WriteCoreVoltageField(MsrBackendBase backend, int logicalCpu,
        uint mask, uint value)
    {
        int? prev183 = ReadField183(backend);
        bool opened = prev183 is not null && prev183 != 1;
        if (opened && !WriteField183(backend, 1)) return (false, 0, "field183 置位失败");
        try
        {
            var r = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
            if (!r.Ok || r.Status != 0) return (false, 0, $"读取失败 cc={r.Status}");
            uint newWord = (r.OutData & ~mask) | (value & mask);
            var w = OcMailboxOnCore(backend, logicalCpu, 0x11, 0, 0, newWord);
            if (!w.Ok || w.Status != 0) return (false, 0, $"写入失败 cc={w.Status}");
            for (int i = 0; i < 3; i++)
            {
                var back = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
                if (back.Ok && back.Status == 0 && (back.OutData & mask) == (value & mask))
                    return (true, back.OutData, "");
            }
            return (false, 0, "回读不一致");
        }
        finally
        {
            if (opened) WriteField183(backend, prev183!.Value);
        }
    }

    public static int? ReadCoreVoltageOffset(MsrBackendBase backend, int logicalCpu)
    {
        var r = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
        return r.Ok && r.Status == 0 ? DecodeOffsetMv(r.OutData) : null;
    }

    public static List<int?> ReadCoreVoltageOffsetsLive(MsrBackendBase backend, IEnumerable<int> logicalCpus)
    {
        var cpus = logicalCpus.ToList();
        if (cpus.Count == 0) return new List<int?>();
        int? prev = ReadField183(backend);
        bool opened = prev is not null && prev != 1;
        if (opened && !WriteField183(backend, 1)) return Enumerable.Repeat<int?>(null, cpus.Count).ToList();
        try
        {
            var vals = new List<int?>();
            foreach (int cpu in cpus)
            {
                var r = OcMailboxOnCore(backend, cpu, 0x10, 0, 0, 0);
                vals.Add(r.Ok && r.Status == 0 ? DecodeOffsetMv(r.OutData) : null);
            }
            return vals;
        }
        finally
        {
            if (opened) WriteField183(backend, prev!.Value);
        }
    }

    public static (bool Ok, int? ActualMv, string Error) WriteCoreVoltageOffset(MsrBackendBase backend, int logicalCpu, int millivolts)
    {
        int? prev183 = ReadField183(backend);
        bool opened = prev183 is not null && prev183 != 1;
        if (opened && !WriteField183(backend, 1)) return (false, null, "field183 置位失败");
        try
        {
            var r = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
            if (!r.Ok || r.Status != 0) return (false, null, $"读取失败 cc={r.Status}");
            int target = Math.Max(-1000, Math.Min(1000, millivolts));
            int curMv = DecodeOffsetMv(r.OutData);
            // 已是目标值时不写入：启动自动应用 / 整批同步逐核回写开销极大，且重复写没有意义。
            if (Math.Abs(curMv - target) <= 1) return (true, curMv, "");
            uint newWord = (r.OutData & ~(uint)MsrRegisters.ICC_VOLT_OFFSET_MASK) |
                           ((EncodeOffset(millivolts) & 0x7FF) << 21);
            var w = OcMailboxOnCore(backend, logicalCpu, 0x11, 0, 0, newWord);
            if (!w.Ok || w.Status != 0) return (false, null, $"写入失败 cc={w.Status}");
            int? gotMv = null;
            for (int i = 0; i < 3; i++)
            {
                var back = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
                if (!back.Ok || back.Status != 0) continue;
                gotMv = DecodeOffsetMv(back.OutData);
                if (Math.Abs(gotMv.Value - target) <= 1) return (true, gotMv, "");
            }
            return (false, gotMv, "回读不一致");
        }
        finally
        {
            if (opened) WriteField183(backend, prev183!.Value);
        }
    }

    /// <summary>
    /// 批量同步多核电压偏移：field183 只开/关一次，逐核先读后写，已是目标值的核直接跳过。
    /// 返回失败核数。
    /// </summary>
    public static int SyncCoreVoltageOffsets(MsrBackendBase backend, IReadOnlyList<int> logicalCpus, int millivolts)
    {
        if (logicalCpus.Count == 0) return 0;
        int target = Math.Max(-1000, Math.Min(1000, millivolts));
        int? prev183 = ReadField183(backend);
        bool opened = prev183 is not null && prev183 != 1;
        if (opened && !WriteField183(backend, 1)) return logicalCpus.Count;
        int failed = 0;
        try
        {
            foreach (int cpu in logicalCpus)
            {
                var r = OcMailboxOnCore(backend, cpu, 0x10, 0, 0, 0);
                if (!r.Ok || r.Status != 0) { failed++; continue; }
                if (Math.Abs(DecodeOffsetMv(r.OutData) - target) <= 1) continue;
                uint newWord = (r.OutData & ~(uint)MsrRegisters.ICC_VOLT_OFFSET_MASK) |
                               ((EncodeOffset(millivolts) & 0x7FF) << 21);
                var w = OcMailboxOnCore(backend, cpu, 0x11, 0, 0, newWord);
                if (!w.Ok || w.Status != 0) { failed++; continue; }
                bool ok = false;
                for (int i = 0; i < 3; i++)
                {
                    var back = OcMailboxOnCore(backend, cpu, 0x10, 0, 0, 0);
                    if (back.Ok && back.Status == 0 && Math.Abs(DecodeOffsetMv(back.OutData) - target) <= 1)
                    {
                        ok = true;
                        break;
                    }
                }
                if (!ok) failed++;
            }
            return failed;
        }
        finally
        {
            if (opened) WriteField183(backend, prev183!.Value);
        }
    }

    // ---------------- FIVR 电压偏移 ----------------

    public static uint? ReadFivrData(MsrBackendBase backend, int plane)
    {
        var r = OcMailbox(backend, 0x10, (byte)plane, 0, 0);
        return r.Ok && r.Status == 0 ? r.OutData : null;
    }

    public static int? ReadFivr(MsrBackendBase backend, int plane)
    {
        var data = ReadFivrData(backend, plane);
        return data is null ? null : DecodeOffsetMv(data.Value);
    }

    public static FivrDomainInfo? ReadFivrInfo(MsrBackendBase backend, int domain)
    {
        var data = ReadFivrData(backend, domain);
        if (data is null) return null;
        return new FivrDomainInfo(domain, (int)(data.Value & 0xFF), (int)((data.Value >> 20) & 3),
            DecodeOffsetMv(data.Value), true);
    }

    public static int? WriteFivr(MsrBackendBase backend, int plane, int millivolts)
    {
        var cur = ReadFivrData(backend, plane);
        if (cur is null) return null;
        if (cur.Value == 0xFFE00000 && (millivolts == 0 || millivolts == -1)) return -1;
        uint newData = (cur.Value & ~(0x7FFu << 21)) | ((EncodeOffset(millivolts) & 0x7FF) << 21);
        Thread.Sleep(2);
        var w = OcMailbox(backend, 0x11, (byte)plane, 0, newData);
        if (!w.Ok || w.Status != 0) return null;
        int? got = null;
        for (int i = 0; i < 4; i++)
        {
            Thread.Sleep(3);
            got = ReadFivr(backend, plane);
            if (got is not null && Math.Abs(got.Value - millivolts) <= 1) break;
        }
        return got;
    }

    // ---------------- 功耗墙 ----------------

    public static (double PowerUnit, double TimeUnit) ReadUnits(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.RAPL_UNIT);
        if (raw is null) return (0.125, 1.0 / 1024.0);
        double powerUnit = Math.Pow(2, -(int)(raw.Value & 0xF));
        double timeUnit = Math.Pow(2, -(int)((raw.Value >> 16) & 0xF));
        return (powerUnit, timeUnit);
    }

    public static double DecodeTimeWindow(int field, double? timeUnit = null)
    {
        field &= 0x7F;
        int y = field & 0x1F;
        int f = (field >> 5) & 0x3;
        double unit = timeUnit ?? 1.0 / 1024.0;
        double seconds = Math.Pow(2, y) * (1.0 + f / 4.0) * unit;
        return Math.Round(seconds, 4);
    }

    public static int EncodeTimeWindow(double seconds, double? timeUnit = null)
    {
        double unit = timeUnit ?? 1.0 / 1024.0;
        double value = Math.Max(0.0, seconds) / unit;
        if (value <= 1.0) return 0;
        int y = Math.Min(0x1F, (int)Math.Log2(value));
        double b = Math.Pow(2, y);
        int f = (int)(4.0 * (value - b) / b);
        f = Math.Max(0, Math.Min(0x3, f));
        return (y & 0x1F) | ((f & 0x3) << 5);
    }

    public static double TimeWindowMax(MsrBackendBase backend)
    {
        var (_, timeUnit) = ReadUnits(backend);
        double unit = timeUnit > 0 ? timeUnit : 1.0 / 1024.0;
        return DecodeTimeWindow(0x7F, unit);
    }

    public static double PowerLimitMax(double powerUnit) => Math.Round(0x7FFF * (powerUnit > 0 ? powerUnit : 0.125), 2);

    public static (double PowerUnit, double TimeUnit, bool Fallback) MmioUnits(uint unitRaw, MsrBackendBase? backend = null)
    {
        int puField = (int)(unitRaw & 0xF);
        int tuField = (int)((unitRaw >> 16) & 0xF);
        bool fallback = puField == 0xF || tuField == 0xF;
        if (fallback)
        {
            try
            {
                if (backend is not null)
                {
                    var (msrPu, msrTu) = ReadUnits(backend);
                    puField = Math.Max(0, Math.Min(15, (int)Math.Round(-Math.Log2(msrPu))));
                    tuField = Math.Max(0, Math.Min(15, (int)Math.Round(-Math.Log2(msrTu))));
                }
                else { puField = 3; tuField = 10; }
            }
            catch { puField = 3; tuField = 10; }
        }
        return (Math.Pow(2, -puField), Math.Pow(2, -tuField), fallback);
    }

    public static PowerLimit? ReadMmioPowerLimit(InpOut io, MsrBackendBase? backend = null)
    {
        if (!io.IsOpen) return null;
        try
        {
            uint unitRaw = io.ReadPhysicalDword(MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_UNIT);
            uint lo = io.ReadPhysicalDword(MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_LIMIT);
            uint hi = io.ReadPhysicalDword(MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_LIMIT + 4);
            return DecodePowerLimit(((ulong)hi << 32) | lo, unitRaw, backend);
        }
        catch { return null; }
    }

    private static PowerLimit DecodePowerLimit(ulong raw, uint unitRaw, MsrBackendBase? backend)
    {
        var (pu, tu, fallback) = MmioUnits(unitRaw, backend);
        return new PowerLimit(
            (raw & 0x7FFF) * pu,
            ((raw >> 32) & 0x7FFF) * pu,
            DecodeTimeWindow((int)((raw >> 17) & 0x7F), tu),
            DecodeTimeWindow((int)((raw >> 49) & 0x7F), tu),
            ((raw >> 15) & 1) != 0,
            ((raw >> 47) & 1) != 0,
            ((raw >> 63) & 1) != 0,
            fallback);
    }

    public static MmioWriteResult WriteMmioPowerLimit(InpOut io, double? pl1 = null, double? pl2 = null,
        double? tau1 = null, double? tau2 = null, MsrBackendBase? backend = null)
    {
        if (!io.IsOpen) return new MmioWriteResult(false, "InpOut 未就绪");
        try
        {
            ulong addr = MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_LIMIT;
            uint unitRaw = io.ReadPhysicalDword(MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_UNIT);
            uint lo = io.ReadPhysicalDword(addr);
            uint hi = io.ReadPhysicalDword(addr + 4);
            ulong raw = ((ulong)hi << 32) | lo;
            var (pu, tu, _) = MmioUnits(unitRaw, backend);
            if (((raw >> 63) & 1) != 0) return new MmioWriteResult(false, "MMIO 功耗限制已锁定（bit63），重启前无法修改");

            ulong value = raw;
            if (pl1 is not null)
            {
                ulong v = (ulong)Math.Max(1, Math.Min(0x7FFF, (int)Math.Round(pl1!.Value / pu)));
                value = (value & ~0x7FFFUL) | v;
            }
            if (tau1 is not null)
            {
                ulong t = (ulong)(EncodeTimeWindow(Math.Max(0.0, tau1!.Value), tu) & 0x7F);
                value = (value & ~(0x7FUL << 17)) | (t << 17);
            }
            if (pl2 is not null)
            {
                ulong v = (ulong)Math.Max(1, Math.Min(0x7FFF, (int)Math.Round(pl2!.Value / pu)));
                value = (value & ~(0x7FFFUL << 32)) | (v << 32);
            }
            if (tau2 is not null)
            {
                ulong t = (ulong)(EncodeTimeWindow(Math.Max(0.0, tau2!.Value), tu) & 0x7F);
                value = (value & ~(0x7FUL << 49)) | (t << 49);
            }

            io.WritePhysicalDword(addr, (uint)(value & 0xFFFFFFFF));
            io.WritePhysicalDword(addr + 4, (uint)(value >> 32));
            Thread.Sleep(10);
            ulong back = ((ulong)io.ReadPhysicalDword(addr + 4) << 32) | io.ReadPhysicalDword(addr);
            if (back != value)
                return new MmioWriteResult(false, $"回读不符：写入 0x{value:X16}，回读 0x{back:X16}（可能被 EC 覆盖或锁定）");
            return new MmioWriteResult(true, $"写入成功 0x{back:X16}");
        }
        catch (Exception ex)
        {
            return new MmioWriteResult(false, $"写入失败：{ex.Message}");
        }
    }

    public static PowerLimit? ReadPowerLimit(MsrBackendBase backend)
    {
        var (powerUnit, timeUnit) = ReadUnits(backend);
        var raw = backend.Read(MsrRegisters.PKG_POWER_LIMIT);
        if (raw is null) return null;
        return new PowerLimit(
            (raw.Value & 0x7FFF) * powerUnit,
            ((raw.Value >> 32) & 0x7FFF) * powerUnit,
            DecodeTimeWindow((int)((raw.Value >> 17) & 0x7F), timeUnit),
            DecodeTimeWindow((int)((raw.Value >> 49) & 0x7F), timeUnit),
            ((raw.Value >> 15) & 1) != 0,
            ((raw.Value >> 47) & 1) != 0,
            ((raw.Value >> 63) & 1) != 0);
    }

    public static (bool Ok, string? Error) WritePowerLimit(MsrBackendBase backend, double? pl1 = null, double? pl2 = null,
        double? tau1 = null, double? tau2 = null, bool? en1 = null, bool? en2 = null, bool lockBit = false)
    {
        var (powerUnit, timeUnit) = ReadUnits(backend);
        var raw = backend.Read(MsrRegisters.PKG_POWER_LIMIT);
        if (raw is null) return (false, "读取 MSR 0x610 失败");
        if (((raw.Value >> 63) & 1) != 0) return (false, "功耗墙已被锁定（bit63=1），重启前无法修改");

        ulong value = raw.Value;
        if (pl1 is not null)
        {
            ulong v1 = (ulong)Math.Max(1, Math.Min(0x7FFF, (int)Math.Round(pl1.Value / powerUnit)));
            value = (value & ~0x7FFFUL) | v1;
        }
        if (en1 is not null) value = en1.Value ? value | (1UL << 15) : value & ~(1UL << 15);
        if (tau1 is not null)
        {
            ulong t1 = (ulong)(EncodeTimeWindow(Math.Max(0.0, tau1.Value), timeUnit) & 0x7F);
            value = (value & ~(0x7FUL << 17)) | (t1 << 17);
        }
        if (pl2 is not null)
        {
            ulong v2 = (ulong)Math.Max(1, Math.Min(0x7FFF, (int)Math.Round(pl2.Value / powerUnit)));
            value = (value & ~(0x7FFFUL << 32)) | (v2 << 32);
        }
        if (en2 is not null) value = en2.Value ? value | (1UL << 47) : value & ~(1UL << 47);
        if (tau2 is not null)
        {
            ulong t2 = (ulong)(EncodeTimeWindow(Math.Max(0.0, tau2.Value), timeUnit) & 0x7F);
            value = (value & ~(0x7FUL << 49)) | (t2 << 49);
        }
        if (lockBit) value |= 1UL << 63;
        if (!backend.Write(MsrRegisters.PKG_POWER_LIMIT, value)) return (false, "写入 MSR 0x610 失败");
        return (true, null);
    }

    // ---------------- 倍频 ----------------

    public static int? ReadPerfCtl(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.PERF_CTL);
        return raw is null ? null : (int)((raw.Value >> 8) & 0xFF);
    }

    public static bool SetPerfCtl(MsrBackendBase backend, int ratio)
    {
        var raw = backend.Read(MsrRegisters.PERF_CTL);
        if (raw is null) return false;
        ulong value = (raw.Value & ~0xFF00UL) | (((ulong)(Math.Max(8, Math.Min(85, ratio)) & 0xFF)) << 8);
        return backend.Write(MsrRegisters.PERF_CTL, value);
    }

    private static byte[] RatioBytes(ulong raw)
    {
        var bytes = new byte[8];
        for (int i = 0; i < 8; i++) bytes[i] = (byte)((raw >> (i * 8)) & 0xFF);
        return bytes;
    }

    private static List<int>? ReadRatioTable(MsrBackendBase backend, uint ratioMsr, uint? coresMsr = null, int maxCores = 16)
    {
        var raw = backend.Read(ratioMsr);
        if (raw is null) return null;
        var ratios = RatioBytes(raw.Value).Select(b => (int)b).ToList();
        var coresRaw = coresMsr is not null ? backend.Read(coresMsr.Value) : null;
        if (coresRaw is not null)
        {
            var ends = RatioBytes(coresRaw.Value).Select(b => (int)b).ToList();
            if (ends.Any(e => e != 0))
            {
                var values = new List<int>();
                int prev = 0;
                for (int i = 0; i < 8; i++)
                {
                    int ratio = ratios[i], end = ends[i];
                    if (end <= prev) continue;
                    int count = Math.Min(end - prev, maxCores - values.Count);
                    if (count <= 0) break;
                    for (int k = 0; k < count; k++) values.Add(ratio);
                    prev = end;
                    if (values.Count >= maxCores) break;
                }
                while (values.Count > 0 && values[^1] == 0) values.RemoveAt(values.Count - 1);
                if (values.Count > 0) return values;
            }
        }
        while (ratios.Count > 0 && ratios[^1] == 0) ratios.RemoveAt(ratios.Count - 1);
        return ratios.Count > 0 ? ratios : null;
    }

    private static bool WriteRatioTable(MsrBackendBase backend, uint ratioMsr, uint? coresMsr, IList<int> ratios, int maxGroups = 8)
    {
        var values = ratios.Take(16).Select(r => Math.Max(8, Math.Min(85, r))).ToList();
        if (values.Count == 0) return false;
        var raw = backend.Read(ratioMsr);
        if (raw is null) return false;
        int count = values.Count;
        int[] ratioBytes = new int[8];
        int[] endBytes = new int[8];
        if (count <= maxGroups)
        {
            for (int i = 0; i < count; i++) { ratioBytes[i] = values[i]; endBytes[i] = i + 1; }
        }
        else
        {
            var groups = new List<(int Ratio, int N)>();
            foreach (int ratio in values)
            {
                if (groups.Count > 0 && groups[^1].Ratio == ratio)
                    groups[^1] = (ratio, groups[^1].N + 1);
                else
                    groups.Add((ratio, 1));
            }
            if (groups.Count > maxGroups)
            {
                var merged = groups.Take(maxGroups - 1).ToList();
                merged.Add((groups[maxGroups - 1].Ratio, groups.Skip(maxGroups - 1).Sum(g => g.N)));
                groups = merged;
            }
            for (int i = 0; i < groups.Count && i < 8; i++) ratioBytes[i] = groups[i].Ratio;
            int total = 0;
            for (int i = 0; i < groups.Count && i < 8; i++) { total += groups[i].N; endBytes[i] = total; }
        }
        ulong ratioValue = 0;
        for (int i = 0; i < 8; i++) ratioValue |= ((ulong)(ratioBytes[i] & 0xFF)) << (i * 8);

        var coresRaw = coresMsr is not null ? backend.Read(coresMsr.Value) : null;
        if (coresMsr is not null && coresRaw is not null &&
            (RatioBytes(coresRaw.Value).Any(b => b != 0) || count > maxGroups))
        {
            ulong coresValue = 0;
            for (int i = 0; i < 8; i++) coresValue |= ((ulong)(endBytes[i] & 0xFF)) << (i * 8);
            if (!backend.Write(ratioMsr, ratioValue)) return false;
            return backend.Write(coresMsr.Value, coresValue);
        }
        return backend.Write(ratioMsr, ratioValue);
    }

    public static readonly HashSet<string> GroupRatioArch = new()
    {
        "alderlake", "raptorlake", "meteorlake", "arrowlake", "lunarlake",
    };

    private static List<int>? ReadRatioClassic(MsrBackendBase backend)
    {
        var low = backend.Read(MsrRegisters.TURBO_RATIO);
        if (low is null) return null;
        var values = new List<int>();
        for (int i = 0; i < 4; i++) values.Add((int)((low.Value >> (i * 8)) & 0xFF));
        var high = backend.Read(MsrRegisters.TURBO_RATIO_CORES);
        if (high is not null)
            for (int i = 0; i < 4; i++) values.Add((int)((high.Value >> (i * 8)) & 0xFF));
        values = values.Where(v => v != 0).ToList();
        return values.Count > 0 ? values : null;
    }

    private static bool WriteRatioClassic(MsrBackendBase backend, IList<int> ratios)
    {
        var values = ratios.Take(8).Select(r => Math.Max(8, Math.Min(85, r))).ToList();
        if (values.Count == 0) return false;
        var low = backend.Read(MsrRegisters.TURBO_RATIO);
        if (low is null) return false;
        ulong lowValue = low.Value & ~0xFFFFFFFFUL;
        for (int i = 0; i < Math.Min(4, values.Count); i++) lowValue |= ((ulong)values[i]) << (i * 8);
        if (!backend.Write(MsrRegisters.TURBO_RATIO, lowValue)) return false;
        if (values.Count > 4)
        {
            var high = backend.Read(MsrRegisters.TURBO_RATIO_CORES);
            if (high is null) return false;
            ulong highValue = high.Value & ~0xFFFFFFFFUL;
            for (int i = 0; i < values.Count - 4; i++) highValue |= ((ulong)values[4 + i]) << (i * 8);
            return backend.Write(MsrRegisters.TURBO_RATIO_CORES, highValue);
        }
        return true;
    }

    public static int ReadCoreRatioOcmb(MsrBackendBase backend, int logicalCpu)
    {
        var r10 = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
        var r1c = OcMailboxOnCore(backend, logicalCpu, 0x1C, 0, 0, 0);
        int v10 = r10.Ok && r10.Status == 0 ? (int)(r10.OutData & 0xFF) : 0;
        int v1c = r1c.Ok && r1c.Status == 0 ? (int)(r1c.OutData & 0xFF) : 0;
        int eff = v10 != 0 ? v10 : v1c;
        if (v1c != 0 && v1c < eff) eff = v1c;
        return eff;
    }

    public static (bool Ok, string? Error) WriteCoreRatioOcmb(MsrBackendBase backend, int logicalCpu, int ratio) =>
        WritePcoreRatioOcmb(backend, logicalCpu, ratio);

    // ---------------- OC Mailbox 通用命令 ----------------

    public const byte CmdCapRd = 0x01;
    public const byte CmdVfRd = 0x10;
    public const byte CmdVfWr = 0x11;
    public const byte CmdSvidRd = 0x12;
    public const byte CmdSvidWr = 0x13;
    public const byte CmdRsrRd = 0x18;
    public const byte CmdRsrWr = 0x19;
    public const byte CmdAvxRd = 0x1A;
    public const byte CmdAvxWr = 0x1B;
    public const byte CmdScaleRd = 0x20;
    public const byte CmdScaleWr = 0x21;
    public const byte CmdTvbRd = 0x24;
    public const byte CmdTvbWr = 0x25;

    /// <summary>读-改-写 11 位以内位域，并回读校验（对应 Python _rmw）。</summary>
    public static (bool Ok, string? Error) MailboxRmw(MsrBackendBase backend, byte readCmd, byte writeCmd,
        byte p1, byte p2, int offset, int length, uint value)
    {
        var r = OcMailbox(backend, readCmd, p1, p2, 0);
        if (!r.Ok || r.Status != 0) return (false, $"读取失败 cc={r.Status}");
        uint mask = length >= 32 ? 0xFFFFFFFFu : (((1u << length) - 1) << offset);
        uint nw = (r.OutData & ~mask) | ((value << offset) & mask);
        var w = OcMailbox(backend, writeCmd, p1, p2, nw);
        if (!w.Ok || w.Status != 0) return (false, $"写入失败 cc={w.Status}");
        var b = OcMailbox(backend, readCmd, p1, p2, 0);
        if (!b.Ok || b.Status != 0 || (b.OutData & mask) != (nw & mask)) return (false, "回读校验失败");
        return (true, null);
    }

    /// <summary>读 0x1C bits[15:8] = 出厂 Fused Ratio（Favored Core 星标用）。</summary>
    public static int ReadCoreFusedRatio(MsrBackendBase backend, int logicalCpu)
    {
        var r = OcMailboxOnCore(backend, logicalCpu, 0x1C, 0, 0, 0);
        return r.Ok && r.Status == 0 ? (int)((r.OutData >> 8) & 0xFF) : 0;
    }

    /// <summary>字段183=1 窗口内回写 AVX2 偏移（原厂协议，P/E 核写倍频后必须执行）。</summary>
    public static (bool Ok, string? Error) RewriteAvxWindow(MsrBackendBase backend)
    {
        int? prev = ReadField183(backend);
        if (prev is null) return (false, "字段183读取失败");
        bool opened = prev.Value != 1;
        if (opened && !WriteField183(backend, 1)) return (false, "字段183置位失败");
        try
        {
            var av = OcMailbox(backend, CmdAvxRd, 0, 0, 0);
            if (av.Ok && av.Status == 0) OcMailbox(backend, CmdAvxWr, 0, 0, av.OutData & 0xFFFFFFE0u);
        }
        finally
        {
            if (opened) WriteField183(backend, prev.Value);
        }
        return (true, null);
    }

    /// <summary>P 核写倍频：0x10 读 → 0x1D 写 → 字段183 开窗 → 0x11 写 → 回写 AVX 窗口。</summary>
    public static (bool Ok, string? Error) WritePcoreRatioOcmb(MsrBackendBase backend, int logicalCpu, int ratio)
    {
        ratio = Math.Max(8, Math.Min(85, ratio));
        var r10 = OcMailboxOnCore(backend, logicalCpu, 0x10, 0, 0, 0);
        if (!r10.Ok || r10.Status != 0) return (false, $"0x10 cc={r10.Status}");
        var w1d = OcMailboxOnCore(backend, logicalCpu, 0x1D, 0, 0, (uint)ratio);
        if (!w1d.Ok || w1d.Status != 0) return (false, $"0x1D cc={w1d.Status}");
        int? prev = ReadField183(backend);
        if (prev is null) return (false, "字段183读取失败");
        bool opened = prev.Value != 1;
        if (opened && !WriteField183(backend, 1)) return (false, "字段183置位失败");
        try
        {
            uint newData = (r10.OutData & ~0xFFu) | ((uint)ratio & 0xFF);
            var w11 = OcMailboxOnCore(backend, logicalCpu, 0x11, 0, 0, newData);
            if (!w11.Ok || w11.Status != 0) return (false, $"0x11 cc={w11.Status}");
        }
        finally
        {
            if (opened) WriteField183(backend, prev.Value);
        }
        return RewriteAvxWindow(backend);
    }

    /// <summary>E 核写倍频：先读 0x1C（FavoredCoreRead）再写 0x1D（FavoredCoreWrite）；E 核不使用 0x10/0x11。</summary>
    public static (bool Ok, string? Error) WriteEcoreRatioOcmb(MsrBackendBase backend, int logicalCpu, int ratio)
    {
        ratio = Math.Max(8, Math.Min(85, ratio));
        var r1c = OcMailboxOnCore(backend, logicalCpu, 0x1C, 0, 0, 0);
        if (!r1c.Ok || r1c.Status != 0) return (false, $"0x1C cc={r1c.Status}");
        var w1d = OcMailboxOnCore(backend, logicalCpu, 0x1D, 0, 0, (uint)ratio);
        if (!w1d.Ok || w1d.Status != 0) return (false, $"0x1D cc={w1d.Status}");
        return (true, null);
    }

    public static List<int>? ReadTurboRatios(MsrBackendBase backend, string arch = "")
    {
        if (GroupRatioArch.Contains(arch))
            return ReadRatioTable(backend, MsrRegisters.TURBO_RATIO, MsrRegisters.TURBO_RATIO_CORES, 16);
        return ReadRatioClassic(backend);
    }

    public static bool WriteTurboRatios(MsrBackendBase backend, IList<int> ratios, string arch = "")
    {
        if (GroupRatioArch.Contains(arch))
            return WriteRatioTable(backend, MsrRegisters.TURBO_RATIO, MsrRegisters.TURBO_RATIO_CORES, ratios);
        return WriteRatioClassic(backend, ratios);
    }

    public static (int Min, int Max)? ReadRingRatio(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.RING_RATIO);
        if (raw is null) return null;
        return ((int)((raw.Value >> 8) & 0xFF), (int)(raw.Value & 0xFF));
    }

    public static int? ReadUncoreRatio(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.UNCORE_PERF_STATUS);
        if (raw is null) return null;
        int current = (int)(raw.Value & 0x7F);
        return current is >= 1 and <= 85 ? current : null;
    }

    public static bool WriteRingMax(MsrBackendBase backend, int maximum)
    {
        var raw = backend.Read(MsrRegisters.RING_RATIO);
        if (raw is null) return false;
        maximum = Math.Max(8, Math.Min(85, maximum));
        ulong value = (raw.Value & ~0xFFUL) | (ulong)maximum;
        return backend.Write(MsrRegisters.RING_RATIO, value);
    }

    public static bool WriteRingRatio(MsrBackendBase backend, int minimum, int maximum)
    {
        var raw = backend.Read(MsrRegisters.RING_RATIO);
        if (raw is null) return false;
        minimum = Math.Max(8, Math.Min(85, minimum));
        maximum = Math.Max(8, Math.Min(85, maximum));
        if (minimum > maximum) minimum = maximum;
        ulong value = (raw.Value & ~0xFFFFUL) | ((ulong)minimum << 8) | (ulong)maximum;
        return backend.Write(MsrRegisters.RING_RATIO, value);
    }

    // ---------------- HWP / Speed Shift ----------------

    public static HwpRequest? ReadHwp(MsrBackendBase backend)
    {
        var enable = backend.Read(MsrRegisters.HWP_ENABLE);
        var raw = backend.Read(MsrRegisters.HWP_REQUEST);
        if (raw is null) return null;
        return new HwpRequest(
            (byte)(raw.Value & 0xFF),
            (byte)((raw.Value >> 8) & 0xFF),
            (byte)((raw.Value >> 16) & 0xFF),
            (byte)((raw.Value >> 24) & 0xFF),
            enable is not null && (enable.Value & 1) != 0);
    }

    public static List<int> WriteHwpRequest(MsrBackendBase backend, int? epp = null, int? hmin = null,
        int? hmax = null, int? desired = null, int cpuCount = 0, IEnumerable<int>? indices = null)
    {
        var cores = indices?.ToList() ?? Enumerable.Range(0, Math.Max(1, cpuCount)).ToList();
        var failed = new List<int>();
        foreach (int cpu in cores)
        {
            var old = MsrBackendBase.PinCpu(cpu);
            try
            {
                var raw = backend.Read(MsrRegisters.HWP_REQUEST);
                if (raw is null) { failed.Add(cpu); continue; }
                ulong value = raw.Value;
                if (epp is not null) value = (value & ~(0xFFUL << 24)) | ((ulong)Math.Max(0, Math.Min(255, epp.Value)) << 24);
                if (desired is not null) value = (value & ~(0xFFUL << 16)) | ((ulong)Math.Max(0, Math.Min(255, desired.Value)) << 16);
                if (hmax is not null) value = (value & ~(0xFFUL << 8)) | ((ulong)Math.Max(0, Math.Min(255, hmax.Value)) << 8);
                if (hmin is not null) value = (value & ~0xFFUL) | (ulong)Math.Max(0, Math.Min(255, hmin.Value));
                if (!backend.Write(MsrRegisters.HWP_REQUEST, value)) failed.Add(cpu);
            }
            finally { MsrBackendBase.RestoreAffinity(old); }
        }
        return failed;
    }

    public static HwpRequest? ReadHwpAt(MsrBackendBase backend, int cpu)
    {
        var old = MsrBackendBase.PinCpu(cpu);
        ulong? raw;
        try { raw = backend.Read(MsrRegisters.HWP_REQUEST); }
        finally { MsrBackendBase.RestoreAffinity(old); }
        if (raw is null) return null;
        return new HwpRequest((byte)(raw.Value & 0xFF), (byte)((raw.Value >> 8) & 0xFF),
            (byte)((raw.Value >> 16) & 0xFF), (byte)((raw.Value >> 24) & 0xFF), false);
    }

    public static HwpCapability? ReadHwpCapability(MsrBackendBase backend, int cpu = 0)
    {
        var old = MsrBackendBase.PinCpu(cpu);
        ulong? raw;
        try { raw = backend.Read(MsrRegisters.HWP_CAPABILITY); }
        finally { MsrBackendBase.RestoreAffinity(old); }
        if (raw is null) return null;
        return new HwpCapability((byte)(raw.Value & 0xFF), (byte)((raw.Value >> 8) & 0xFF),
            (byte)((raw.Value >> 16) & 0xFF), (byte)((raw.Value >> 24) & 0xFF));
    }

    public static HwpRequest? ReadHwpPkgRequest(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.HWP_REQUEST_PKG);
        if (raw is null) return null;
        return new HwpRequest((byte)(raw.Value & 0xFF), (byte)((raw.Value >> 8) & 0xFF),
            (byte)((raw.Value >> 16) & 0xFF), (byte)((raw.Value >> 24) & 0xFF), false);
    }

    public static bool WriteHwpPkgRequest(MsrBackendBase backend, int? hmin = null, int? hmax = null,
        int? desired = null, int? epp = null)
    {
        var raw = backend.Read(MsrRegisters.HWP_REQUEST_PKG);
        if (raw is null) return false;
        ulong value = raw.Value;
        if (epp is not null) value = (value & ~(0xFFUL << 24)) | ((ulong)Math.Max(0, Math.Min(255, epp.Value)) << 24);
        if (desired is not null) value = (value & ~(0xFFUL << 16)) | ((ulong)Math.Max(0, Math.Min(255, desired.Value)) << 16);
        if (hmax is not null) value = (value & ~(0xFFUL << 8)) | ((ulong)Math.Max(0, Math.Min(255, hmax.Value)) << 8);
        if (hmin is not null) value = (value & ~0xFFUL) | (ulong)Math.Max(0, Math.Min(255, hmin.Value));
        return backend.Write(MsrRegisters.HWP_REQUEST_PKG, value);
    }

    public static (List<int> Failed, bool WroteAny) WriteHwpLock(MsrBackendBase backend, int pValue, int eValue,
        IEnumerable<int> pIndices, IEnumerable<int> eIndices, int? epp = null)
    {
        var failed = new List<int>();
        bool wrote = false;
        foreach (var (indices, value) in new[] { (pIndices, pValue), (eIndices, eValue) })
        {
            if (value == 0 || !indices.Any()) continue;
            wrote = true;
            failed.AddRange(WriteHwpRequest(backend, epp: epp, hmin: value, hmax: value, desired: value, indices: indices));
        }
        return (failed, wrote);
    }

    /// <summary>解除 HWP 定频：清除 P/E 各核 Min/Max/Desired，并同步包级请求；不修改 EPP。</summary>
    public static List<int> ReleaseHwpLock(MsrBackendBase backend, IEnumerable<int> pIndices, IEnumerable<int> eIndices, int cpuCount)
    {
        var indices = pIndices.Concat(eIndices).Distinct().ToList();
        var failed = WriteHwpRequest(backend, hmin: 0, hmax: 0, desired: 0, indices: indices);
        if (!WriteHwpPkgRequest(backend, hmin: 0, hmax: 0, desired: 0)) failed.Add(-1);
        return failed;
    }

    public static bool WriteEpp(MsrBackendBase backend, int epp, int cpuCount) =>
        WriteHwpRequest(backend, epp: epp, cpuCount: cpuCount).Count == 0;

    public static bool SetHwpEnabled(MsrBackendBase backend, bool enabled)
    {
        var raw = backend.Read(MsrRegisters.HWP_ENABLE);
        if (raw is null) return false;
        ulong value = enabled ? raw.Value | 1UL : raw.Value & ~1UL;
        return backend.Write(MsrRegisters.HWP_ENABLE, value);
    }

    // ---------------- 开关 ----------------

    public static bool? GetBit(MsrBackendBase backend, uint msr, int bit)
    {
        var raw = backend.Read(msr);
        return raw is null ? null : ((raw.Value >> bit) & 1) != 0;
    }

    public static bool SetBit(MsrBackendBase backend, uint msr, int bit, bool value)
    {
        var raw = backend.Read(msr);
        if (raw is null) return false;
        ulong n = value ? raw.Value | (1UL << bit) : raw.Value & ~(1UL << bit);
        return backend.Write(msr, n);
    }

    public static bool? ReadTurboDisabled(MsrBackendBase b) => GetBit(b, MsrRegisters.MISC_ENABLE, 38);
    public static bool SetTurboDisabled(MsrBackendBase b, bool v) => SetBit(b, MsrRegisters.MISC_ENABLE, 38, v);
    public static bool? ReadBdProchot(MsrBackendBase b) => GetBit(b, MsrRegisters.POWER_CTL, 0);
    public static bool SetBdProchot(MsrBackendBase b, bool v) => SetBit(b, MsrRegisters.POWER_CTL, 0, v);
    public static bool? ReadC1e(MsrBackendBase b) => GetBit(b, MsrRegisters.POWER_CTL, 1);
    public static bool SetC1e(MsrBackendBase b, bool v) => SetBit(b, MsrRegisters.POWER_CTL, 1, v);
    public static bool? ReadSpeedStep(MsrBackendBase b) => GetBit(b, MsrRegisters.MISC_ENABLE, 16);
    public static bool SetSpeedStep(MsrBackendBase b, bool v) => SetBit(b, MsrRegisters.MISC_ENABLE, 16, v);

    public static int? ReadCstateLimit(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.PKG_CST_CONFIG);
        return raw is null ? null : (int)(raw.Value & 0xF);
    }

    public static bool SetCstateLimit(MsrBackendBase backend, int limit)
    {
        var raw = backend.Read(MsrRegisters.PKG_CST_CONFIG);
        if (raw is null) return false;
        ulong value = (raw.Value & ~0xFUL) | (ulong)Math.Max(0, Math.Min(8, limit));
        return backend.Write(MsrRegisters.PKG_CST_CONFIG, value);
    }

    public static (bool Enabled, int Duty)? ReadClockMod(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.CLOCK_MOD);
        if (raw is null) return null;
        return (((raw.Value >> 4) & 1) != 0, (int)(raw.Value & 0xF));
    }

    public static bool SetClockMod(MsrBackendBase backend, bool enabled, int duty)
    {
        var raw = backend.Read(MsrRegisters.CLOCK_MOD);
        if (raw is null) return false;
        ulong value = (raw.Value & ~0x1FUL) | (ulong)Math.Max(0, Math.Min(15, duty));
        if (enabled) value |= 1UL << 4;
        return backend.Write(MsrRegisters.CLOCK_MOD, value);
    }

    public static int? ReadEpb(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.ENERGY_PERF_BIAS);
        return raw is null ? null : (int)(raw.Value & 0xF);
    }

    public static bool SetEpb(MsrBackendBase backend, int epb)
    {
        var raw = backend.Read(MsrRegisters.ENERGY_PERF_BIAS);
        if (raw is null) return false;
        ulong value = (raw.Value & ~0xFUL) | (ulong)Math.Max(0, Math.Min(15, epb));
        return backend.Write(MsrRegisters.ENERGY_PERF_BIAS, value);
    }

    // ---------------- 硬件常量缓存 ----------------

    private static MsrBackendBase? _tempCacheBackend;
    private static ulong? _tempCacheRaw;

    private static void InvalidateTempCache() { _tempCacheBackend = null; _tempCacheRaw = null; }

    private static ulong? CachedTempRaw(MsrBackendBase backend)
    {
        if (ReferenceEquals(_tempCacheBackend, backend)) return _tempCacheRaw;
        _tempCacheRaw = backend.Read(MsrRegisters.TEMP_TARGET);
        _tempCacheBackend = backend;
        return _tempCacheRaw;
    }

    public static int? ReadProchotOffset(MsrBackendBase backend)
    {
        var raw = CachedTempRaw(backend);
        return raw is null ? null : (int)((raw.Value >> 24) & 0x3F);
    }

    public static bool SetProchotOffset(MsrBackendBase backend, int offset)
    {
        var raw = backend.Read(MsrRegisters.TEMP_TARGET);
        if (raw is null) return false;
        ulong value = (raw.Value & ~(0x3FUL << 24)) | ((ulong)Math.Max(0, Math.Min(63, offset)) << 24);
        bool ok = backend.Write(MsrRegisters.TEMP_TARGET, value);
        if (ok) InvalidateTempCache();
        return ok;
    }

    public static int ReadTjmax(MsrBackendBase backend)
    {
        var raw = CachedTempRaw(backend);
        if (raw is null) return 100;
        int value = (int)((raw.Value >> 16) & 0xFF);
        return value is > 0 and < 120 ? value : 100;
    }

    public static double DecodeVoltage(ulong? raw) => raw is null ? 0.0 : ((raw.Value >> 32) & 0xFFFF) / 8192.0;

    public static double ReadVoltage(MsrBackendBase backend) => DecodeVoltage(backend.Read(MsrRegisters.PERF_STATUS));

    // ---------------- V/F Point ----------------

    public static List<VfPoint> ReadVfPoints(MsrBackendBase backend, int domain)
    {
        var points = new List<VfPoint>();
        for (int index = 0; index < 12; index++)
        {
            var r = OcMailbox(backend, 0x10, (byte)domain, (byte)(index + 1), 0);
            if (!r.Ok || r.Status != 0) break;
            points.Add(new VfPoint(index, (int)(r.OutData & 0xFF), DecodeOffsetMv(r.OutData)));
        }
        return points;
    }

    public static int? WriteVfPoint(MsrBackendBase backend, int domain, int index, int millivolts)
    {
        uint enc = EncodeOffset(millivolts) & 0x7FF;
        Thread.Sleep(2);
        var r = OcMailbox(backend, 0x11, (byte)domain, (byte)(index + 1), enc << 21);
        if (!r.Ok || r.Status != 0) return null;
        int? actual = null;
        for (int i = 0; i < 4; i++)
        {
            Thread.Sleep(3);
            foreach (var p in ReadVfPoints(backend, domain))
                if (p.Index == index) actual = p.OffsetMv;
            if (actual is not null && Math.Abs(actual.Value - millivolts) <= 1) break;
        }
        return actual;
    }

    // ---------------- IccMax ----------------

    public static readonly (string Key, string Label, int Domain)[] IccFields =
    {
        ("core", "核心电流", 0), ("gt", "核显电流", 1), ("cache", "P 缓存电流", 2),
        ("unslice", "iGPU Unslice(非片)", 3), ("sa", "SA 电流", 4), ("ecache", "E 缓存电流", 5),
    };

    public static readonly string[] IccDomainNames = { "核心", "核显", "P缓存", "Unslice", "SA", "E缓存" };

    public static uint? ReadVrTopology(MsrBackendBase backend)
    {
        var r = OcMailbox(backend, 0x04, 0, 0, 0);
        return r.Ok && r.Status == 0 ? r.OutData : null;
    }

    public static (int Raw, bool Unlocked, int Domain)? ReadIccMaxRaw(MsrBackendBase backend, int domain)
    {
        byte did = (byte)(domain & 0xFF);
        var r = OcMailbox(backend, 0x16, did, 0, 0);
        if (!r.Ok || r.Status != 0) return null;
        return ((int)(r.OutData & 0x7FF), (r.OutData & 0x80000000) != 0, did);
    }

    public static double? ReadIccMax(MsrBackendBase backend, int domain)
    {
        var r = ReadIccMaxRaw(backend, domain);
        return r is null ? null : r.Value.Raw * 0.25;
    }

    public static (bool Ok, string? Error) WriteIccMax(MsrBackendBase backend, int domain, double amps)
    {
        byte did = (byte)(domain & 0xFF);
        int raw = Math.Max(4, Math.Min(0x7FF, (int)Math.Round(amps / 0.25)));
        uint data = (uint)raw | (raw == 0x7FF ? 0x80000000u : 0u);
        var r = OcMailbox(backend, 0x17, did, 0, data);
        if (!r.Ok || r.Status != 0)
            return (false, $"写入失败(domain={(domain >= 0 && domain < IccDomainNames.Length ? IccDomainNames[domain] : did.ToString())}, status={r.Status})");
        return (true, null);
    }

    // ---------------- PL4 ----------------

    public static Pl4Info ReadPl4(MsrBackendBase backend)
    {
        var value = backend.Read(MsrRegisters.PL4_CONTROL);
        if (value is null) return new Pl4Info(0, false, false);
        return new Pl4Info((value.Value & 0x1FFF) / 8.0, ((value.Value >> 31) & 1) != 0, true);
    }

    public static (bool Ok, string? Error) WritePl4(MsrBackendBase backend, double watts)
    {
        var value = backend.Read(MsrRegisters.PL4_CONTROL);
        if (value is null) return (false, "读取 MSR 0x601 失败");
        if (((value.Value >> 31) & 1) != 0) return (false, "PL4 已被锁定（bit31）");
        ulong raw = (ulong)Math.Max(0, Math.Min(0x1FFF, (int)Math.Round(watts * 8)));
        ulong n = (value.Value & ~0x1FFFUL) | raw;
        if (!backend.Write(MsrRegisters.PL4_CONTROL, n)) return (false, "写入 PL4 失败");
        return (true, null);
    }

    // ---------------- E 核倍频 ----------------

    public static (int Ratio, int? Cores)? ReadEcoreRatio(MsrBackendBase backend)
    {
        var raw = backend.Read(MsrRegisters.ECORE_RATIO);
        if (raw is null) return null;
        int? cores = null;
        var coresRaw = backend.Read(MsrRegisters.ECORE_RATIO_CORES);
        if (coresRaw is not null) cores = (int)(coresRaw.Value & 0xFF);
        return ((int)(raw.Value & 0xFF), cores);
    }

    public static bool WriteEcoreRatio(MsrBackendBase backend, int ratio, int cores)
    {
        ratio = Math.Max(8, Math.Min(85, ratio));
        var coresRaw = backend.Read(MsrRegisters.ECORE_RATIO_CORES);
        if (coresRaw is null)
        {
            if (backend.Read(MsrRegisters.ECORE_RATIO) is null) return false;
            return backend.Write(MsrRegisters.ECORE_RATIO, (ulong)ratio);
        }
        if (!backend.Write(MsrRegisters.ECORE_RATIO, (ulong)ratio)) return false;
        return backend.Write(MsrRegisters.ECORE_RATIO_CORES, (ulong)Math.Max(1, Math.Min(0xFF, cores)));
    }

    public static List<int>? ReadEcoreRatios(MsrBackendBase backend, int maxCores = 16) =>
        ReadRatioTable(backend, MsrRegisters.ECORE_RATIO, MsrRegisters.ECORE_RATIO_CORES, Math.Max(1, maxCores));

    public static bool WriteEcoreRatios(MsrBackendBase backend, IList<int> ratios) =>
        WriteRatioTable(backend, MsrRegisters.ECORE_RATIO, MsrRegisters.ECORE_RATIO_CORES, ratios);

    // ---------------- 微码 / TjMax / Ring Down Bin ----------------

    private static MsrBackendBase? _microcodeBackend;
    private static uint? _microcodeValue;

    public static uint? ReadMicrocode(MsrBackendBase backend)
    {
        if (ReferenceEquals(_microcodeBackend, backend)) return _microcodeValue;
        var value = backend.Read(0x8B);
        uint? result = null;
        if (value is not null && value.Value != 0) result = (uint)((value.Value >> 32) & 0xFFFFFFFF);
        if (result is null && value == 0)
        {
            backend.Write(0x8B, 0);
            Thread.Sleep(1);
            value = backend.Read(0x8B);
            if (value is not null && value.Value != 0) result = (uint)((value.Value >> 32) & 0xFFFFFFFF);
        }
        result ??= MicrocodeFromRegistry();
        _microcodeBackend = backend;
        _microcodeValue = result;
        return result;
    }

    private static uint MicrocodeFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("Update Revision") is byte[] raw && raw.Length >= 4)
                return BitConverter.ToUInt32(raw, 0);
        }
        catch { }
        return 0;
    }

    public static bool? ReadRingDownBin(MsrBackendBase backend)
    {
        var value = backend.Read(MsrRegisters.RING_RATIO);
        return value is null ? null : ((value.Value >> 63) & 1) != 0;
    }

    public static bool SetRingDownBin(MsrBackendBase backend, bool enabled)
    {
        var value = backend.Read(MsrRegisters.RING_RATIO);
        if (value is null) return false;
        ulong n = enabled ? value.Value | (1UL << 63) : value.Value & ~(1UL << 63);
        return backend.Write(MsrRegisters.RING_RATIO, n);
    }

    public static (bool Writable, bool Current) ProbeRingDownBinWritable(MsrBackendBase backend)
    {
        var value = backend.Read(MsrRegisters.RING_RATIO);
        if (value is null) return (false, false);
        bool cur = ((value.Value >> 63) & 1) != 0;
        ulong n = cur ? value.Value & ~(1UL << 63) : value.Value | (1UL << 63);
        if (!backend.Write(MsrRegisters.RING_RATIO, n)) return (false, cur);
        Thread.Sleep(2);
        var after = backend.Read(MsrRegisters.RING_RATIO);
        bool ok = after is not null && (((after.Value >> 63) & 1) != 0) == !cur;
        backend.Write(MsrRegisters.RING_RATIO, value.Value);
        Thread.Sleep(2);
        return (ok, cur);
    }

    public static (bool Ok, int Actual) SetTjmax(MsrBackendBase backend, int tjmax)
    {
        var value = backend.Read(MsrRegisters.TEMP_TARGET);
        if (value is null) return (false, 0);
        int target = Math.Max(50, Math.Min(110, tjmax));
        ulong n = (value.Value & ~(0xFFUL << 16)) | ((ulong)target << 16);
        if (!backend.Write(MsrRegisters.TEMP_TARGET, n)) return (false, 0);
        InvalidateTempCache();
        Thread.Sleep(2);
        var after = backend.Read(MsrRegisters.TEMP_TARGET);
        int actual = after is null ? 0 : (int)((after.Value >> 16) & 0xFF);
        return (actual == target, actual);
    }

    public static (bool Writable, int Tjmax) ProbeTjmaxWritable(MsrBackendBase backend)
    {
        int tjmax = ReadTjmax(backend);
        var value = backend.Read(MsrRegisters.TEMP_TARGET);
        if (value is null || ((value.Value >> 31) & 1) != 0) return (false, tjmax);
        int test = tjmax > 60 ? tjmax - 1 : tjmax + 1;
        ulong n = (value.Value & ~(0xFFUL << 16)) | ((ulong)test << 16);
        if (!backend.Write(MsrRegisters.TEMP_TARGET, n)) return (false, tjmax);
        Thread.Sleep(2);
        var after = backend.Read(MsrRegisters.TEMP_TARGET);
        bool ok = after is not null && ((after.Value >> 16) & 0xFF) == (ulong)test;
        backend.Write(MsrRegisters.TEMP_TARGET, value.Value);
        InvalidateTempCache();
        Thread.Sleep(2);
        return (ok, tjmax);
    }

    public static (ulong Raw, string Source)? ReadGpuLimitReasons(MsrBackendBase backend, int generation, string arch)
    {
        string key = LimitReasons.ArchKey(generation, arch);
        if (key == "amd" || new[] { "nehalem", "sandybridge", "ivybridge" }.Contains(key)) return null;
        var raw = backend.Read(MsrRegisters.GFX_LIMIT_REASONS);
        if (raw is null || raw.Value == 0xFFFFFFFF || (raw.Value >> 32) != 0) return null;
        return (raw.Value, "MSR 0x6B0");
    }
}