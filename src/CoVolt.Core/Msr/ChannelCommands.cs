using CoVolt.Core;

namespace CoVolt.Core.Msr;

/// <summary>
/// 按当前数据通道选择具体指令路径的统一入口：
/// WinRing0 / PawnIO 走本机 MSR（0x1AD/0x1AE/0x650/0x651/0x620/0x610/0x601 与 0x150 FIVR 邮箱）；
/// iocbios2 走 iocbios2 IOCTL OC Mailbox（0x10/0x11、0x1C/0x1D、0x16/0x17）加必要的 MSR；
/// IPF 走 Platform.SOC.* 节点与 MailboxAction（实验性功能）。
/// </summary>
public static class ChannelCommands
{
    // ---------------- 通道命令说明（界面提示用） ----------------

    public static string DescribeRatios(MsrBackendBase? backend) => backend?.Kind switch
    {
        ChannelKind.WinRing0 => "命令路径：MSR 0x1AD/0x1AE（P 活跃核档位）、0x650/0x651（E 核）、0x620（Ring）",
        ChannelKind.PawnIO => "命令路径：PawnIO MSR 0x1AD/0x1AE（P 活跃核档位）、0x650/0x651（E 核）、0x620（Ring）",
        ChannelKind.Iocbios2 => "命令路径：MSR 0x1AD/0x1AE（P 活跃核档位）、0x650/0x651（E 核活跃核档位）、0x620（Ring）；Active-Core Tuning 与 Python 版一致，不走逐核 OC Mailbox",
        ChannelKind.Ipf => "命令路径：IPF 节点 TurboRatio / EfficientCoreTurboRatio / UncoreMaxRatio / UncoreMinRatio（实验性功能，单值上限，Ring Down Bin 未开放）",
        _ => "",
    };

    public static string DescribePower(MsrBackendBase? backend) => backend?.Kind switch
    {
        ChannelKind.WinRing0 => "命令路径：MSR 0x610（PL1/PL2/Tau）、0x601（PL4）、0x150 FIVR 邮箱（IccMax 0x16/0x17）",
        ChannelKind.PawnIO => "命令路径：PawnIO MSR 0x610（PL1/PL2/Tau）、0x601（PL4）、0x150 FIVR 邮箱（IccMax 0x16/0x17）",
        ChannelKind.Iocbios2 => "命令路径：MSR 0x610（PL1/PL2/Tau）、0x601（PL4）；IccMax 走 OC Mailbox 0x16/0x17",
        ChannelKind.Ipf => "命令路径：IPF Platform.SOC.Power.* 节点（PL1/PL2/Enable/TimeWindow）；IccMax 走 IPF MailboxAction 0x16/0x17（仅 Core/GT，实验性功能，PL4 未开放）",
        _ => "",
    };

    public static string DescribeVoltage(MsrBackendBase? backend) => backend?.Kind switch
    {
        ChannelKind.WinRing0 => "命令路径：MSR 0x150 FIVR 邮箱（0x10 读 / 0x11 写，逐核用线程亲和）",
        ChannelKind.PawnIO => "命令路径：PawnIO MSR 0x150 FIVR 邮箱（0x10 读 / 0x11 写，逐核用线程亲和）",
        ChannelKind.Iocbios2 => "命令路径：OC Mailbox 0x10/0x11（iocbios2 IOCTL，逐核带核心掩码）",
        ChannelKind.Ipf => "命令路径：IPF MailboxAction 0x10/0x11（实验性功能）",
        _ => "",
    };

    public static string DescribeVf(MsrBackendBase? backend) => backend?.Kind switch
    {
        ChannelKind.WinRing0 => "命令路径：MSR 0x150 FIVR 邮箱 0x10/0x11（p1=域，p2=档位）",
        ChannelKind.PawnIO => "命令路径：PawnIO MSR 0x150 FIVR 邮箱 0x10/0x11（p1=域，p2=档位）",
        ChannelKind.Iocbios2 => "命令路径：OC Mailbox 0x10/0x11（iocbios2 IOCTL，p1=域，p2=档位）",
        ChannelKind.Ipf => "命令路径：IPF MailboxAction 0x10/0x11（p1=域，p2=档位，实验性功能）",
        _ => "",
    };

