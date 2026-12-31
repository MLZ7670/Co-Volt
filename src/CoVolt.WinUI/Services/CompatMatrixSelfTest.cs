using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using CoVolt.WinUI.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI;

/// <summary>仅 --selftest --compat=目录 时运行：注入不同通道/平台能力，离屏渲染真实 WinUI 页面截图。</summary>
public sealed partial class MainWindow
{
    private sealed class CompatBackend : MsrBackendBase
    {
        private readonly ChannelKind _kind;
        private readonly bool _ocmb;
        public CompatBackend(ChannelKind kind, bool ocmb, string name)
        {
            _kind = kind; _ocmb = ocmb; Name = name;
        }
        public override string Name { get; }
        public override ChannelKind Kind => _kind;
        public override bool IsOcmb => _ocmb;
        public HashSet<uint>? FailIccDomains;
        // 非 Ocmb 通道（WinRing0 / PawnIO）通过 MSR 0x150 FIVR 邮箱执行 0x16/0x17：
        // 写 0x150 = 发送邮箱命令，随后读 0x150 = 取回完成响应（高 32 位 status，低 32 位 outData）。
        private (bool Has, uint OutData, byte Status) _fivrResp;

        public override ulong? Read(uint msr)
        {
            if (msr == MsrRegisters.FIVR && _fivrResp.Has)
            {
                var r = _fivrResp;
                _fivrResp = default;
                return ((ulong)r.Status << 32) | r.OutData;
            }
            return 0;
        }
        public override bool Write(uint msr, ulong value)
        {
            if (msr == MsrRegisters.FIVR)
            {
                uint ifce = (uint)(value >> 32);
                var r = MailboxCommand((byte)(ifce & 0xFF), (byte)((ifce >> 8) & 0xFF),
                    (byte)((ifce >> 16) & 0xFF), (uint)(value & 0xFFFFFFFF));
                _fivrResp = (r.Ok, r.OutData, r.Status);
            }
            return true;
        }
        public override (bool Ok, uint OutData, byte Status) MailboxCommand(uint cmd, uint p1, uint p2, uint data)
        {
            if (cmd == 0x16) // GET_ICCMAX
            {
                if (FailIccDomains is not null && FailIccDomains.Contains(p1)) return (false, 0, 0xFF);
                return (true, p1 == 0 ? 1024u : 120u, 0); // 256A / 30A
            }
            if (cmd == 0x17) // SET_ICCMAX：不存在/不开放的 domain 返回拒绝码 6
            {
                if (FailIccDomains is not null && FailIccDomains.Contains(p1)) return (false, 0, 6);
                return (true, 0, 0);
            }
            return (true, 0, 0);
        }
    }

    private sealed class CompatScene
    {
        public string Id = "", Title = "", BackendName = "", Arch = "raptorlake";
        public int Generation = 13;
        public ChannelKind Kind;
        public bool Ocmb, Amd, FivrArch, HwpArch, HasEcores = true, HasIgpu = true;
        public Dictionary<string, bool> Caps = new();
    }

    private static Dictionary<string, bool> CompatCaps(
        bool switches, bool hwpReadable, bool hwp, bool epb, bool readPl, bool fivr,
        bool readRatio, bool limitReadable, bool readRing, bool readPl4, bool icc, bool vf,
        bool wRatio, bool wRing, bool wProchot, bool wPl4, bool wEcore, bool tjWritable,
        bool ringbinWritable, bool ocmb, bool mmio, bool ecore)
    {
        var s = new Dictionary<string, bool>
        {
            ["switches"] = switches, ["hwp_readable"] = hwpReadable, ["hwp"] = hwp, ["epb"] = epb,
            ["read_pl"] = readPl, ["fivr"] = fivr, ["read_ratio"] = readRatio,
            ["limit_readable"] = limitReadable, ["read_ring"] = readRing, ["read_pl4"] = readPl4,
            ["icc"] = icc, ["vf"] = vf,
            ["write_ratio"] = wRatio, ["write_ring"] = wRing, ["write_prochot"] = wProchot,
            ["write_pl4"] = wPl4, ["write_ecore"] = wEcore,
            ["write_pl"] = wRatio, ["write_hwp"] = wRatio, ["write_epb"] = epb && wRatio,
            ["write_vf"] = vf && wRatio, ["write_icc"] = icc && wRatio,
            ["tj_writable"] = tjWritable, ["ringbin_writable"] = ringbinWritable,
            ["pl"] = readPl, ["pl4"] = wPl4, ["ratio"] = readRatio || ocmb,
            ["tjmax"] = tjWritable, ["ringbin"] = ringbinWritable,
            ["ecore"] = ecore, ["mmio"] = mmio, ["oc"] = true,
        };
        return s;
    }

