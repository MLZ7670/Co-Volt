using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Hardware;
using CoVolt.Core.Interop;
using CoVolt.WinUI.Services;
using CoVolt.WinUI.Views;
using Microsoft.UI.Xaml;

namespace CoVolt.WinUI;

/// <summary>仅 --selftest --compat=目录 时运行：按真实 SMBIOS 字段与 CPU 名称注入多品牌/多型号/多代 CPU，离屏渲染真实 WinUI 页面。</summary>
public sealed partial class MainWindow
{
    private sealed class BrandScene
    {
        public string Id = "", Brand = "", Model = "", Cpu = "", Arch = "raptorlake", ArchLabel = "", BackendName = "";
        public int Generation = 13;
        public ChannelKind Kind = ChannelKind.Iocbios2;
        public bool Ocmb = true, Amd, FivrArch = true, HwpArch = true, HasEcores = true, HasIgpu = true;
        public string CapProfile = "ioc", Manufacturer = "", Product = "", Family = "", Version = "", Sku = "", OemModel = "";
        public string Board = "", Bios = "American Megatrends", Microcode = "0x12F";
        public int Cores = 16, Threads = 24, MemoryGb = 32, MemSpeed = 5600;
        public string Gpu = "NVIDIA GeForce RTX 4060 Laptop GPU", ExpectedLogo = "";
    }

    private static BrandScene Bs(string id, string brand, string manufacturer, string model, string cpu,
        string arch, int gen, string archLabel, string profile, string expectedLogo,
        int cores, int threads, ChannelKind kind = ChannelKind.Iocbios2, bool ocmb = true,
        bool fivr = true, bool hwp = true, bool ecores = true, bool igpu = true, bool amd = false,
        string? product = null, string? family = null, string? version = null, string? sku = null,
        string? oemModel = null, string? board = null, string gpu = "NVIDIA GeForce RTX 4060 Laptop GPU")
    {
        return new BrandScene
        {
            Id = id, Brand = brand, Manufacturer = manufacturer, Model = model, Cpu = cpu,
            Arch = arch, Generation = gen, ArchLabel = archLabel, CapProfile = profile,
            ExpectedLogo = expectedLogo, Cores = cores, Threads = threads,
            Kind = kind, Ocmb = ocmb, FivrArch = fivr, HwpArch = hwp, HasEcores = ecores, HasIgpu = igpu,
            Amd = amd, Product = product ?? model, Family = family ?? "", Version = version ?? "",
            Sku = sku ?? "", OemModel = oemModel ?? "", Board = board ?? $"{manufacturer} {model}",
            Gpu = gpu,
            BackendName = profile == "ipf" ? "Co-Volt IPF"
                : profile == "wr0" || profile == "amd" || profile.StartsWith("old") ? "Co-Volt WinRing0"
                : profile == "pawn" ? "PawnIO" : "Co-Volt iocbios2",
        };
    }