    // ---------------- 底层邮箱命令（按通道分流） ----------------

    /// <summary>按通道执行 OC Mailbox 0x10/0x11 一类命令：MSR 通道用 0x150 FIVR 邮箱，iocbios2/IPF 用各自 Mailbox 通道。</summary>
    private static (bool Ok, uint OutData, byte Status) Raw(MsrBackendBase backend, byte cmd,
        byte p1 = 0, byte p2 = 0, uint data = 0)
    {
        switch (backend.Kind)
        {
            case ChannelKind.WinRing0:
            case ChannelKind.PawnIO:
                return MsrAccess.OcMailbox(backend, cmd, p1, p2, data); // 直接 MSR 0x150
            case ChannelKind.Iocbios2:
                {
                    // iocbios2 IOCTL：互斥 + 等 ready + 写 0x150 + 等完成并读响应
                    var r = backend.MailboxCommand(cmd, p1, p2, data);
                    if (r.Ok && r.Status == 0 && r.OutData == 0 && cmd != 0x11 && cmd != 0x1D)
                    {
                        var again = backend.MailboxCommand(cmd, p1, p2, data);
                        if (again.Ok) return again;
                    }
                    return r;
                }
            case ChannelKind.Ipf:
                // IPF：Platform.SOC.Overclocking 的 MailboxAction
                return backend.MailboxCommand(cmd, p1, p2, data);
            default:
                return (false, 0, 0xFF);
        }
    }

    // ---------------- 电压偏移 ----------------

    public static uint? ReadFivrData(MsrBackendBase backend, int plane)
    {
        var r = Raw(backend, 0x10, (byte)plane, 0, 0);
        return r.Ok && r.Status == 0 ? r.OutData : null;
    }

    public static int? ReadVoltageOffset(MsrBackendBase backend, int plane)
    {
        var data = ReadFivrData(backend, plane);
        return data is null ? null : MsrAccess.DecodeOffsetMv(data.Value);
    }

    public static FivrDomainInfo? ReadFivrInfo(MsrBackendBase backend, int domain)
    {
        var data = ReadFivrData(backend, domain);
        if (data is null) return null;
        return new FivrDomainInfo(domain, (int)(data.Value & 0xFF), (int)((data.Value >> 20) & 3),
            MsrAccess.DecodeOffsetMv(data.Value), true);
    }

    public static int? WriteVoltageOffset(MsrBackendBase backend, int plane, int millivolts)
    {
        var cur = ReadFivrData(backend, plane);
        if (cur is null) return null;
        // 0xFFE00000 为常见 BIOS 默认 -1mV；仅 -1 视为同档跳过，
        // 0 mV 必须真正走 0x11 写入并回读校验，否则用户无法把电压域归零。
        if (cur.Value == 0xFFE00000 && millivolts == -1) return -1;
        uint newData = (cur.Value & ~(0x7FFu << 21)) | ((MsrAccess.EncodeOffset(millivolts) & 0x7FF) << 21);
        Thread.Sleep(2);
        var w = Raw(backend, 0x11, (byte)plane, 0, newData);
        if (!w.Ok || w.Status != 0) return null;
        int? got = null;
        for (int i = 0; i < 4; i++)
        {
            Thread.Sleep(3);
            got = ReadVoltageOffset(backend, plane);
            if (got is not null && Math.Abs(got.Value - millivolts) <= 1) break;
        }
        return got;
    }

    // ---------------- V/F 曲线 ----------------

    public static List<VfPoint> ReadVfPoints(MsrBackendBase backend, int domain)
    {
        var points = new List<VfPoint>();
        for (int index = 0; index < 12; index++)
        {
            var r = Raw(backend, 0x10, (byte)domain, (byte)(index + 1), 0);
            if (!r.Ok || r.Status != 0) break;
            points.Add(new VfPoint(index, (int)(r.OutData & 0xFF), MsrAccess.DecodeOffsetMv(r.OutData)));
        }
        return points;
    }

