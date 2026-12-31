using System.IO;
using System.Text;
using CoVolt.Core;
using CoVolt.Core.Hardware;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.Core.Sampling;

namespace CoVolt.App.Services;

/// <summary>AppState 扩展：写能力探测、限制原因跟踪、CSV 日志、HWP/倍频保持定时器。</summary>
public sealed partial class AppState
{
    // ---------------- 写能力探测（对应 ui.py _detect_support） ----------------

    public Dictionary<string, bool> SupportMap { get; private set; } = new();
    /// <summary>分核电压偏移缓存（plane 0=P 核，5=E 核）：对应 Python 版 xtu.p_volt_active / e_volt_active，
    /// 供电压页在逐核实时读取失败/读空时回退判断分核降压冲突。</summary>
    public Dictionary<int, List<int>> PerCoreVoltageCache { get; } = new();
    public bool Support(string key) => SupportMap.TryGetValue(key, out bool v) && v;
    /// <summary>与 Python ui.py::_apply_generation_ui 一致：FIVR 通道探测优先，未探测时回退架构判断。</summary>
    public bool FivrVisible => SupportMap.TryGetValue("fivr", out bool f) ? f : HasFivr;

    private static readonly string[] WriteCapabilityKeys =
    {
        "write_pl", "write_ratio", "write_ring", "write_ecore", "write_pl4",
        "write_prochot", "write_hwp", "write_epb", "write_vf", "tj_writable",
        "ringbin_writable", "write_icc",
    };

    /// <summary>当前通道所有写能力均被拒绝时为只读（典型：PawnIO 的 IntelMSR.bin 禁止写入）。
    /// 只读时所有“应用 / 应用并保存 / 归零”按钮与可编辑输入统一置灰，仅保留读取类操作。</summary>
    public bool SettingsReadOnly => Backend is not null && !WriteCapabilityKeys.Any(Support);

    /// <summary>仅离屏兼容性矩阵自检使用：注入模拟的通道/代际/能力，正常启动不会调用。</summary>
    public void SelfTestApplyPlatform(string arch, int gen, bool hasFivr, bool hasHwp, bool amd,
        MsrBackendBase? backend, string backendName, Dictionary<string, bool> support,
        bool? hasEcores, bool hasIgpu)
    {
        Arch = arch; Generation = gen; HasFivr = hasFivr; HasHwp = hasHwp; IsAmd = amd;
        Backend = backend; BackendName = backendName; SupportMap = support;
        _compatHasEcores = hasEcores; HasIgpu = hasIgpu;
    }

    /// <summary>仅离屏品牌/CPU 矩阵自检使用：注入模拟 SMBIOS 与 CPU 名称，并走真实品牌识别链。</summary>
    public void SelfTestApplyMachine(string cpuName, MachineInfo.MachineData machine,
        string? archLabel = null, string? microcode = null)
    {
        CpuName = cpuName;
        Machine = machine;
        var (main, sub, series, logo) = Brand.Detect(
            manufacturer: machine["manufacturer"], model: machine["model"], cpu: cpuName,
            family: machine["system_family"], version: machine["system_version"], sku: machine["system_sku"],
            product: machine["system_product"], oemModel: machine["oem_model"]);
        BrandMain = main; BrandSub = sub; BrandSeries = series; BrandLogoRel = logo;
        HeroTitle = Brand.HeroTitle(machine["manufacturer"], series, machine["model"]);
        FullModel = Brand.DisplayFullModel(machine["model"], machine["system_product"], machine["oem_model"],
            machine["system_family"], machine["system_version"], machine["system_sku"], machine["manufacturer"]);
        if (!string.IsNullOrEmpty(archLabel)) ArchLabel = archLabel;
        if (!string.IsNullOrEmpty(microcode)) MicrocodeText = microcode;
        UpdateGpuPresence();
    }

    public int VrTopo { get; private set; } = -1;
    public bool RingBinState { get; private set; }
    public int TjState { get; private set; } = 100;
    public bool HasIgpu { get; private set; } = true;