    private static List<BrandScene> BrandScenes()
    {
        const string i9_14900HX = "13th Gen Intel(R) Core(TM) i9-14900HX";
        return new List<BrandScene>
        {
            Bs("01_Lenovo_Legion_Y9000P_i9_14900HX", "联想 Legion", "LENOVO",
                "Legion Y9000P IRX9", i9_14900HX, "raptorlake", 14, "Raptor Lake Refresh", "ioc",
                "Legion.png", 24, 32, product: "Legion Y9000P IRX9", board: "LENOVO Legion Y9000P",
                gpu: "NVIDIA GeForce RTX 4070 Laptop GPU"),
            Bs("02_Lenovo_ThinkBook_16p_i7_12700H", "联想 ThinkBook", "LENOVO",
                "ThinkBook 16p G4 ARX", "12th Gen Intel(R) Core(TM) i7-12700H", "alderlake", 12,
                "Alder Lake", "ipf", "ThinkBook.png", 14, 20, kind: ChannelKind.Ipf,
                gpu: "NVIDIA GeForce RTX 3060 Laptop GPU"),
            Bs("03_Lenovo_ThinkPad_T430_i7_3520M", "联想 ThinkPad", "LENOVO",
                "ThinkPad T430", "Intel(R) Core(TM) i7-3520M CPU @ 2.90GHz", "ivybridge", 3,
                "Ivy Bridge", "old3", "ThinkPad.png", 2, 4, ocmb: false, fivr: false, hwp: false,
                ecores: false, gpu: "Intel(R) HD Graphics 4000"),
            Bs("04_ASUS_ROG_G16_i9_13980HX", "华硕 ROG", "ASUSTeK COMPUTER INC.",
                "ROG Zephyrus G16 GU605", "13th Gen Intel(R) Core(TM) i9-13980HX", "raptorlake", 13,
                "Raptor Lake", "ioc", "ROG_Eyes_Red.png", 24, 32, product: "ROG Zephyrus G16 GU605",
                board: "ASUSTeK GU605", gpu: "NVIDIA GeForce RTX 4080 Laptop GPU"),
            Bs("05_ASUS_Tianxuan4_i7_13620H", "华硕 天选", "ASUSTeK COMPUTER INC.",
                "天选 4 FA507", "13th Gen Intel(R) Core(TM) i7-13620H", "raptorlake", 13,
                "Raptor Lake", "ipf", "天选Tianxuan.png", 10, 16, kind: ChannelKind.Ipf),
            Bs("06_ASUS_TUF_A15_R7_7840HS", "华硕 TUF · AMD", "ASUSTeK COMPUTER INC.",
                "TUF Gaming A15 FA507", "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", "amd", 0,
                "Phoenix Point", "amd", "TUF_Gaming.png", 8, 16, kind: ChannelKind.WinRing0,
                ocmb: false, fivr: false, hwp: false, ecores: false, amd: true,
                gpu: "NVIDIA GeForce RTX 4060 Laptop GPU + AMD Radeon 780M Graphics"),
            Bs("07_HP_OMEN_16_i7_14700HX", "惠普 OMEN", "HP",
                "OMEN 16-wf0xxx", "13th Gen Intel(R) Core(TM) i7-14700HX", "raptorlake", 14,
                "Raptor Lake Refresh", "wr0", "OMEN.png", 20, 28, kind: ChannelKind.WinRing0, ocmb: false),
            Bs("08_HP_Victus_i5_13500H", "惠普 光影精灵", "HP",
                "Victus 16-r0xxx", "13th Gen Intel(R) Core(TM) i5-13500H", "raptorlake", 13,
                "Raptor Lake", "pawn", "Victus_Gaming.png", 12, 16, kind: ChannelKind.PawnIO,
                ocmb: false, gpu: "NVIDIA GeForce RTX 4050 Laptop GPU"),
            Bs("09_HP_ProDesk_i5_12500", "惠普 主标回退", "HP",
                "HP ProDesk 400 G9", "12th Gen Intel(R) Core(TM) i5-12500", "alderlake", 12,
                "Alder Lake", "wr0", "HP_Fries.png", 6, 12, kind: ChannelKind.WinRing0, ocmb: false,
                gpu: "Intel(R) UHD Graphics 770"),
            Bs("10_Dell_Alienware_m18_i9_14900HX", "戴尔 Alienware", "Dell Inc.",
                "Alienware m18 R2", i9_14900HX, "raptorlake", 14, "Raptor Lake Refresh", "ioc",
                "Alienware.png", 24, 32, product: "Alienware m18 R2", board: "Dell Inc. Alienware m18 R2",
                gpu: "NVIDIA GeForce RTX 4090 Laptop GPU"),
            Bs("11_Dell_XPS_15_i7_13700H", "戴尔 XPS", "Dell Inc.",
                "XPS 9530", "13th Gen Intel(R) Core(TM) i7-13700H", "raptorlake", 13,
                "Raptor Lake", "ipf", "XPS.png", 14, 20, kind: ChannelKind.Ipf,
                gpu: "NVIDIA GeForce RTX 4070 Laptop GPU"),
            Bs("12_Acer_Predator_Helios_i7_12700H", "宏碁 掠夺者", "Acer",
                "Predator PH315-55", "12th Gen Intel(R) Core(TM) i7-12700H", "alderlake", 12,
                "Alder Lake", "wr0", "Predator.png", 14, 20, kind: ChannelKind.WinRing0, ocmb: false),
            Bs("13_MSI_Raider_GE78_i9_13980HX", "微星 主标", "Micro-Star International Co., Ltd.",
                "Raider GE78 HX 13V", "13th Gen Intel(R) Core(TM) i9-13980HX", "raptorlake", 13,
                "Raptor Lake", "ioc", "MSI.png", 24, 32, product: "Raider GE78 HX 13V",
                gpu: "NVIDIA GeForce RTX 4080 Laptop GPU"),
            Bs("14_Huawei_MateBook_XPro_U9_185H", "华为 MateBook", "HUAWEI",
                "MateBook X Pro", "Intel(R) Core(TM) Ultra 9 185H", "meteorlake", 14,
                "Meteor Lake", "mtl", "MateBook.png", 16, 22, gpu: "Intel(R) Arc(TM) Graphics"),
            Bs("15_Honor_MagicBook14_i5_12500H", "荣耀 MagicBook", "HONOR",
                "MagicBook V 14", "12th Gen Intel(R) Core(TM) i5-12500H", "alderlake", 12,
                "Alder Lake", "ipf", "MagicBook.png", 12, 16, kind: ChannelKind.Ipf,
                gpu: "Intel(R) Iris(R) Xe Graphics"),
            Bs("16_Xiaomi_RedmiG_Pro_i7_12650H", "小米 Redmi", "Xiaomi",
                "RedmiG Pro 2022", "12th Gen Intel(R) Core(TM) i7-12650H", "alderlake", 12,
                "Alder Lake", "wr0", "Redmi.png", 10, 16, kind: ChannelKind.WinRing0, ocmb: false),
            Bs("17_Hasee_Z7_i7_11800H", "神舟 主标回退", "HASEE",
                "战神 Z7", "11th Gen Intel(R) Core(TM) i7-11800H @ 2.30GHz", "tigerlake", 11,
                "Tiger Lake", "pawn", "Hasee.png", 8, 16, kind: ChannelKind.PawnIO,
                ocmb: false, ecores: false),
            Bs("18_Mechrevo_JiaoLong16_R9_7945HX", "机械革命 · AMD", "MECHREVO",
                "蛟龙 16", "AMD Ryzen 9 7945HX with Radeon Graphics", "amd", 0,
                "Dragon Range", "amd", "Mechrevo.png", 16, 32, kind: ChannelKind.WinRing0,
                ocmb: false, fivr: false, hwp: false, ecores: false, amd: true),
            Bs("19_Microsoft_Surface6_U7_165H", "微软 Surface", "Microsoft Corporation",
                "Surface Laptop 6", "Intel(R) Core(TM) Ultra 7 165H", "meteorlake", 14,
                "Meteor Lake", "mtl", "Surface.png", 14, 18, gpu: "Intel(R) Arc(TM) Graphics"),
            Bs("20_Lenovo_Y510p_i7_4700MQ", "联想 主标回退", "LENOVO",
                "Y510p", "Intel(R) Core(TM) i7-4700MQ CPU @ 2.40GHz", "haswell", 4,
                "Haswell", "old4", "Lenovo.png", 4, 8, ocmb: false, hwp: false,
                ecores: false, gpu: "NVIDIA GeForce GT 755M + Intel(R) HD Graphics 4600"),
            Bs("21_ASUS_Zenbook14_U7_155H", "华硕 Zenbook", "ASUSTeK COMPUTER INC.",
                "Zenbook 14 UX3405", "Intel(R) Core(TM) Ultra 7 155H", "meteorlake", 14,
                "Meteor Lake", "mtl", "Zenbook.png", 16, 22, gpu: "Intel(R) Arc(TM) Graphics"),
            Bs("22_Dell_Inspiron14_i5_1135G7", "戴尔 主标回退", "Dell Inc.",
                "Inspiron 14 5410", "11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", "tigerlake", 11,
                "Tiger Lake", "old11", "Dell.png", 4, 8, kind: ChannelKind.WinRing0,
                ocmb: false, ecores: false, gpu: "Intel(R) Iris(R) Xe Graphics"),
            Bs("23_MSI_GF63_i5_10500H", "微星 10代", "Micro-Star International Co., Ltd.",
                "GF63 Thin 10SC", "10th Gen Intel(R) Core(TM) i5-10500H @ 2.50GHz", "cometlake", 10,
                "Comet Lake", "old10", "MSI.png", 6, 12, kind: ChannelKind.WinRing0,
                ocmb: false, fivr: false, hwp: false, ecores: false,
                gpu: "NVIDIA GeForce GTX 1650 Laptop GPU"),
            Bs("24_Thunderobot_911_i7_13650HX", "雷神 主标", "Thunderobot",
                "911 X 猎荒者", "13th Gen Intel(R) Core(TM) i7-13650HX", "raptorlake", 13,
                "Raptor Lake", "ioc", "Thunderobot.png", 14, 20,
                product: "911 X 猎荒者", gpu: "NVIDIA GeForce RTX 4060 Laptop GPU"),
        };
    }

