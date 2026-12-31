using CoVolt.Core.Interop;
using CoVolt.Core.Msr;

namespace CoVolt.App.Services;

public sealed partial class AppState
{
    /// <summary>
    /// 每次启动只读地读取当前硬件生效值并写入启动日志，不写任何寄存器。
    /// 所有读取严格走当前通道自身的命令路径与能力范围；读不到或不支持的项记 N/A 并跳过。
    /// </summary>
    public string ReadCurrentEffectiveValues(string phase = "startup")
    {
        var b = Backend;
        if (b is null)
        {
            AppLog.Write($"effective[{phase}]: 驱动未连接");
            return "";
        }

        var parts = new List<string>();
        // 启动回读期间暂停采样线程，避免与其争抢 Gate；外层一次持锁覆盖 21 处硬件读取（内部 lock 可重入）
        EnterUserMailboxBusy();
        try
        {
            lock (Gate)
            {

        void Read(string label, Func<string?> fn)
        {
            try
            {
                string? v = fn();
                if (!string.IsNullOrEmpty(v)) parts.Add($"{label}={v}");
            }
            catch (Exception ex) { parts.Add($"{label}=N/A({ex.GetType().Name})"); }
        }

        // 功耗墙：PL1/PL2/Tau/Enable/Lock、PL4、MMIO
        Read("PL", () =>
        {
            lock (Gate)
            {
                var pl = MsrAccess.ReadPowerLimit(b);
                return pl is null ? null
                    : $"{pl.Value.Pl1:F2}/{pl.Value.Pl2:F2}W tau={pl.Value.Tau1:F1}/{pl.Value.Tau2:F1}s " +
                      $"en={pl.Value.En1}/{pl.Value.En2} lock={pl.Value.Locked}";
            }
        });
        if (Support("read_pl4"))
            Read("PL4", () =>
            {
                lock (Gate)
                {
                    var pl4 = MsrAccess.ReadPl4(b);
                    return pl4.Supported ? $"{pl4.Watts:F2}W lock={pl4.Locked}" : null;
                }
            });
        if (InpOut.IsOpen)
            Read("MMIO", () =>
            {
                lock (Gate)
                {
                    var mm = MsrAccess.ReadMmioPowerLimit(InpOut, b);
                    return mm is null ? null : $"{mm.Value.Pl1:F2}/{mm.Value.Pl2}W";
                }
            });

        // IccMax 各电流域
        foreach (var (key, _, domain) in MsrAccess.IccFields)
        {
            int d = domain;
            Read($"ICC.{key}", () =>
            {
                lock (Gate)
                {
                    var v = ChannelCommands.ReadIccMaxRaw(b, d);
                    return v is null ? null : $"{v.Value.Raw * 0.25:F2}A";
                }
            });
        }

        // P/E 核活跃核数倍频档位与 PERF_CTL
        if (Support("read_ratio"))
        {
            Read("P-Ratio", () =>
            {
                lock (Gate)
                {
                    var p = ChannelCommands.ReadPcoreRatios(b, Arch, PCoreCpus(), 8);
                    return p is null ? null : string.Join(",", p);
                }
            });
            if (HasEcores)
                Read("E-Ratio", () =>
                {
                    lock (Gate)
                    {
                        var e = ChannelCommands.ReadEcoreRatios(b, ECoreCpus(), 8);
                        return e is null ? null : string.Join(",", e);
                    }
                });
        }
        Read("PERF_CTL", () =>
        {
            lock (Gate) { var m = MsrAccess.ReadPerfCtl(b); return m is null ? null : $"{m.Value}x"; }
        });

        // Ring 最小/最大倍频与 Ring Down Bin
        Read("Ring", () =>
        {
            lock (Gate)
            {
                var r = ChannelCommands.ReadRing(b);
                return r is null ? null : $"{r.Value.Min}..{r.Value.Max}";
            }
        });
        Read("RingDownBin", () =>
        {
            lock (Gate) { var v = ChannelCommands.ReadRingDownBin(b); return v is null ? null : v.Value.ToString(); }
        });

        // HWP 与 EPB
        if (Support("hwp_readable") && HasHwp)
            Read("HWP", () =>
            {
                lock (Gate)
                {
                    var h = MsrAccess.ReadHwp(b);
                    return h is null ? null : $"en={h.Value.Enabled} epp={h.Value.Epp} min={h.Value.Min} max={h.Value.Max}";
                }
            });
        if (Support("epb"))
            Read("EPB", () =>
            {
                lock (Gate) { var v = MsrAccess.ReadEpb(b); return v is null ? null : v.Value.ToString(); }
            });

        // CPU 开关与温度墙
        if (Support("switches") || Support("write_prochot") || Support("tj_writable"))
        {
            Read("TurboOff", () => { lock (Gate) { var v = MsrAccess.ReadTurboDisabled(b); return v?.ToString(); } });
            Read("BdProchot", () => { lock (Gate) { var v = MsrAccess.ReadBdProchot(b); return v?.ToString(); } });
            Read("C1E", () => { lock (Gate) { var v = MsrAccess.ReadC1e(b); return v?.ToString(); } });
            Read("SpeedStep", () => { lock (Gate) { var v = MsrAccess.ReadSpeedStep(b); return v?.ToString(); } });
            Read("CState", () => { lock (Gate) { var v = MsrAccess.ReadCstateLimit(b); return v?.ToString(); } });
            Read("ClockMod", () =>
            {
                lock (Gate)
                {
                    var v = MsrAccess.ReadClockMod(b);
                    return v is null ? null : $"{v.Value.Enabled}/{v.Value.Duty}";
                }
            });
            Read("ProchotOff", () => { lock (Gate) { var v = MsrAccess.ReadProchotOffset(b); return v?.ToString(); } });
            Read("TjMax", () =>
            {
                lock (Gate) { int v = MsrAccess.ReadTjmax(b); return v > 0 ? $"{v}C" : null; }
            });
        }

        // FIVR 电压偏移（plane0..5）
        if (FivrVisible)
        {
            for (int plane = 0; plane <= 5; plane++)
            {
                int i = plane;
                Read($"UV.p{i}", () =>
                {
                    lock (Gate)
                    {
                        var info = ChannelCommands.ReadFivrInfo(b, i);
                        return info is null || !info.Value.Valid ? null : $"{info.Value.OffsetMv}mV";
                    }
                });
            }
        }

        // V/F 曲线点（P 核 0 / Ring 2 / E 核 5）
        if (Support("vf"))
        {
            foreach (int domain in HasEcores ? new[] { 0, 2, 5 } : new[] { 0, 2 })
            {
                int d = domain;
                Read($"VF.d{d}", () =>
                {
                    lock (Gate)
                    {
                        var pts = ChannelCommands.ReadVfPoints(b, d);
                        if (pts is null || pts.Count == 0) return null;
                        var last = pts[^1];
                        return $"{pts.Count}pts first={pts[0].Ratio}x/{pts[0].OffsetMv}mV last={last.Ratio}x/{last.OffsetMv}mV";
                    }
                });
            }
        }

            }
        }
        finally { ExitUserMailboxBusy(); }

        string line = $"effective[{phase}]: " + string.Join(" | ", parts);
        AppLog.Write(line);
        return line;
    }
}