    private static bool ProbeWrite(MsrBackendBase b, uint addr)
    {
        var v = b.Read(addr);
        return v is not null && b.Write(addr, v.Value);
    }

    /// <summary>严格对齐 Python ui.py::_detect_support：读能力与写能力分键，
    /// 且 OC Mailbox 通道强制开放倍频写权限。旧键仅作兼容别名保留。</summary>
    public void ProbeSupport()
    {
        var res = new Dictionary<string, bool>();
        lock (Gate)
        {
            var b = Backend;
            if (b is null || IsAmd)
            {
                foreach (var k in new[] {
                    "switches", "hwp", "hwp_readable", "epb", "write_ratio", "write_ring",
                    "write_prochot", "write_pl4", "write_ecore", "icc", "vf", "tj_writable",
                    "ringbin_writable", "read_pl", "read_pl4", "read_ratio", "read_ring",
                    "limit_readable", "fivr", "pl", "pl4", "ratio", "tjmax", "ringbin", "mmio"})
                    res[k] = false;
                SupportMap = res;
                return;
            }
            bool ocmb = b.IsOcmb;
            bool hwpReadable = b.Read(MsrRegisters.HWP_REQUEST) is not null;
            // 读能力（决定功能是否显示）
            res["switches"] = b.Read(MsrRegisters.POWER_CTL) is not null;
            res["hwp_readable"] = hwpReadable;
            res["hwp"] = hwpReadable || HasHwp;
            res["epb"] = b.Read(MsrRegisters.ENERGY_PERF_BIAS) is not null;
            res["read_pl"] = b.Read(MsrRegisters.PKG_POWER_LIMIT) is not null;
            res["fivr"] = Enumerable.Range(0, 6).Any(i => ChannelCommands.ReadFivrInfo(b, i) is not null);
            res["read_ratio"] = b.Read(MsrRegisters.TURBO_RATIO) is not null;
            var (coreLimit, _, _) = LimitReasons.LimitMsrs(Generation, Arch);
            res["limit_readable"] = coreLimit.HasValue && b.Read(coreLimit.Value) is not null;
            res["read_ring"] = b.Read(MsrRegisters.RING_RATIO) is not null;
            var pl4 = MsrAccess.ReadPl4(b);
            res["read_pl4"] = pl4.Supported && Arch is not ("nehalem" or "sandybridge" or "ivybridge");
            var topo = MsrAccess.ReadVrTopology(b);
            res["icc"] = topo.HasValue;
            VrTopo = topo.HasValue ? (int)topo.Value : -1;
            res["vf"] = ChannelCommands.ReadVfPoints(b, 0).Count > 0;
            // 写能力（决定输入/按钮启用或只读）
            if (b.Kind == ChannelKind.Ipf && b is IpfBackend ipf)
            {
                // IPF 不暴露裸 MSR 0x1AD/0x620/0x650：倍频与 Ring 走 Platform.SOC.Overclocking.Performance.* 节点，
                // 必须按节点探测读写能力，否则全被 MSR 探测误判为不支持而置灰。
                bool CanWriteNode(string name)
                {
                    if (!ipf.TryReadPerformanceNumber(name, out double v)) return false;
                    return ipf.TryWritePerformanceInt(name, (int)Math.Round(v));
                }
                res["read_ratio"] = res["write_ratio"] = CanWriteNode("TurboRatio");
                res["read_ring"] = res["write_ring"] = CanWriteNode("UncoreMaxRatio");
                res["write_ecore"] = CanWriteNode("EfficientCoreTurboRatio");
            }
            else
            {
                res["write_ratio"] = ProbeWrite(b, MsrRegisters.TURBO_RATIO);
                res["write_ring"] = ProbeWrite(b, MsrRegisters.RING_RATIO);
                res["write_ecore"] = ProbeWrite(b, MsrRegisters.ECORE_RATIO);
            }
            res["write_prochot"] = ProbeWrite(b, MsrRegisters.TEMP_TARGET);
            res["write_pl4"] = res["read_pl4"] && ProbeWrite(b, MsrRegisters.PL4_CONTROL);
            res["write_pl"] = ProbeWrite(b, MsrRegisters.PKG_POWER_LIMIT);
            res["write_hwp"] = ProbeWrite(b, MsrRegisters.HWP_REQUEST);
            res["write_epb"] = res["epb"] && ProbeWrite(b, MsrRegisters.ENERGY_PERF_BIAS);
            // 0x150 FIVR 邮箱不能通过“写回同值”安全探测（会触发实际命令），
            // 因此随本机 MSR 写权限与 OC Mailbox 通道一并判定；通道只读时两者均为 false。
            bool msrWritable = res["write_pl"] || res["write_ratio"] || res["write_ring"] || ocmb;
            res["write_vf"] = res["fivr"] && msrWritable;
            res["write_icc"] = res["icc"] && msrWritable;
            var tj = MsrAccess.ProbeTjmaxWritable(b);
            var ring = MsrAccess.ProbeRingDownBinWritable(b);
            res["tj_writable"] = tj.Writable;
            res["ringbin_writable"] = ring.Writable;
            TjState = tj.Tjmax;
            RingBinState = ring.Current;
            // Python power_mix_hwp.apply_support：iocbios2 / IPF 提供原始 MSR IOCTL，强制开放倍频写权限
            if (ocmb) { res["write_ratio"] = true; res["write_ecore"] = true; }
            // 兼容 C# 其它页面沿用的旧键语义
            res["pl"] = res["read_pl"];
            res["pl4"] = res["write_pl4"];
            res["ratio"] = res["read_ratio"] || ocmb;
            res["tjmax"] = res["tj_writable"];
            res["ringbin"] = res["ringbin_writable"];
            res["ecore"] = Sampler is not null && Sampler.ECount > 0;
            res["mmio"] = InpOut.IsOpen;
            res["oc"] = true;
            UpdateGpuPresence();
        }
        SupportMap = res;
        AppLog.Write("support: " + string.Join(" ", res.Select(kv => $"{kv.Key}={kv.Value}")) + $" vr=0x{VrTopo:X8} tjmax={TjState}");
    }