    private static Dictionary<string, bool> BrandCaps(string profile, bool ecores)
    {
        var ioc = CompatCaps(true, true, true, false, true, true, true, true, true, true, true, true,
            true, true, true, true, true, false, false, true, true, true);
        var caps = profile switch
        {
            "ioc" or "mtl" => ioc,
            "ipf" => new Dictionary<string, bool>(ioc) { ["read_pl4"] = false, ["write_pl4"] = false, ["pl4"] = false },
            "wr0" => CompatCaps(true, true, true, true, true, true, true, true, true, true, true, true,
                true, true, true, true, true, true, true, false, true, true),
            "pawn" => CompatCaps(false, false, true, false, true, true, true, false, true, true, false, false,
                false, false, false, false, false, false, false, false, true, true),
            "old3" => CompatCaps(true, false, false, true, true, false, true, true, false, false, false, false,
                true, false, true, false, false, true, false, false, false, false),
            "old4" or "old10" => CompatCaps(true, false, false, true, true, true, true, true, true, false, false, false,
                true, false, true, false, false, true, false, false, false, true),
            "old11" => CompatCaps(true, true, true, true, true, true, true, true, true, true, true, true,
                true, true, true, false, true, true, true, false, true, true),
            "amd" => new Dictionary<string, bool> { ["oc"] = true },
            _ => ioc,
        };
        caps["ecore"] = ecores && caps.GetValueOrDefault("ecore");
        return caps;
    }

