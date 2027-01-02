using System.Globalization;
using System.IO;
using CoVolt.Core;
using CoVolt.Core.Config;
using CoVolt.Core.Hardware;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.Core.Sampling;

namespace CoVolt.App.Services;

/// <summary>应用全局状态：后端、采样、配置、机器信息与自动应用。</summary>
public sealed partial class AppState
{
    public static AppState Current { get; private set; } = null!;

    public object Gate { get; } = new();
    public IniFile Config { get; private set; }
    public string ProfileName { get; private set; } = "";
    public string ConfigPath { get; }

    public MsrBackendBase? Backend { get; private set; }
    public InpOut InpOut { get; }
    public Sampler? Sampler { get; private set; }
    public MachineInfo.MachineData Machine { get; private set; } = new();

    // CPU 识别
    public string CpuName { get; private set; }
    public string Arch { get; private set; }
    public int Generation { get; private set; }
    public string ArchLabel { get; private set; }
    public bool HasFivr { get; private set; }
    public bool HasHwp { get; private set; }
    public bool IsAmd { get; private set; }
    public bool IsUnsupported { get; }
    public string MicrocodeText { get; private set; } = "--";

    // 品牌
    public string Manufacturer => Machine["manufacturer"];
    public string BrandMain { get; private set; } = "";
    public string BrandSub { get; private set; } = "";
    public string BrandSeries { get; private set; } = "";
    public string BrandLogoRel { get; private set; } = "";
    public string HeroTitle { get; private set; } = "Co-Volt 调校面板";
    public string FullModel { get; private set; } = "";

    public string BackendName { get; private set; } = "未连接";
    public string BackendNote { get; private set; } = "";
    /// <summary>当前进程实际尝试打开的通道（用于设置页判断“需要重启以生效”）。</summary>
    public string ActiveBackend { get; private set; } = "winring0";
    public bool HasBackend => Backend is not null;

    private int _userMailboxBusy;
    /// <summary>用户正在 OC Mailbox 页面进行前台读取/写入；期间暂停后台采样，避免和硬件访问互相抢锁。</summary>
    public bool UserMailboxBusy => Volatile.Read(ref _userMailboxBusy) > 0;
    public void EnterUserMailboxBusy() => Interlocked.Increment(ref _userMailboxBusy);
    public void ExitUserMailboxBusy() => Interlocked.Decrement(ref _userMailboxBusy);

    public bool PollingEnabled { get; set; } = true;
    public bool AceRunning { get; private set; }
    private int _aceCheckTick;
    public double BclkMhz { get; private set; } = 100.0;

    public event Action<Sample>? SampleReady;
    public event Action? BackendChanged;
    public event Action? MachineReady;
    public event Action? ConfigReloaded;
    public event Action<bool>? AceStateChanged;
    public event Action? LimitReasonsDialogRequested;

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _lastAce;

    public AppState(string? profileName = null)
    {
        Current = this;
        ConfigPath = AppConfig.DefaultConfigPath();
        Config = new IniFile(ConfigPath);
        if (!string.IsNullOrEmpty(profileName) && File.Exists(AppConfig.ProfilePath(profileName)))
        {
            ProfileName = profileName;
            Config = new IniFile(AppConfig.ProfilePath(profileName));
        }
        Config.MigrateScopedToBase();

        CpuName = CpuIdent.ReadCpuName();
        var (arch, gen, label, _) = CpuIdent.DetectArch(CpuName);
        Arch = arch; Generation = gen; ArchLabel = label;
        HasFivr = LimitReasons.SupportsFivr(gen, arch);
        HasHwp = LimitReasons.SupportsHwp(gen, arch);
        IsAmd = arch == "amd";
        IsUnsupported = LimitReasons.UnsupportedArch.Contains(arch);
        // InpOutX64 默认关闭（与旧版一致）：只有配置 [UI] inpout=1 时才在启动时加载；
        // 仅加载驱动 DLL 的调用门，不会写入端口/内存，但也不应在用户未同意时悄悄触碰。
        InpOut = new InpOut(Config.GetBool("UI", "inpout", false));
    }

    /// <summary>在设置页 / 功耗页启用或关闭 InpOutX64：立即加载或卸载 DLL；关闭时同步停用依赖它的 MMIO 实验性写入。</summary>
    public void SetInpOutEnabled(bool enabled)
    {
        Config.Set("UI", "inpout", enabled, defer: true);
        if (!enabled)
        {
            if (Config.GetBool("UI", "mmio_exp", false)) Config.Set("UI", "mmio_exp", 0, defer: true);
            InpOut.Disable();
        }
        else
        {
            InpOut.Reload();
        }
        Config.Save();
        BackendChanged?.Invoke();
    }