    // ---------------- 限制原因跟踪（对应 ui.py _track_limit_reasons） ----------------

    public readonly Dictionary<string, ulong> LimitRaw = new() { ["core"] = 0, ["gfx"] = 0, ["ring"] = 0 };
    public readonly Dictionary<string, ulong> LimitStatus = new() { ["core"] = 0, ["gfx"] = 0, ["ring"] = 0 };
    public readonly Dictionary<string, ulong> LimitHistory = new() { ["core"] = 0, ["gfx"] = 0, ["ring"] = 0 };
    public readonly Dictionary<string, Dictionary<int, int>> LimitCounts = new()
    {
        ["core"] = new(), ["gfx"] = new(), ["ring"] = new(),
    };
    public readonly Dictionary<string, Dictionary<int, string>> LimitLast = new()
    {
        ["core"] = new(), ["gfx"] = new(), ["ring"] = new(),
    };
    public bool LimitGfxAvailable { get; private set; }
    public string LimitGfxSource { get; private set; } = "";

    private void CountLimitBits(string key, ulong prev, ulong status)
    {
        ulong newBits = status & ~prev;
        if (newBits == 0) return;
        string stamp = DateTime.Now.ToString("HH:mm:ss");
        for (int bit = 0; bit < 15; bit++)
        {
            if (((newBits >> bit) & 1) == 0) continue;
            var counts = LimitCounts[key];
            counts[bit] = counts.TryGetValue(bit, out int c) ? c + 1 : 1;
            LimitLast[key][bit] = stamp;
        }
    }