    private static List<CompatScene> CompatScenes()
    {
        // 场景 1：本机 iocbios2 实测能力（见 dist/logs/Co-Volt-startup.log 21:49:59 support 行）
        var ioc = CompatCaps(true, true, true, false, true, true, true, true, true, true, true, true,
            true, true, true, true, true, false, false, true, true, true);
        // 场景 2：IPF 与 iocbios2 同样走 OCMB，但 IPF 不开放 PL4 / Ring Down Bin
        var ipf = new Dictionary<string, bool>(ioc) { ["read_pl4"] = false, ["write_pl4"] = false, ["pl4"] = false };
        // 场景 3：WinRing0 全读写能力（含 EPB / TjMax / Ring Down Bin）
        var wr0 = CompatCaps(true, true, true, true, true, true, true, true, true, true, true, true,
            true, true, true, true, true, true, true, false, true, true);
        // 场景 4：PawnIO 读不到 0x64F / 0x774 且写 MSR 被拒：读能力决定显示，写能力决定置灰
        var pawn = CompatCaps(false, false, true, false, true, true, true, false, true, true, true, false,
            false, false, false, false, false, false, false, false, true, true);
        // 场景 5：3 代 Ivy Bridge（无 FIVR / 无 PL4 / 无 E 核 / 无核显 / 无 HWP，PERF_CTL 倍频显示）
        var ivy = CompatCaps(true, false, false, true, true, false, true, true, false, false, false, false,
            true, false, true, false, false, true, false, false, false, false);
        // 场景 6：AMD 平台（全部不支持，监测页显示说明但保留表格）
        var amd = new Dictionary<string, bool>();
        foreach (var k in new[] { "switches", "hwp", "hwp_readable", "epb", "write_ratio", "write_ring",
                 "write_prochot", "write_pl4", "write_ecore", "icc", "vf", "tj_writable",
                 "ringbin_writable", "read_pl", "read_pl4", "read_ratio", "read_ring",
                 "limit_readable", "fivr", "pl", "pl4", "ratio", "tjmax", "ringbin", "mmio" })
            amd[k] = false;
        amd["oc"] = true;
        return new List<CompatScene>
        {
            new() { Id="01_iocbios2_RaptorLake", Title="iocbios2 · 13代 Raptor Lake 16P+16E（本机实测）",
                Kind=ChannelKind.Iocbios2, Ocmb=true, Arch="raptorlake", Generation=13,
                FivrArch=true, HwpArch=true, HasEcores=true, HasIgpu=true, BackendName="Co-Volt iocbios2", Caps=ioc },
            new() { Id="02_IPF_RaptorLake", Title="IPF · 13代 Raptor Lake（OCMB，PL4/RingDownBin 未开放）",
                Kind=ChannelKind.Ipf, Ocmb=true, Arch="raptorlake", Generation=13,
                FivrArch=true, HwpArch=true, HasEcores=true, HasIgpu=true, BackendName="Co-Volt IPF", Caps=ipf },
            new() { Id="03_WinRing0_RaptorLake", Title="WinRing0 · 13代 Raptor Lake（全读写）",
                Kind=ChannelKind.WinRing0, Ocmb=false, Arch="raptorlake", Generation=13,
                FivrArch=true, HwpArch=true, HasEcores=true, HasIgpu=true, BackendName="Co-Volt WinRing0", Caps=wr0 },
            new() { Id="04_PawnIO_RaptorLake", Title="PawnIO · 13代 Raptor Lake（可读不可写）",
                Kind=ChannelKind.PawnIO, Ocmb=false, Arch="raptorlake", Generation=13,
                FivrArch=true, HwpArch=true, HasEcores=true, HasIgpu=true, BackendName="PawnIO", Caps=pawn },
            new() { Id="05_WinRing0_IvyBridge", Title="WinRing0 · 3代 Ivy Bridge（无FIVR/无E核/无核显）",
                Kind=ChannelKind.WinRing0, Ocmb=false, Arch="ivybridge", Generation=3,
                FivrArch=false, HwpArch=false, HasEcores=false, HasIgpu=false, BackendName="Co-Volt WinRing0", Caps=ivy },
            new() { Id="06_WinRing0_AMD", Title="WinRing0 · AMD Ryzen（平台不支持 Intel MSR）",
                Kind=ChannelKind.WinRing0, Ocmb=false, Arch="amd", Generation=0, Amd=true,
                FivrArch=false, HwpArch=false, HasEcores=false, HasIgpu=false, BackendName="Co-Volt WinRing0", Caps=amd },
        };
    }