    public static int? WriteVfPoint(MsrBackendBase backend, int domain, int index, int millivolts)
    {
        uint enc = MsrAccess.EncodeOffset(millivolts) & 0x7FF;
        Thread.Sleep(2);
        var r = Raw(backend, 0x11, (byte)domain, (byte)(index + 1), enc << 21);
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

    // ---------------- 功耗 / IccMax / PL4 ----------------

    public static (bool Ok, string? Error) WritePl4(MsrBackendBase backend, double watts)
    {
        if (backend.Kind == ChannelKind.Ipf)
            return (false, "IPF 通道未开放 PL4 节点（实验性功能）");
        return MsrAccess.WritePl4(backend, watts);
    }

    public static (int Raw, bool Unlocked, int Domain)? ReadIccMaxRaw(MsrBackendBase backend, int domain)
    {
        byte did = (byte)(domain & 0xFF);
        var r = Raw(backend, 0x16, did, 0, 0);
        if (!r.Ok || r.Status != 0) return null;
        return ((int)(r.OutData & 0x7FF), (r.OutData & 0x80000000) != 0, did);
    }

    public static (bool Ok, string? Error) WriteIccMax(MsrBackendBase backend, int domain, double amps)
    {
        byte did = (byte)(domain & 0xFF);
        int raw = Math.Max(4, Math.Min(0x7FF, (int)Math.Round(amps / 0.25)));
        uint data = (uint)raw | (raw == 0x7FF ? 0x80000000u : 0u);
        var r = Raw(backend, 0x17, did, 0, data);
        if (!r.Ok || r.Status != 0)
        {
            string name = domain >= 0 && domain < MsrAccess.IccDomainNames.Length ? MsrAccess.IccDomainNames[domain] : did.ToString();
            return (false, $"写入失败(domain={name}, status={r.Status})");
        }
        return (true, null);
    }

    // ---------------- 倍频与 Ring（按通道走不同命令） ----------------

    public static List<int>? ReadPcoreRatios(MsrBackendBase backend, string arch, IReadOnlyList<int> pCores, int count)
    {
        count = Math.Max(1, count);
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                // 与 Python 版一致：活跃核数倍频（Active-Core Tuning）所有通道统一读原始 MSR 0x1AD/0x1AE，
                // 不走逐物理核 OC Mailbox（那是分核睿频 Per-Core Tuning，语义不同）。
                return MsrAccess.ReadTurboRatios(backend, arch);
            case ChannelKind.Ipf:
                {
                    // IPF：Platform.SOC.Overclocking.Performance.TurboRatio 节点
                    if (backend is IpfBackend ipf && ipf.TryReadPerformanceNumber("TurboRatio", out double v) && v > 0)
                    {
                        int ratio = Math.Clamp((int)Math.Round(v), 8, 85);
                        return Enumerable.Repeat(ratio, count).ToList();
                    }
                    return null;
                }
            default:
                // WinRing0 / PawnIO：MSR 0x1AD/0x1AE 活跃核档位
                return MsrAccess.ReadTurboRatios(backend, arch);
        }
    }