    public void TrackLimits(Sample? sample)
    {
        var b = Backend;
        if (b is null) return;
        var (coreMsr, gfxMsr, ringMsr) = LimitReasons.LimitMsrs(Generation, Arch);
        foreach (var (key, addr) in new[] { ("core", coreMsr), ("ring", ringMsr) })
        {
            if (addr is null) continue;
            ulong raw;
            if (sample is not null)
                raw = key == "core" ? sample.LimitReasons : sample.RingLimitReasons;
            else
            {
                lock (Gate)
                {
                    var v = Backend?.Read(addr.Value);
                    if (v is null) continue;
                    raw = v.Value;
                }
            }
            LimitRaw[key] = raw;
            if ((raw >> 32) != 0)
            {
                LimitStatus[key] = 0;
                LimitHistory[key] = 0;
                continue;
            }
            ulong prev = LimitStatus[key];
            ulong status = LimitReasons.Status(raw);
            CountLimitBits(key, prev, status);
            LimitStatus[key] = status;
            LimitHistory[key] |= status | LimitReasons.Log(raw);
        }
        if (gfxMsr is not null) UpdateGfxLimits();
    }

    private void UpdateGfxLimits()
    {
        if (!HasIgpu)
        {
            LimitGfxAvailable = false; LimitGfxSource = "";
            LimitStatus["gfx"] = 0; LimitHistory["gfx"] = 0;
            return;
        }
        (ulong Raw, string Source)? info;
        lock (Gate) info = Backend is null ? null : MsrAccess.ReadGpuLimitReasons(Backend, Generation, Arch);
        if (info is null)
        {
            LimitGfxAvailable = false; LimitGfxSource = "";
            LimitStatus["gfx"] = 0; LimitHistory["gfx"] = 0;
            return;
        }
        LimitRaw["gfx"] = info.Value.Raw;
        LimitGfxAvailable = true;
        LimitGfxSource = info.Value.Source;
        ulong prev = LimitStatus["gfx"];
        ulong status = LimitReasons.Status(info.Value.Raw);
        CountLimitBits("gfx", prev, status);
        LimitStatus["gfx"] = status;
        LimitHistory["gfx"] |= status | LimitReasons.Log(info.Value.Raw);
    }

    public void ResetLimitCounts()
    {
        foreach (var d in LimitCounts.Values) d.Clear();
        foreach (var d in LimitLast.Values) d.Clear();
    }

    /// <summary>清除“触发过”记录：清空内存历史，并把硬件 log 位写 0。</summary>
    public void ResetLimitHistory()
    {
        foreach (var key in LimitHistory.Keys.ToList()) LimitHistory[key] = 0;
        if (Backend is null) return;
        var (coreMsr, gfxMsr, ringMsr) = LimitReasons.LimitMsrs(Generation, Arch);
        lock (Gate)
        {
            if (Backend is null) return;
            foreach (var addr in new[] { coreMsr, gfxMsr, ringMsr })
            {
                if (addr is null) continue;
                var raw = Backend.Read(addr.Value);
                if (raw is null || (raw.Value >> 32) != 0) continue;
                Backend.Write(addr.Value, raw.Value & ~MsrRegisters.LIMIT_LOG_MASK);
            }
        }
    }

    // ---------------- CSV 日志（对应 ui.py _write_log） ----------------

    private readonly object _csvGate = new();