    private static void VerifySharedConfigAcrossChannels()
    {
        // 一份配置跨通道共享：在任意通道保存的调校值，切换通道后仍读取同一套值，
        // 不支持项由当前通道能力门控跳过，不按通道拆分配置。
        var f = new CoVolt.Core.Config.IniFile();
        f.Set("PL", "pl1", 130, defer: true);
        f.Set("HWP", "epb", 0, defer: true);
        f.Set("UI", "backend", "winring0", defer: true);
        if (f.Get("PL", "pl1") != "130" || f.Get("HWP", "epb") != "0" ||
            f.Get("UI", "backend") != "winring0")
            throw new InvalidOperationException("shared config read failed");
        f.Set("UI", "backend", "iocbios2", defer: true);
        if (f.Get("PL", "pl1") != "130" || f.Get("HWP", "epb") != "0")
            throw new InvalidOperationException("config lost after channel switch");
        // 兼容历史按通道分节配置：合并回全局节，避免升级后读不到旧调校值
        var legacy = new CoVolt.Core.Config.IniFile();
        legacy.Set("WinRing0.PL", "pl1", 125, defer: true);
        legacy.Set("Iocbios2.PL", "pl2", 140, defer: true);
        legacy.MigrateScopedToBase();
        if (legacy.Get("PL", "pl1") != "125" || legacy.Get("PL", "pl2") != "140" ||
            legacy.HasSection("WinRing0.PL") || legacy.HasSection("Iocbios2.PL"))
            throw new InvalidOperationException("scoped config migration failed");
    }