    public static (bool Ok, string? Error) WritePcoreRatios(MsrBackendBase backend, string arch,
        IReadOnlyList<int> ratios, IReadOnlyList<int> pCores)
    {
        if (ratios.Count == 0) return (true, null);
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                // 与 Python 版一致：所有通道统一写 MSR 0x1AD/0x1AE（Active-Core Tuning），
                // 不用逐核 OC Mailbox 0x1D/0x10/0x11（Per-Core Tuning）。
                return MsrAccess.WriteTurboRatios(backend, ratios.ToList(), arch)
                    ? (true, null) : (false, "MSR 0x1AD/0x1AE 写入失败");
            case ChannelKind.Ipf:
                {
                    // IPF：写入 TurboRatio 节点（单值上限）
                    if (backend is IpfBackend ipf)
                    {
                        int ratio = Math.Clamp(ratios.Max(), 8, 85);
                        return ipf.TryWritePerformanceInt("TurboRatio", ratio)
                            ? (true, null) : (false, "IPF TurboRatio 节点写入失败");
                    }
                    return (false, "IPF 节点不可用");
                }
            default:
                // WinRing0 / PawnIO：MSR 0x1AD/0x1AE
                return MsrAccess.WriteTurboRatios(backend, ratios.ToList(), arch)
                    ? (true, null) : (false, "MSR 0x1AD/0x1AE 写入失败");
        }
    }

    public static List<int>? ReadEcoreRatios(MsrBackendBase backend, IReadOnlyList<int> eCores, int count)
    {
        count = Math.Max(1, count);
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                // 与 Python 版一致：E 核活跃核数倍频所有通道统一读 MSR 0x650/0x651，
                // 不走逐物理核 OC Mailbox 0x1C（Per-Core Tuning）。
                return MsrAccess.ReadEcoreRatios(backend);
            case ChannelKind.Ipf:
                {
                    if (backend is IpfBackend ipf && ipf.TryReadPerformanceNumber("EfficientCoreTurboRatio", out double v) && v > 0)
                    {
                        int ratio = Math.Clamp((int)Math.Round(v), 8, 85);
                        return Enumerable.Repeat(ratio, count).ToList();
                    }
                    return null;
                }
            default:
                // WinRing0 / PawnIO：MSR 0x650/0x651（E 核倍频表）
                return MsrAccess.ReadEcoreRatios(backend);
        }
    }

    public static (bool Ok, string? Error) WriteEcoreRatios(MsrBackendBase backend,
        IReadOnlyList<int> ratios, IReadOnlyList<int> eCores)
    {
        if (ratios.Count == 0) return (true, null);
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                // 与 Python 版一致：所有通道统一写 MSR 0x650/0x651（Efficient Active-Core Tuning），
                // 不用逐核 OC Mailbox 0x1C/0x1D。
                return MsrAccess.WriteEcoreRatios(backend, ratios.ToList())
                    ? (true, null) : (false, "MSR 0x650/0x651 写入失败");
            case ChannelKind.Ipf:
                {
                    if (backend is IpfBackend ipf)
                    {
                        int ratio = Math.Clamp(ratios.Max(), 8, 85);
                        return ipf.TryWritePerformanceInt("EfficientCoreTurboRatio", ratio)
                            ? (true, null) : (false, "IPF EfficientCoreTurboRatio 节点写入失败");
                    }
                    return (false, "IPF 节点不可用");
                }
            default:
                // WinRing0 / PawnIO：MSR 0x650/0x651
                return MsrAccess.WriteEcoreRatios(backend, ratios.ToList())
                    ? (true, null) : (false, "MSR 0x650/0x651 写入失败");
        }
    }

    public static (int Min, int Max, bool? DownBin)? ReadRing(MsrBackendBase backend)
    {
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                {
                    var rr = MsrAccess.ReadRingRatio(backend); // MSR 0x620 读 Ring 最小/最大基线
                    if (rr is null) return null;
                    int max = rr.Value.Max;
                    // Ring 最大倍频优先走 OC Mailbox 0x10 p1=2（能力位 0x01 p1=2 bit8）
                    var cap = Raw(backend, 0x01, 2, 0, 0);
                    if (cap.Ok && cap.Status == 0 && ((cap.OutData >> 8) & 1) != 0)
                    {
                        var w = Raw(backend, 0x10, 2, 0, 0);
                        if (w.Ok && w.Status == 0 && (w.OutData & 0xFF) > 0) max = (int)(w.OutData & 0xFF);
                    }
                    var bin = MsrAccess.ReadRingDownBin(backend);
                    return (rr.Value.Min, max, bin);
                }
            case ChannelKind.Ipf:
                {
                    if (backend is IpfBackend ipf)
                    {
                        bool hasMin = ipf.TryReadPerformanceNumber("UncoreMinRatio", out double min);
                        bool hasMax = ipf.TryReadPerformanceNumber("UncoreMaxRatio", out double max);
                        if (hasMin || hasMax)
                            return ((int)Math.Round(min), (int)Math.Round(max), null);
                    }
                    return null;
                }
            default:
                {
                    // WinRing0 / PawnIO：MSR 0x620 + Ring Down Bin
                    var rr = MsrAccess.ReadRingRatio(backend);
                    if (rr is null) return null;
                    var bin = MsrAccess.ReadRingDownBin(backend);
                    return (rr.Value.Min, rr.Value.Max, bin);
                }
        }
    }

    public static (bool Ok, string? Error) WriteRing(MsrBackendBase backend, int? minimum, int? maximum)
    {
        switch (backend.Kind)
        {
            case ChannelKind.Iocbios2:
                {
                    // iocbios2：Ring 最大倍频走 OC Mailbox 0x10/0x11 p1=2 bits0..7；Ring 最小倍频走 MSR 0x620 bits8..15
                    if (maximum is not null)
                    {
                        var cap = Raw(backend, 0x01, 2, 0, 0);
                        bool ocmbCap = cap.Ok && cap.Status == 0 && ((cap.OutData >> 8) & 1) != 0;
                        if (ocmbCap)
                        {
                            var rmw = MsrAccess.MailboxRmw(backend, 0x10, 0x11, 2, 0, 0, 8, (uint)Math.Clamp(maximum.Value, 8, 85));
                            if (!rmw.Ok) return (false, $"Ring 最大倍频 OC Mailbox 写入失败：{rmw.Error}");
                        }
                        else
                        {
                            var raw = backend.Read(MsrRegisters.RING_RATIO);
                            if (raw is null) return (false, "读取 MSR 0x620 失败");
                            ulong v = (raw.Value & ~0xFFUL) | (ulong)Math.Clamp(maximum.Value, 8, 85);
                            if (!backend.Write(MsrRegisters.RING_RATIO, v)) return (false, "写入 MSR 0x620 失败");
                        }
                    }
                    if (minimum is not null)
                    {
                        var raw = backend.Read(MsrRegisters.RING_RATIO);
                        if (raw is null) return (false, "读取 MSR 0x620 失败");
                        ulong v = (raw.Value & ~0xFF00UL) | ((ulong)Math.Clamp(minimum.Value, 8, 85) << 8);
                        if (!backend.Write(MsrRegisters.RING_RATIO, v)) return (false, "写入 Ring 最小倍频失败");
                    }
                    return (true, null);
                }
            case ChannelKind.Ipf:
                {
                    // IPF：Platform.SOC.Overclocking.Performance.UncoreMinRatio / UncoreMaxRatio
                    if (backend is not IpfBackend ipf) return (false, "IPF 节点不可用");
                    bool ok = true;
                    if (maximum is not null)
                        ok &= ipf.TryWritePerformanceInt("UncoreMaxRatio", Math.Clamp(maximum.Value, 8, 85));
                    if (minimum is not null)
                        ok &= ipf.TryWritePerformanceInt("UncoreMinRatio", Math.Clamp(minimum.Value, 8, 85));
                    return ok ? (true, null) : (false, "IPF UncoreMinRatio / UncoreMaxRatio 节点写入失败");
                }
            default:
                {
                    // WinRing0 / PawnIO：MSR 0x620
                    if (minimum is not null && maximum is not null)
                        return MsrAccess.WriteRingRatio(backend, minimum.Value, maximum.Value)
                            ? (true, null) : (false, "写入 MSR 0x620 失败");
                    if (maximum is not null)
                        return MsrAccess.WriteRingMax(backend, maximum.Value)
                            ? (true, null) : (false, "写入 MSR 0x620 失败");
                    return (true, null);
                }
        }
    }

    public static bool? ReadRingDownBin(MsrBackendBase backend)
        => backend.Kind == ChannelKind.Ipf ? null : MsrAccess.ReadRingDownBin(backend);

    public static bool SetRingDownBin(MsrBackendBase backend, bool enabled)
        => backend.Kind != ChannelKind.Ipf && MsrAccess.SetRingDownBin(backend, enabled);
}