    private void WriteCsv(Sample sample)
    {
        try
        {
            if (!Config.GetBool("UI", "log", false)) return;
            if (sample.Cores.Count == 0) return;
            double maxP = sample.Cores.Where(c => c.IsP).Select(c => c.Mhz).DefaultIfEmpty(0).Max();
            double maxE = sample.Cores.Where(c => !c.IsP).Select(c => c.Mhz).DefaultIfEmpty(0).Max();
            double pl1 = 0, pl2 = 0;
            if (Backend is not null)
            {
                lock (Gate)
                {
                    var pl = Backend is null ? null : MsrAccess.ReadPowerLimit(Backend);
                    if (pl is not null) { pl1 = pl.Value.Pl1; pl2 = pl.Value.Pl2; }
                }
            }
            // CSV 与启动日志统一放在 logs\，与 Python 版一致（csvlog 和 log 同目录）
            string path = Path.Combine(CoVolt.Core.AppPaths.LogsDir, $"Co-Volt-log-{DateTime.Now:yyyyMMdd}.csv");
            lock (_csvGate)
            {
                bool newFile = !File.Exists(path);
                var sb = new StringBuilder();
                if (newFile) sb.AppendLine("time,pkg_w,volt_v,pkg_temp,pl1,pl2,maxP_mhz,maxE_mhz");
                sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss},{sample.PkgPowerW:F1},{sample.VoltageV:F3}," +
                              $"{sample.PkgTempC},{pl1:F2},{pl2:F2},{maxP:F0},{maxE:F0}");
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { }
    }

    // ---------------- OC Mailbox 已保存配置恢复（[OCMB] 节，仅 auto_apply 时调用） ----------------

    private static int[]? ParseTvbQuad(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var p = s!.Split(',');
        if (p.Length != 4) return null;
        if (!int.TryParse(p[0].Trim(), out int t1) || !int.TryParse(p[1].Trim(), out int o1)
            || !int.TryParse(p[2].Trim(), out int t2) || !int.TryParse(p[3].Trim(), out int o2)) return null;
        return new[] { t1, o1, t2, o2 };
    }