    // ---------------- 后端 ----------------

    public void OpenBackend(string? prefer = null, bool log = true)
    {
        lock (Gate)
        {
            prefer ??= Config.Get("UI", "backend", "winring0");
            string normalized = BackendFactory.Normalize(prefer);
            ActiveBackend = normalized;
            try { Backend?.Dispose(); } catch { }
            Backend = null; Sampler = null;
            var (backend, note) = BackendFactory.Open(normalized);
            prefer = normalized;
            if (backend is not null)
            {
                Backend = backend;
                BackendName = backend.Name;
                BackendNote = backend.Note;
                // 未开启 InpOutX64 时先沿用上次开启驱动时实测并缓存的 BCLK（无缓存则默认 100 MHz 推测值）。
                Sampler = new Sampler(backend, Generation) { Arch = Arch, BclkMhz = BclkCachedMhz };
                Sampler.BclkSource = ReadBclkWarm;
                var mc = MsrAccess.ReadMicrocode(backend);
                MicrocodeText = mc is null ? "--" : $"0x{mc:X}";
            }
            else
            {
                BackendName = "未连接";
                BackendNote = note;
                MicrocodeText = "--";
            }
            if (log) AppLog.Write($"backend prefer={prefer} -> {BackendName} note={BackendNote.Replace('\n', ' ')}");
        }
        if (Backend is not null) ProbeSupport();
        BackendChanged?.Invoke();
    }

    public bool SwitchBackend(string prefer)
    {
        OpenBackend(prefer);
        if (HasBackend) Config.Set("UI", "backend", prefer);
        return HasBackend;
    }

    /// <summary>上次开启 InpOutX64 时实测并持久化的 BCLK（MHz）；无缓存则回退 100 MHz 推测值。</summary>
    public double BclkCachedMhz
    {
        get
        {
            double v = Config.GetDouble("UI", "bclk_cache_mhz", 100.0);
            return v is >= 80.0 and <= 120.0 ? v : 100.0;
        }
    }

    /// <summary>强制重读外频（BCLK）并更新缓存；返回是否拿到实测值。</summary>
    public bool RefreshBclkNow()
    {
        double? mhz = ReadBclkWarm();
        if (mhz is null) return false;
        BclkMhz = mhz.Value;
        if (Sampler is not null) Sampler.BclkMhz = mhz.Value;
        return true;
    }

    private double? ReadBclkWarm()
    {
        try
        {
            if (!InpOut.IsOpen) return null;
            uint khz = InpOut.ReadPhysicalDword(0xFEDC0000 + 0x5F60);
            double mhz = khz / 1000.0;
            if (mhz is >= 80.0 and <= 120.0)
            {
                BclkMhz = mhz;
                // 缓存实测值，供关闭 InpOutX64 后或下次启动时显示（避免回落为纯 100 MHz 推测）。
                if (Math.Abs(Config.GetDouble("UI", "bclk_cache_mhz", 100.0) - mhz) > 0.001)
                    Config.Set("UI", "bclk_cache_mhz", Math.Round(mhz, 3));
                return mhz;
            }
        }
        catch { }
        return null;
    }

    // ---------------- 机器信息 ----------------

    public void LoadMachineAsync()
    {
        Task.Run(() =>
        {
            try
            {
                Machine = MachineInfo.Collect();
                var (main, sub, series, logo) = Brand.Detect(
                    manufacturer: Machine["manufacturer"], model: Machine["model"], cpu: CpuName,
                    family: Machine["system_family"], version: Machine["system_version"], sku: Machine["system_sku"],
                    product: Machine["system_product"], oemModel: Machine["oem_model"]);
                BrandMain = main; BrandSub = sub; BrandSeries = series; BrandLogoRel = logo;
                HeroTitle = Brand.HeroTitle(Machine["manufacturer"], series, Machine["model"]);
                FullModel = Brand.DisplayFullModel(Machine["model"], Machine["system_product"], Machine["oem_model"],
                    Machine["system_family"], Machine["system_version"], Machine["system_sku"], Machine["manufacturer"]);
                UpdateGpuPresence();
            }
            catch (Exception ex) { AppLog.Write("machine error: " + ex.Message); }
        }).ContinueWith(_ => MachineReady?.Invoke());
    }

    // ---------------- 轮询 ----------------