    private static MachineInfo.MachineData BrandMachine(BrandScene sc)
    {
        var m = new MachineInfo.MachineData();
        m["manufacturer"] = sc.Manufacturer;
        m["model"] = sc.Model;
        m["system_product"] = sc.Product;
        m["system_family"] = sc.Family;
        m["system_version"] = sc.Version;
        m["system_sku"] = sc.Sku;
        m["oem_model"] = sc.OemModel;
        m["board"] = sc.Board;
        m["board_product"] = sc.Board;
        m["bios"] = sc.Bios.Trim();
        m["bios_version"] = "1.0.0";
        m["cores"] = sc.Cores.ToString();
        m["threads"] = sc.Threads.ToString();
        m["mem_total"] = sc.MemoryGb.ToString();
        m["mem_speed"] = sc.MemSpeed.ToString();
        m["mem_list"] = $"Kingston · {sc.MemoryGb / 2} GB · {sc.MemSpeed} MHz\nKingston · {sc.MemoryGb / 2} GB · {sc.MemSpeed} MHz";
        m["mem_text"] = "";
        m["gpu"] = sc.Gpu;
        m["net"] = "Intel(R) Wi-Fi 6E AX211 160MHz / Realtek PCIe GbE Family Controller";
        m["net_list"] = "Intel(R) Wi-Fi 6E AX211 160MHz\nRealtek PCIe GbE Family Controller";
        m["os"] = "Windows 11 专业版 23H2 (22631)";
        m["computer"] = "COVOLT-TEST-PC";
        return m;
    }