    /// <summary>从 [OCMB] 节恢复 OC Mailbox 高级设置；无该节时零影响，按当前通道能力裁剪。</summary>
    public string ApplyOcmbFromConfig()
    {
        const string sec = "OCMB";
        var cfg = Config;
        if (!cfg.HasSection(sec) || !cfg.EnumerateKeys(sec).Any()) return "";
        MsrBackendBase? b;
        lock (Gate) b = Backend;
        if (b is null || !b.IsOcmb) return "";
        bool x10 = b.Kind == ChannelKind.Ipf;
        var parts = new List<string>();
        try
        {
            void Rmw8(byte rd, byte wr, byte p1, byte p2, int offset, int val)
            {
                var r = MsrAccess.OcMailbox(b!, rd, p1, p2, 0);
                if (!r.Ok || r.Status != 0) return;
                uint mask = 0xFFu << offset;
                MsrAccess.OcMailbox(b!, wr, p1, p2, (r.OutData & ~mask) | (((uint)val & 0xFFu) << offset));
            }
            void TvbWord(byte p1, byte p2, int[] q)
            {
                uint want = (uint)Math.Clamp(Math.Abs(q[1]), 0, 20)
                          | ((uint)Math.Clamp(q[0], 0, 100) << 8)
                          | ((uint)Math.Clamp(q[2], 0, 100) << 16)
                          | ((uint)Math.Clamp(Math.Abs(q[3]), 0, 20) << 24);
                MsrAccess.OcMailbox(b!, 0x25, p1, p2, want);
            }
            void TvbGroup(byte p1, byte p2, int t, int o)
            {
                var r = MsrAccess.OcMailbox(b!, 0x24, p1, p2, 0);
                uint old = r.Ok && r.Status == 0 ? r.OutData : 0;
                uint want = (old & 0xFFFF0000u) | ((uint)Math.Clamp(t, 0, 100))
                          | ((uint)Math.Clamp(Math.Abs(o), 0, 20) << 8);
                if ((old & 0xFFFFu) != (want & 0xFFFFu)) MsrAccess.OcMailbox(b!, 0x25, p1, p2, want);
            }
            // TVB 开关先恢复，再恢复 TVB 表与分核 TVB
            if (cfg.HasKey(sec, "r2c_off") || cfg.HasKey(sec, "tvb_on") || cfg.HasKey(sec, "etvb_off"))
            {
                var r = MsrAccess.OcMailbox(b, 0x18);
                if (r.Ok && r.Status == 0)
                {
                    uint w = r.OutData;
                    void SetBit(int bit, bool v) => w = (w & ~(1u << bit)) | (v ? (1u << bit) : 0u);
                    if (cfg.HasKey(sec, "r2c_off")) SetBit(1, cfg.GetInt(sec, "r2c_off") != 0);
                    if (cfg.HasKey(sec, "tvb_on")) SetBit(2, cfg.GetInt(sec, "tvb_on") == 0);
                    if (cfg.HasKey(sec, "etvb_off")) SetBit(4, cfg.GetInt(sec, "etvb_off") != 0);
                    MsrAccess.OcMailbox(b, 0x19, 0, 0, w);
                    parts.Add("TVB 开关");
                }
            }
            // AVX 偏移与保护带
            if (cfg.HasKey(sec, "avx2") || cfg.HasKey(sec, "avx512") || cfg.HasKey(sec, "tmul"))
            {
                var r = MsrAccess.OcMailbox(b, 0x1A);
                if (r.Ok && r.Status == 0)
                {
                    uint w = r.OutData & 0xFFFFFFE0u;
                    if (cfg.HasKey(sec, "avx2")) w |= ((uint)Math.Clamp(cfg.GetInt(sec, "avx2"), 0, 31) & 0x1F) << 5;
                    if (cfg.HasKey(sec, "avx512")) w |= ((uint)Math.Clamp(cfg.GetInt(sec, "avx512"), 0, 31) & 0x1F) << 10;
                    if (cfg.HasKey(sec, "tmul")) w |= ((uint)Math.Clamp(cfg.GetInt(sec, "tmul"), 0, 31) & 0x1F) << 15;
                    MsrAccess.OcMailbox(b, 0x1B, 0, 0, w);
                    parts.Add("AVX 偏移");
                }
            }
            if (cfg.HasKey(sec, "scale2") || cfg.HasKey(sec, "scale512"))
            {
                var r = MsrAccess.OcMailbox(b, 0x20);
                if (r.Ok && r.Status == 0)
                {
                    uint w = r.OutData & ~0xFFFFu;
                    if (cfg.HasKey(sec, "scale2")) w |= (uint)Math.Clamp(cfg.GetInt(sec, "scale2"), 0, 255) & 0xFF;
                    if (cfg.HasKey(sec, "scale512")) w |= ((uint)Math.Clamp(cfg.GetInt(sec, "scale512"), 0, 255) & 0xFF) << 8;
                    MsrAccess.OcMailbox(b, 0x21, 0, 0, w);
                }
            }
            // GT / Ring 最大倍频
            foreach (var (key, p1) in new[] { ("gt", (byte)1), ("ring", (byte)2), ("gt_unslice", (byte)3) })
            {
                if (!cfg.HasKey(sec, key)) continue;
                var cap = MsrAccess.OcMailbox(b, 0x01, p1);
                if (!cap.Ok || cap.Status != 0 || ((cap.OutData >> 8) & 1) == 0) continue;
                Rmw8(0x10, 0x11, p1, 0, 0, Math.Clamp(cfg.GetInt(sec, key), 0, 85));
                parts.Add(key);
            }
            // VccIN
            if (cfg.HasKey(sec, "vccin"))
            {
                int mv = Math.Clamp(cfg.GetInt(sec, "vccin"), 500, 2000);
                int raw = (int)Math.Clamp((int)Math.Round(mv * 1024.0 / 1000.0), 0, 0xFFF);
                var r = MsrAccess.OcMailbox(b, 0x12);
                if (r.Ok && r.Status == 0)
                    MsrAccess.OcMailbox(b, 0x13, 0, 0, (r.OutData & ~0xFFFu) | (uint)raw);
                parts.Add("VccIN");
            }
            // TVB 活跃核数表
            if (cfg.HasKey(sec, "tvb_rows"))
            {
                int rows = Math.Clamp(cfg.GetInt(sec, "tvb_rows"), 0, 32);
                for (int i = 0; i < rows; i++)
                {
                    var q = ParseTvbQuad(cfg.Get(sec, $"tvb_{i}"));
                    if (q is null) continue;
                    if (x10)
                    {
                        TvbGroup(1, (byte)i, q[0], q[1]);
                        TvbGroup(17, (byte)i, q[2], q[3]);
                    }
                    else TvbWord((byte)(i + 1), 0, q);
                }
                parts.Add("TVB 表");
            }
            // P 核分核倍频/电压与每核 TVB
            var pCpus = PCoreCpus();
            int pCount = Math.Clamp(cfg.GetInt(sec, "p_count", pCpus.Count), 0, pCpus.Count);
            for (int i = 0; i < pCount; i++)
            {
                int cpu = pCpus[i];
                if (!x10 && cfg.HasKey(sec, $"p_ratio_{i}"))
                    MsrAccess.WritePcoreRatioOcmb(b, cpu, cfg.GetInt(sec, $"p_ratio_{i}"));
                if (!x10 && cfg.HasKey(sec, $"p_offset_{i}"))
                    MsrAccess.WriteCoreVoltageOffset(b, cpu, cfg.GetInt(sec, $"p_offset_{i}"));
                if (!x10 && cfg.HasKey(sec, $"p_ovr_{i}"))
                    MsrAccess.WriteCoreVoltageField(b, cpu, 0xFFFu << 8, MsrAccess.EncodeTargetMv(cfg.GetInt(sec, $"p_ovr_{i}")) << 8);
                if (!x10 && cfg.HasKey(sec, $"p_mode_{i}"))
                    MsrAccess.WriteCoreVoltageField(b, cpu, 1u << 20, (uint)cfg.GetInt(sec, $"p_mode_{i}") << 20);
                var qp = ParseTvbQuad(cfg.Get(sec, $"p_tvb_{i}"));
                if (qp is not null)
                {
                    if (x10)
                    {
                        int? tile = Cpuid.TileOfLogicalCore(cpu);
                        if (tile is >= 0 and < 16)
                        {
                            TvbGroup(0, (byte)tile, qp[0], qp[1]);
                            TvbGroup(16, (byte)tile, qp[2], qp[3]);
                        }
                    }
                    else TvbWord(0, (byte)i, qp);
                }
            }
            if (pCount > 0) parts.Add("P 核");
            // E 核分核倍频/电压
            var eCpus = ECoreCpus();
            int eCount = Math.Clamp(cfg.GetInt(sec, "e_count", eCpus.Count), 0, eCpus.Count);
            if (!x10)
            {
                for (int i = 0; i < eCount; i++)
                {
                    int cpu = eCpus[i];
                    if (cfg.HasKey(sec, $"e_ratio_{i}"))
                        MsrAccess.WriteEcoreRatioOcmb(b, cpu, cfg.GetInt(sec, $"e_ratio_{i}"));
                    if (cfg.HasKey(sec, $"e_offset_{i}"))
                        MsrAccess.WriteCoreVoltageOffset(b, cpu, cfg.GetInt(sec, $"e_offset_{i}"));
                    if (cfg.HasKey(sec, $"e_ovr_{i}"))
                        MsrAccess.WriteCoreVoltageField(b, cpu, 0xFFFu << 8, MsrAccess.EncodeTargetMv(cfg.GetInt(sec, $"e_ovr_{i}")) << 8);
                    if (cfg.HasKey(sec, $"e_mode_{i}"))
                        MsrAccess.WriteCoreVoltageField(b, cpu, 1u << 20, (uint)cfg.GetInt(sec, $"e_mode_{i}") << 20);
                }
                if (eCount > 0) parts.Add("E 核");
                if (pCount > 0 || eCount > 0) MsrAccess.RewriteAvxWindow(b);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("apply-ocmb error: " + ex.Message);
            parts.Add("OCMB 部分失败");
        }
        return parts.Count > 0 ? "OCMB：" + string.Join("/", parts) : "";
    }
}