    private async Task RunCompatMatrixAsync(string dir)
    {
        VerifySharedConfigAcrossChannels();
        Directory.CreateDirectory(dir);
        // 自检前段做过暗色主题切换，这里恢复浅色基准，避免与纯色窗口底形成白字白底
        ThemeService.SetPreviewOverride("light", null, null);
        ThemeService.Apply(null);
        Root.Background = ThemeService.Brush("WindowSolidBrush");
        await Task.Delay(200);
        var scenes = CompatScenes();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("scene,title,nav_vf,nav_ocmb,power_read_pl,power_pl4,hwp_card,icc_card,sw_card,voltage_fivr,voltage_gt,vf_card,amd_note");
        foreach (var sc in scenes)
        {
            var backend = new CompatBackend(sc.Kind, sc.Ocmb, sc.BackendName);
            if (sc.Id.StartsWith("01_iocbios2")) backend.FailIccDomains = new HashSet<uint> { 2, 3, 4, 5 };
            _state.SelfTestApplyPlatform(sc.Arch, sc.Generation, sc.FivrArch, sc.HwpArch, sc.Amd,
                backend, sc.BackendName, sc.Caps, sc.HasEcores, sc.HasIgpu);
            _state.ReadCurrentEffectiveValues("compat-" + sc.Id);
            try
            {
                ApplyNavVisibility();
                bool navVf = false, navOcmb = false;
                foreach (var item in Nav.MenuItems)
                    if (item is NavigationViewItem nvi && nvi.Tag is string t)
                    {
                        if (t == "4") navVf = nvi.Visibility == Visibility.Visible;
                        if (t == "5") navOcmb = nvi.Visibility == Visibility.Visible;
                    }
                AppLog.Write($"compat scene {sc.Id} nav_vf={navVf} nav_ocmb={navOcmb}");
                foreach (int idx in new[] { 0, 1, 2, 3 })
                {
                    NavigateTo(idx, animate: false);
                    try { CurrentPage?.OnBackendChanged(); } catch (Exception ex) { AppLog.Write($"compat {sc.Id} p{idx} backend: {ex.Message}"); }
                    try { CurrentPage?.OnShow(); } catch (Exception ex) { AppLog.Write($"compat {sc.Id} p{idx} show: {ex.Message}"); }
                    Root.UpdateLayout();
                    await Task.Delay(160);
                    if (sc.Id.StartsWith("01_iocbios2") && idx == 3)
                    {
                        // 验证「应用 IccMax」与「自启应用」不再向隐藏的不可用 domain 发 0x17
                        var applyIcc = typeof(PowerPage).GetMethod("ApplyIcc",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        applyIcc?.Invoke(CurrentPage, null);
                        var stField = typeof(PowerPage).GetField("_iccStatus",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        string text = (stField?.GetValue(CurrentPage) as TextBlock)?.Text ?? "";
                        AppLog.Write($"compat icc apply: {text}");
                        string auto = _state.ApplyPowerFromConfig(silent: true);
                        AppLog.Write($"compat icc autoapply: {auto}");
                        static double MaxOf(object page, string field)
                        {
                            var f = typeof(PowerPage).GetField(field,
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            return (f?.GetValue(page) as NumericBox)?.Maximum ?? -1;
                        }
                        AppLog.Write($"compat pl ranges: PL1={MaxOf(CurrentPage!, "_pl1"):F2} PL2={MaxOf(CurrentPage!, "_pl2"):F2} " +
                                     $"PL4={MaxOf(CurrentPage!, "_pl4"):F2} Tau1={MaxOf(CurrentPage!, "_tau1"):F2} Tau2={MaxOf(CurrentPage!, "_tau2"):F2}");
                        // 验证 0 = 自动（不控制）：PL1/PL2/Tau 全 0 时只写 PL4
                        var cfg = _state.Config;
                        cfg.Set("PL", "pl1", 0, defer: true);
                        cfg.Set("PL", "pl2", 0, defer: true);
                        cfg.Set("PL", "tau1_sec", 0, defer: true);
                        cfg.Set("PL", "tau2_sec", 0, defer: true);
                        cfg.Set("PL4", "w", 125, defer: true);
                        AppLog.Write("compat pl zero=auto: " + _state.ApplyPowerFromConfig(silent: true));
                    }
                    await RenderToPngAsync(Path.Combine(dir, $"{sc.Id}_{idx:D2}_{PageTypes[idx].Name}.png"));
                }
                sb.AppendLine(string.Join(",", sc.Id, $"\"{sc.Title}\"", navVf ? 1 : 0, navOcmb ? 1 : 0,
                    sc.Caps.GetValueOrDefault("read_pl") ? 1 : 0, sc.Caps.GetValueOrDefault("read_pl4") ? 1 : 0,
                    sc.Caps.GetValueOrDefault("hwp") || sc.Caps.GetValueOrDefault("epb") || sc.Caps.GetValueOrDefault("switches") ? 1 : 0,
                    sc.Caps.GetValueOrDefault("icc") ? 1 : 0,
                    sc.Caps.GetValueOrDefault("switches") || sc.Caps.GetValueOrDefault("write_prochot") || !sc.Amd ? 1 : 0,
                    _state.FivrVisible ? 1 : 0, sc.HasIgpu ? 1 : 0, sc.Caps.GetValueOrDefault("vf") ? 1 : 0,
                    sc.Amd ? 1 : 0));
                AppLog.Write($"compat scene {sc.Id} done");
            }
            catch (Exception ex) { AppLog.Write($"compat scene {sc.Id} error: {ex}"); }
        }
        File.WriteAllText(Path.Combine(dir, "compat_matrix.csv"), sb.ToString(), new System.Text.UTF8Encoding(false));
        AppLog.Write("compat matrix done dir=" + dir + " scenes=" + scenes.Count);
    }
}