    private async Task RunBrandMatrixAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        ThemeService.SetPreviewOverride("light", null, null);
        ThemeService.Apply(null);
        Root.Background = ThemeService.Brush("WindowSolidBrush");
        // 预热首页与图片解码管线，避免首场景 LOGO / CPU 徽章尚未完成解码
        NavigateTo(0, animate: false);
        Root.UpdateLayout();
        await Task.Delay(700);

        var scenes = BrandScenes();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("id,brand,model,cpu,arch,backend,expected_logo,actual_logo,logo_ok,cpu_badge,hero_title,full_model,cores,threads");
        foreach (var sc in scenes)
        {
            try
            {
                var backend = new CompatBackend(sc.Kind, sc.Ocmb, sc.BackendName);
                var caps = BrandCaps(sc.CapProfile, sc.HasEcores);
                _state.SelfTestApplyPlatform(sc.Arch, sc.Generation, sc.FivrArch, sc.HwpArch, sc.Amd,
                    backend, sc.BackendName, caps, sc.HasEcores, sc.HasIgpu);
                _state.SelfTestApplyMachine(sc.Cpu, BrandMachine(sc), sc.ArchLabel, sc.Microcode);
                ApplyNavVisibility();
                string? badge = CoVolt.WinUI.Services.CpuBadgeResolver.Resolve(sc.Cpu);
                bool logoOk = string.Equals(Path.GetFileName(_state.BrandLogoRel), sc.ExpectedLogo,
                    StringComparison.OrdinalIgnoreCase);
                AppLog.Write($"brand scene {sc.Id} logo={_state.BrandLogoRel} badge={badge ?? "(none)"} " +
                             $"hero={_state.HeroTitle} full={_state.FullModel} logo_ok={logoOk}");
                foreach (int idx in new[] { 0, 6 })
                {
                    NavigateTo(idx, animate: false);
                    try { CurrentPage?.OnBackendChanged(); } catch { }
                    try { CurrentPage?.OnMachineReady(); } catch { }
                    try { CurrentPage?.OnShow(); } catch { }
                    Root.UpdateLayout();
                    await Task.Delay(400);
                    if (idx == 0 && CurrentPage is OverviewPage ov)
                    {
                        var f = typeof(OverviewPage).GetField("_heroLogo",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var img = f?.GetValue(ov) as Microsoft.UI.Xaml.Controls.Image;
                        if (img is null || img.ActualWidth < 1)
                            AppLog.Write($"brand warn hero logo not ready: {sc.Id}");
                    }
                    await RenderToPngAsync(Path.Combine(dir, $"{sc.Id}_{PageTypes[idx].Name}.png"));
                }
                sb.AppendLine(string.Join(",",
                    sc.Id, $"\"{sc.Brand}\"", $"\"{sc.Model}\"", $"\"{sc.Cpu}\"", sc.Arch,
                    $"\"{sc.BackendName}\"", sc.ExpectedLogo, Path.GetFileName(_state.BrandLogoRel),
                    logoOk ? 1 : 0, badge is null ? "" : Path.GetFileName(badge),
                    $"\"{_state.HeroTitle}\"", $"\"{_state.FullModel}\"", sc.Cores, sc.Threads));
            }
            catch (Exception ex) { AppLog.Write($"brand scene {sc.Id} error: {ex}"); }
        }
        File.WriteAllText(Path.Combine(dir, "brand_matrix.csv"), sb.ToString(), new System.Text.UTF8Encoding(false));
        AppLog.Write($"brand matrix done dir={dir} scenes={scenes.Count}");
    }
}