    public void StartPolling()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                int interval = Math.Clamp(Config.GetInt("UI", "interval", 1000), 200, 5000);
                if (PollingEnabled && Backend is not null && Sampler is not null && !UserMailboxBusy)
                {
                    try
                    {
                        Sample? sample = null;
                        lock (Gate)
                        {
                            if (Backend is not null && Sampler is not null) sample = Sampler.Next();
                        }
                        if (sample is not null)
                        {
                            TrackLimits(sample);
                            WriteCsv(sample);
                            SampleReady?.Invoke(sample);
                        }
                        // 反作弊进程枚举开销较大：首次与每 5 次采样检测一次（默认 5s 一次）
                        if (++_aceCheckTick % 5 == 1)
                        {
                            bool ace = BackendFactory.IsAceRunning();
                            if (ace != _lastAce) { _lastAce = ace; AceRunning = ace; AceStateChanged?.Invoke(ace); }
                        }
                    }
                    catch (Exception ex) { AppLog.Write("sample error: " + ex.Message); }
                }
                try { await Task.Delay(interval, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        });
    }

    public void StopPolling()
    {
        try { _cts?.Cancel(); } catch { }
        try { _loop?.Wait(500); } catch { }
    }

    // ---------------- 配置 / 配置文件 ----------------

    public void ReloadConfig(string? profileName = null)
    {
        ProfileName = profileName ?? ProfileName;
        Config = ConfigPathFor(ProfileName);
        Config.MigrateScopedToBase();
        ConfigReloaded?.Invoke();
    }

    private IniFile ConfigPathFor(string profileName)
    {
        if (!string.IsNullOrEmpty(profileName) && File.Exists(AppConfig.ProfilePath(profileName)))
            return new IniFile(AppConfig.ProfilePath(profileName));
        ProfileName = "";
        return new IniFile(ConfigPath);
    }

    public void SwitchProfile(string name)
    {
        if (!string.IsNullOrWhiteSpace(name) && File.Exists(AppConfig.ProfilePath(name)))
        {
            ProfileName = name;
            Config = new IniFile(AppConfig.ProfilePath(name));
        }
        else
        {
            ProfileName = "";
            Config = new IniFile(ConfigPath);
        }
        Config.MigrateScopedToBase();
        ConfigReloaded?.Invoke();
    }

    public void SaveProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var target = new IniFile(AppConfig.ProfilePath(name.Trim()));
        // 完整复制所有节，profile 跨通道共享同一套调校值；不支持项由当前通道能力门控
        foreach (var section in Config.EnumerateSections())
        {
            foreach (var key in Config.Keys(section))
                target.Set(section, key, Config.Get(section, key), defer: true);
        }
        target.Set("UI", "auto_apply", 1, defer: true);
        target.Save();
    }

    /// <summary>对应 Python 版 ui.py enable_auto_apply：一键应用并保存后打开“启动时自动应用”，下次启动直接套用已保存配置。</summary>
    public void EnableAutoApply()
    {
        if (!Config.GetBool("UI", "auto_apply", false)) Config.Set("UI", "auto_apply", true);
    }

    public void DeleteProfile(string name)
    {
        try
        {
            string p = AppConfig.ProfilePath(name);
            if (File.Exists(p)) File.Delete(p);
            if (ProfileName == name) SwitchProfile("");
        }
        catch (Exception ex) { AppLog.Write("profile delete failed: " + name + ": " + ex.Message); }
    }

    // ---------------- 应用配置 ----------------

    /// <summary>应用已生效的核显判定（无 Intel 核显时隐藏 GT / GT Unslice 域）。</summary>
    public void UpdateGpuPresence()
    {
        try
        {
            string gpu = Machine["gpu"] ?? "";
            HasIgpu = gpu.Length == 0 || gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                      || gpu.Contains("Arc", StringComparison.OrdinalIgnoreCase)
                      || gpu.Contains("UHD", StringComparison.OrdinalIgnoreCase)
                      || gpu.Contains("Iris", StringComparison.OrdinalIgnoreCase);
        }
        catch { HasIgpu = true; }
    }

    /// <summary>P 核物理核代表逻辑核（去超线程兄弟），用于 OC Mailbox 分核读写。</summary>
    public List<int> PCoreCpus()
    {
        var s = Sampler;
        if (s is null) return new List<int>();
        var rep = CoVolt.Core.Sampling.Topology.SmtRepresentatives();
        var seen = new HashSet<int>();
        var list = new List<int>();
        foreach (int cpu in s.PIndices.OrderBy(x => x))
        {
            int r = rep.TryGetValue(cpu, out int rr) ? rr : cpu;
            if (seen.Add(r)) list.Add(r);
        }
        return list;
    }

    /// <summary>E 核逻辑核列表（E 核无超线程）。</summary>
    public List<int> ECoreCpus() => Sampler is null ? new List<int>() : Sampler.EIndices.OrderBy(x => x).ToList();

    /// <summary>当前是否具备 E 核（混合架构）。</summary>
    private bool? _compatHasEcores;
    public bool HasEcores => _compatHasEcores ?? (Sampler is not null && Sampler.ECount > 0);

    /// <summary>把配置中的电压偏移写入 FIVR（plane0..5），返回摘要文本。全核写入后同步逐核偏移（plane 0/5）。</summary>
    public string ApplyVoltageFromConfig(bool silent = false, int[]? targets = null)
    {
        if (Backend is null || !HasFivr || !Support("write_vf") || SettingsReadOnly) return "当前平台不支持 FIVR 电压偏移";
        var okParts = new List<string>();
        var failParts = new List<string>();
        for (int plane = 0; plane < 6; plane++)
        {
            int target = targets is not null && plane < targets.Length ? targets[plane] : Config.GetInt("UV", $"plane{plane}", 0);
            target = Math.Clamp(target, -1000, 1000);
            var cur = ChannelCommands.ReadVoltageOffset(Backend, plane);
            if (cur is null)
            {
                if (targets is not null) failParts.Add($"plane{plane} 读取失败");
                continue;
            }
            if (target == cur.Value)
            {
                if (targets is not null) Config.Set("UV", $"plane{plane}", target, defer: true);
                int sf = SyncPerCoreVoltage(plane, target);
                if (sf > 0) failParts.Add($"plane{plane} 逐核同步失败 {sf} 核");
                continue;
            }
            var back = ChannelCommands.WriteVoltageOffset(Backend, plane, target);
            if (back is not null && Math.Abs(back.Value - target) <= 1)
            {
                Config.Set("UV", $"plane{plane}", back.Value, defer: true);
                okParts.Add($"plane{plane}={back.Value}mV");
                int sf = SyncPerCoreVoltage(plane, back.Value);
                if (sf > 0) failParts.Add($"plane{plane} 逐核同步失败 {sf} 核");
            }
            else
            {
                // 校验不一致或写入失败：回滚到写入前的值，配置保持原设置（与 Python 原版一致）
                if (back is not null)
                {
                    var rb = ChannelCommands.WriteVoltageOffset(Backend, plane, cur.Value);
                    bool rbOk = rb is not null && Math.Abs(rb.Value - cur.Value) <= 1;
                    failParts.Add($"plane{plane} 写入失败（回读 {back.Value}mV，目标 {target}mV，{(rbOk ? "已回滚" : "回滚失败")}）");
                }
                else
                {
                    failParts.Add($"plane{plane} 写入失败");
                }
            }
        }
        if (failParts.Count > 0)
        {
            string fail = $"有 {failParts.Count} 个电压域失败：" + string.Join("；", failParts);
            return okParts.Count > 0 ? "电压偏移部分成功（" + string.Join(" ", okParts) + "）；" + fail : fail;
        }
        if (okParts.Count == 0) return "电压偏移无需修改";
        return "电压偏移已应用并校验通过：" + string.Join(" ", okParts);
    }

    private int SyncPerCoreVoltage(int plane, int mv)
    {
        if (Backend is null || plane is not (0 or 5)) return 0;
        var cpus = plane == 0 ? PCoreCpus() : ECoreCpus();
        int failed = MsrAccess.SyncCoreVoltageOffsets(Backend, cpus, mv);
        if (failed > 0) AppLog.Write($"voltage: plane{plane} per-core sync failed for {failed}/{cpus.Count} cores");
        return failed;
    }

    public string ApplyPowerFromConfig(bool silent = false)
    {
        if (Backend is null) return "驱动未连接";
        var parts = new List<string>();
        bool nopl = Config.GetBool("PL", "nopl", false);
        if (!nopl)
        {
            // 0 = 不控制该项：PL1=0 时连 en1/tau1 一起跳过，PL2=0 时连 en2/tau2 一起跳过，
            // 这样只改 PL4（或其它单项）时不会动到 PL1/PL2，由 BIOS/EC/原厂控制台继续管理。
            double p1 = Config.GetDouble("PL", "pl1", 0);
            double p2 = Config.GetDouble("PL", "pl2", 0);
            double t1 = p1 > 0 ? Config.GetDouble("PL", "tau1_sec", 0) : 0;
            double t2 = p2 > 0 ? Config.GetDouble("PL", "tau2_sec", 0) : 0;
            bool? e1 = p1 > 0 ? Config.GetBool("PL", "en1", true) : null;
            bool? e2 = p2 > 0 ? Config.GetBool("PL", "en2", true) : null;
            double? pl1W = p1 > 0 ? p1 : null;
            double? pl2W = p2 > 0 ? p2 : null;
            double? tau1S = t1 > 0 ? t1 : null;
            double? tau2S = t2 > 0 ? t2 : null;
            if (pl1W is not null || pl2W is not null || tau1S is not null || tau2S is not null || e1 is not null || e2 is not null)
            {
                if (Support("write_pl") && !SettingsReadOnly)
                {
                    var (ok, err) = MsrAccess.WritePowerLimit(Backend,
                        pl1: pl1W, pl2: pl2W, tau1: tau1S, tau2: tau2S, en1: e1, en2: e2);
                    parts.Add(ok ? "PL 已写入" : $"PL 失败: {err}");
                }
            }
            else parts.Add("PL 全为 0（不控制 PL1/PL2）");
        }
        else parts.Add("PL 已跳过(不控制 PL)");

        double pl4 = nopl ? 0 : Config.GetDouble("PL4", "w", 0);
        if (pl4 > 0 && Support("write_pl4") && !SettingsReadOnly)
        {
            var (ok, err) = ChannelCommands.WritePl4(Backend, pl4);
            parts.Add(ok ? $"PL4={pl4:F2}W" : $"PL4 失败: {err}");
        }

        if (Support("write_icc") && !SettingsReadOnly)
        {
            foreach (var (key, _, domain) in MsrAccess.IccFields)
            {
                double amps = Config.GetDouble("ICC", key, 0);
                if (amps <= 0) continue;
                // 与 Python 口径一致：读不到的 domain 不写入（GUI 已隐藏该行），
                // 避免自启应用/一键应用对不存在的域报 status=6 假失败。
                if (ChannelCommands.ReadIccMaxRaw(Backend, domain) is null) continue;
                var (ok, err) = ChannelCommands.WriteIccMax(Backend, domain, amps);
                parts.Add(ok ? $"IccMax[{key}]={amps:F2}A" : $"IccMax 失败: {err}");
            }
        }
        return string.Join("；", parts);
    }

    public string ApplyRatiosFromConfig()
    {
        if (Backend is null) return "驱动未连接";
        var parts = new List<string>();
        var pCores = PCoreCpus();
        var eCores = ECoreCpus();
        string pCsv = Support("write_ratio") && !SettingsReadOnly ? Config.Get("RATIO", "p", "") : "";
        if (pCsv.Length > 0)
        {
            var ratios = pCsv.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out int v) ? v : -1).Where(v => v > 0).ToList();
            if (ratios.Count > 0)
            {
                var res = ChannelCommands.WritePcoreRatios(Backend, Arch, ratios, pCores);
                parts.Add(res.Ok ? "P 倍频已写入" : $"P 倍频写入失败: {res.Error}");
            }
        }
        string eCsv = Support("write_ecore") && !SettingsReadOnly ? Config.Get("RATIO", "e", "") : "";
        if (eCsv.Length > 0)
        {
            var ratios = eCsv.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out int v) ? v : -1).Where(v => v > 0).ToList();
            if (ratios.Count > 0)
            {
                var res = ChannelCommands.WriteEcoreRatios(Backend, ratios, eCores);
                parts.Add(res.Ok ? "E 倍频已写入" : $"E 倍频写入失败: {res.Error}");
            }
        }
        int ringMax = Support("write_ring") && !SettingsReadOnly ? Config.GetInt("RATIO", "ring_max", 0) : 0;
        int ringMin = Support("write_ring") && !SettingsReadOnly ? Config.GetInt("RATIO", "ring_min", 0) : 0;
        if (ringMax > 0 || ringMin > 0)
        {
            var res = ChannelCommands.WriteRing(Backend,
                ringMin > 0 ? ringMin : null, ringMax > 0 ? ringMax : null);
            if (res.Ok)
                parts.Add(ringMin > 0 && ringMax > 0 ? $"Ring={ringMin}..{ringMax}" : $"RingMax={ringMax}");
            else
                parts.Add($"Ring 写入失败: {res.Error}");
        }
        if (Config.HasKey("RATIO", "ringbin") && Support("ringbin_writable") && !SettingsReadOnly)
        {
            bool bin = Config.GetBool("RATIO", "ringbin", false);
            parts.Add(ChannelCommands.SetRingDownBin(Backend, bin) ? "RingBin 已写入" : "RingBin 写入失败（当前通道未开放 Ring Down Bin）");
        }
        return parts.Count == 0 ? "" : string.Join("；", parts);
    }

    private int? _minStateBeforeLock;

    /// <summary>恢复定频前的电源计划“最小处理器状态”，与 Python 版退出语义一致。</summary>
    public void RestorePowerPlan()
    {
        if (_minStateBeforeLock is int value)
        {
            PowerPlan.SetMinState(value);
            AppLog.Write($"power plan min state restored={value}");
            _minStateBeforeLock = null;
        }
    }

    public string ApplySwitchesFromConfig()
    {
        if (Backend is null) return "";
        var parts = new List<string>();
        bool swOk = Support("switches") && !SettingsReadOnly;
        if (swOk && Config.HasKey("SW", "turbo_disable"))
            parts.Add(MsrAccess.SetTurboDisabled(Backend, Config.GetBool("SW", "turbo_disable", false)) ? "Turbo 开关已写入" : "Turbo 开关失败");
        if (swOk && Config.HasKey("SW", "bd_prochot"))
            parts.Add(MsrAccess.SetBdProchot(Backend, Config.GetBool("SW", "bd_prochot", false)) ? "BD PROCHOT 已写入" : "BD PROCHOT 失败");
        if (swOk && Config.HasKey("SW", "cstate"))
            parts.Add(MsrAccess.SetCstateLimit(Backend, Config.GetInt("SW", "cstate", 0)) ? "C-State 已写入" : "C-State 失败");
        if (swOk && (Config.HasKey("SW", "clock_mod") || Config.HasKey("SW", "clockmod") || Config.HasKey("SW", "clock_duty") || Config.HasKey("SW", "duty")))
            parts.Add(MsrAccess.SetClockMod(Backend,
                Config.GetBool("SW", "clock_mod", Config.GetBool("SW", "clockmod", false)),
                Config.GetInt("SW", "clock_duty", Config.GetInt("SW", "duty", 15))) ? "时钟调制已写入" : "时钟调制失败");
        if (Support("write_prochot") && !SettingsReadOnly && Config.HasKey("SW", "prochot_offset"))
            parts.Add(MsrAccess.SetProchotOffset(Backend, Config.GetInt("SW", "prochot_offset", 0)) ? "PROCHOT 偏移已写入" : "PROCHOT 偏移失败");
        if (Support("tj_writable") && !SettingsReadOnly && (Config.HasKey("SW", "tjmax") || Config.HasKey("TEMP", "tjmax")))
        {
            int tj = Config.GetInt("SW", "tjmax", Config.GetInt("TEMP", "tjmax", 0));
            if (tj is >= 50 and <= 110)
            {
                var (ok, actual) = MsrAccess.SetTjmax(Backend, tj);
                parts.Add(ok && actual == tj ? $"TjMax={actual}℃" : $"TjMax 写入失败(回读 {actual})");
            }
        }
        if (Support("write_ratio") && !SettingsReadOnly && Config.HasKey("MULT", "ratio"))
        {
            int mult = Config.GetInt("MULT", "ratio", 0);
            if (mult > 0) parts.Add(MsrAccess.SetPerfCtl(Backend, mult) ? $"PERF_CTL={mult}x" : "PERF_CTL 失败");
        }
        return parts.Count == 0 ? "" : string.Join("；", parts);
    }

    public string ApplyHwpFromConfig()
    {
        // 与 PL「不控制 PL」一致：开关打开时整个 HWP / Speed Shift / EPP 模块交由系统控制，不写任何寄存器
        if (Config.GetBool("HWP", "nohwp", false)) return "";
        if (Backend is null || !HasHwp || SettingsReadOnly) return "";
        var parts = new List<string>();
        int cpuCount = Sampler?.CpuCount ?? Environment.ProcessorCount;
        bool hwpOk = Support("write_hwp");
        bool epbOk = Support("epb") && Support("write_epb");
        bool swOk = Support("switches");
        if (hwpOk && (Config.HasKey("HWP", "hwp_en") || Config.HasKey("HWP", "enable")))
        {
            bool enabled = Config.GetBool("HWP", "hwp_en", Config.GetBool("HWP", "enable", false));
            parts.Add(MsrAccess.SetHwpEnabled(Backend, enabled) ? $"HWP={enabled}" : "HWP 启停失败");
        }
        if (hwpOk && (Config.HasKey("HWP", "hwp_min") || Config.HasKey("HWP", "hwp_max")))
        {
            var failed = MsrAccess.WriteHwpRequest(Backend,
                hmin: Config.HasKey("HWP", "hwp_min") ? Config.GetInt("HWP", "hwp_min", 8) : null,
                hmax: Config.HasKey("HWP", "hwp_max") ? Config.GetInt("HWP", "hwp_max", 80) : null,
                cpuCount: cpuCount);
            parts.Add(failed.Count == 0 ? "HWP 范围已写入" : $"HWP 范围失败 {failed.Count} 核");
        }
        int epp = Config.GetInt("HWP", "epp", -1);
        if (hwpOk && epp >= 0 && epp <= 255)
        {
            if (!MsrAccess.WriteEpp(Backend, epp, Sampler?.CpuCount ?? Environment.ProcessorCount)) parts.Add("EPP 写入失败");
        }
        if (hwpOk && Config.GetBool("HWP", "lock", false))
        {
            int pValue = Config.GetInt("HWP", "lock_p", 0);
            int eValue = Config.GetInt("HWP", "lock_e", 0);
            var pIdx = Sampler?.PIndices ?? Enumerable.Range(0, Environment.ProcessorCount).ToList();
            var eIdx = Sampler?.EIndices ?? new List<int>();
            // UI/旧 Python 配置存的是倍频；HWP Min/Max/Desired 存的是能力位 level，需要按最高睿频差值换算。
            var cap = MsrAccess.ReadHwpCapability(Backend);
            var pRatios = MsrAccess.ReadTurboRatios(Backend, Arch);
            var eRatios = MsrAccess.ReadEcoreRatios(Backend);
            int pMax = pRatios is { Count: > 0 } ? pRatios.Max() : 0;
            int eMax = eRatios is { Count: > 0 } ? eRatios.Max() : 0;
            // 与 Python _ratio_to_hwp_level 一致：用硬件自报 highest ↔ 单核最大倍频端点反推比例因子，
            // 通用各代（传统 100MHz/级、Alder/Raptor P 核约 127MHz/级、MTL 约 125MHz/级）。
            if (cap is not null)
            {
                int pH = pIdx.Count > 0 ? (MsrAccess.ReadHwpCapability(Backend, pIdx[0])?.Highest ?? 0) : 0;
                int eH = eIdx.Count > 0 ? (MsrAccess.ReadHwpCapability(Backend, eIdx[0])?.Highest ?? 0) : 0;
                if (pValue > 0 && pH > 0 && pMax > 0)
                    pValue = Math.Clamp((int)Math.Round(pValue * (double)pH / pMax, MidpointRounding.AwayFromZero), 0, 255);
                if (eValue > 0 && eH > 0 && eMax > 0)
                    eValue = Math.Clamp((int)Math.Round(eValue * (double)eH / eMax, MidpointRounding.AwayFromZero), 0, 255);
                if (pH > 0) pValue = Math.Min(pValue, pH);
                if (eH > 0) eValue = Math.Min(eValue, eH);
            }
            var (failed, wrote) = MsrAccess.WriteHwpLock(Backend, pValue, eValue, pIdx, eIdx);
            if (wrote) parts.Add(failed.Count == 0 ? $"HWP 定频 P={pValue} E={eValue}" : $"HWP 定频失败核: {string.Join(",", failed)}");
        }
        if (epbOk && Config.HasKey("HWP", "epb"))
        {
            int epb = Config.GetInt("HWP", "epb", 0);
            parts.Add(MsrAccess.SetEpb(Backend, epb) ? $"EPB={epb}" : "EPB 失败");
        }
        if (hwpOk && Config.GetBool("HWP", "lock_plan", false))
        {
            int? before = PowerPlan.GetMinState();
            if (_minStateBeforeLock is null && before is not null && before.Value < 100) _minStateBeforeLock = before;
            parts.Add(PowerPlan.SetMinState(100) ? "电源计划最小状态=100%" : "电源计划设置失败");
        }
        if (swOk && (Config.HasKey("HWP", "c1e") || Config.HasKey("HWP", "speedstep")))
        {
            bool okC = MsrAccess.SetC1e(Backend, Config.GetBool("HWP", "c1e", false));
            bool okS = MsrAccess.SetSpeedStep(Backend, Config.GetBool("HWP", "speedstep", true));
            parts.Add(okC && okS ? "C1E/SpeedStep 已写入" : "C1E/SpeedStep 失败");
        }
        return parts.Count == 0 ? "" : string.Join("；", parts);
    }

    public string ApplyVfFromConfig()
    {
        if (Backend is null || !Support("write_vf") || SettingsReadOnly) return "";
        var parts = new List<string>();
        // 同时兼容 Python 版配置格式 VF/domain{d} = "index:mv index:mv" 与旧版 d{d}_i{index}
        for (int domain = 0; domain < 6; domain++)
        {
            var targets = new SortedDictionary<int, int>();
            string packed = Config.Get("VF", $"domain{domain}", "");
            foreach (var token in packed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int sep = token.IndexOf(':');
                if (sep <= 0) continue;
                if (int.TryParse(token[..sep], out int idx) && int.TryParse(token[(sep + 1)..], out int val))
                    targets[idx] = val;
            }
            for (int index = 0; index < 11; index++)
            {
                string key = $"d{domain}_i{index}";
                if (Config.HasKey("VF", key)) targets[index] = Config.GetInt("VF", key, 0);
            }
            foreach (var (index, mv) in targets)
            {
                if (!HasEcores && domain == 5) continue;
                var got = ChannelCommands.WriteVfPoint(Backend, domain, index, mv);
                parts.Add(got is not null && Math.Abs(got.Value - mv) <= 1 ? $"VF[{domain},{index}]={got}mV" : $"VF[{domain},{index}] 失败");
            }
        }
        return string.Join("；", parts);
    }

    /// <summary>应用全部设置（PL / PL4 / ICC / 倍频 / HWP / FIVR / VF）。
    /// 每个阶段单独持锁，阶段间让出 Gate；若用户正在 OC Mailbox 页读写，则先等用户操作完成，
    /// 避免启动自动应用长期占住锁导致 OC Mailbox 页面打开后长时间读不出数据。</summary>
    /// <summary>启动自动应用 MMIO 功耗墙：仅当配置里已开启 MMIO 实验写入且 InpOutX64 驱动已加载时才写入，否则自动跳过。</summary>
    public string ApplyMmioFromConfig()
    {
        if (!Config.GetBool("UI", "mmio_exp", false) || !InpOut.IsOpen) return "";
        double p1 = Config.GetDouble("MMIO", "pl1", 0);
        double p2 = Config.GetDouble("MMIO", "pl2", 0);
        double t1 = Config.GetDouble("MMIO", "tau1", 0);
        double t2 = Config.GetDouble("MMIO", "tau2", 0);
        if (p1 <= 0 && p2 <= 0 && t1 <= 0 && t2 <= 0) return "";
        var (ok, err) = MsrAccess.WriteMmioPowerLimit(InpOut, p1, p2, t1, t2);
        return ok ? "MMIO 已写入" : $"MMIO 失败: {err}";
    }

    public string ApplyAllFromConfig(bool silent = true)
    {
        lock (Gate)
        {
            if (Backend is null) return "驱动未连接，无法应用";
        }
        T Phase<T>(Func<T> fn)
        {
            for (int i = 0; i < 600 && UserMailboxBusy; i++) Thread.Sleep(5);
            lock (Gate) return fn();
        }
        var parts = new List<string>();
        parts.Add(Phase(() => ApplyPowerFromConfig(silent)));
        Thread.Sleep(1);
        var mmio = Phase(ApplyMmioFromConfig); if (mmio.Length > 0) parts.Add(mmio);
        Thread.Sleep(1);
        var ratio = Phase(ApplyRatiosFromConfig); if (ratio.Length > 0) parts.Add(ratio);
        Thread.Sleep(1);
        var hwp = Phase(ApplyHwpFromConfig); if (hwp.Length > 0) parts.Add(hwp);
        Thread.Sleep(1);
        var sw = Phase(ApplySwitchesFromConfig); if (sw.Length > 0) parts.Add(sw);
        Thread.Sleep(1);
        parts.Add(Phase(() => ApplyVoltageFromConfig(silent)));
        Thread.Sleep(1);
        var vf = Phase(ApplyVfFromConfig); if (vf.Length > 0) parts.Add(vf);
        Thread.Sleep(1);
        var ocmb = Phase(ApplyOcmbFromConfig); if (ocmb.Length > 0) parts.Add(ocmb);
        string summary = string.Join("；", parts.Where(p => p.Length > 0));
        AppLog.Write("apply-all: " + summary);
        return summary;
    }

    public string ApplyAllAndUnload()
    {
        var summary = Backend is not null ? ApplyAllFromConfig(silent: true) : "驱动未连接";
        lock (Gate)
        {
            try { Backend?.Dispose(); } catch { }
            Backend = null; Sampler = null;
            BackendName = "未连接";
        }
        var (ok, msg) = WinRing0Backend.RemoveService();
        AppLog.Write($"apply-unload ok={ok} {msg}");
        BackendChanged?.Invoke();
        return ok ? $"已应用并卸载驱动：{summary}" : $"已应用，但卸载驱动失败：{msg}";
    }
}

internal static class IniFileExtensions
{
    public static bool HasKey(this IniFile ini, string section, string key) =>
        ini.Get(section, key, "\u0001__missing__") != "\u0001__missing__";

    public static IEnumerable<string> Keys(this IniFile ini, string section)
    {
        // 通过反射访问私有字段不必要：逐项尝试常用键不如直接暴露；此处借助保存前的枚举
        return ini.EnumerateKeys(section);
    }
}