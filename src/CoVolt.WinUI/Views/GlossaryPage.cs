using CoVolt.App.Services;
using CoVolt.WinUI.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CoVolt.WinUI.Views;

/// <summary>术语表页：单卡片清单式排版（术语 + 释义），宽屏双列对齐、窄屏自动上下堆叠。</summary>
public sealed class GlossaryPage : PageBase
{
    private static readonly (string Term, string Desc)[] Entries =
    {
        ("MSR（Model Specific Register）", "处理器型号特定寄存器。通过 RDMSR / WRMSR 指令读写，是操作系统与固件调节功耗、频率、电压的底层接口。读取 MSR 需要内核态权限，Co-Volt 通过 WinRing0 / PawnIO 内核服务完成。"),
        ("OC Mailbox（MSR 0x150）", "Intel 的超频/降压邮箱接口：向 0x150 写入命令字（含命令号、参数与数据），轮询 bit63 等待硬件完成，再从低 32 位读回结果。电压偏移（FIVR）、V/F 曲线、IccMax、倍频锁定等都走这条通道。"),
        ("FIVR 电压偏移（Plane 0–5）", "全集成电压调节器（Fully Integrated Voltage Regulator）各电源域的电压偏移量。常见域：0 = 核心（IA）、1 = 核显（GT）、2 = 缓存/环形（Cache）、3 = 系统代理（SA）、4 = 非核心（Unslice）、5 = E 核缓存。负值表示降压。"),
        ("PL1 / PL2（MSR 0x610）", "处理器封装功耗限制：PL1 为长时（持续）功耗上限，PL2 为短时（突发）功耗上限。两者各自带使能位与时间窗口 Tau。BIOS 可将 bit63 置位锁定，锁定后重启前无法修改。"),
        ("Tau（时间窗口）", "功耗限制的平均时间常数。PL1 的 Tau 决定长期平均窗口；PL2 的 Tau 决定可维持 PL2 的时长。字段为 7 位浮点编码（指数 + 2 位尾数），单位为 RAPL 时间单位（通常 1/1024 s）。"),
        ("PL4（MSR 0x601）", "瞬时功耗上限（Peak Power Limit），用于限制极短时间内的电流/功耗尖峰。部分平台 bit31 锁定后不可写。"),
        ("RAPL 单位（MSR 0x606）", "功耗与能量单位寄存器。Power Unit 通常为 1/8 W，Energy Unit 通常为 1/16384 J，Time Unit 通常为 1/1024 s。所有功耗墙读写都按这些单位换算。"),
        ("HWP / Speed Shift（MSR 0x774）", "硬件自主性能控制（Hardware P-States）。处理器根据 EPP（Energy Performance Preference，0=性能优先，255=能效优先）自主选择频率。将 HWP Request 的 Min/Max/Desired 设为相同倍频即可锁定频率范围。"),
        ("EPP 能效偏好", "HWP 的能效偏好提示值，范围 0–255。越低越偏向性能（更积极升频），越高越偏向节能。"),
        ("Turbo Ratio（MSR 0x1AD / 0x1AE，分组表 0x1AE）", "睿频倍频表。传统平台 0x1AD 保存前 4 个核心的倍频、0x1AE 保存后 4 个；混合架构（12 代及以后）改为“倍频 + 每档核心数”的分组编码。倍频 × 外频（通常 100 MHz）= 运行频率。"),
        ("E 核倍频（MSR 0x650 / 0x651）", "能效核（E-core）的睿频倍频表与每档核心数，编码方式与 P 核分组表相同。"),
        ("Ring / Uncore（MSR 0x620 / 0x621）", "环形总线（Ring Bus）与末级缓存频率。0x620 包含最小/最大倍频及 Ring Down Bin 位；0x621 报告当前非核心频率。"),
        ("V/F Point（电压/频率点）", "处理器出厂时标定的“频率—电压”曲线上的采样点。通过 OC Mailbox 可对每个点施加偏移（mV），实现比整域偏移更精细的降压/加压。"),
        ("IccMax", "每个电源域允许的最大电流（单位 A，步进 0.25 A）。通过 OC Mailbox 0x16 读取、0x17 写入；常用于限制核心/核显/SA 峰值电流以控制温度。"),
        ("TjMax / PROCHOT", "TjMax 为处理器结温上限（通常 100 °C），到达后触发温度墙降频；PROCHOT# 是过热保护信号，可通过偏移提前触发。BD PROCHOT（POWER_CTL bit0）启用后允许外部信号强制降频（常见于 0x1FC）。"),
        ("C-State 限制（MSR 0xE2）", "Package C-State 深度上限。数值越小，允许进入的休眠状态越浅（延迟更低但功耗更高）。"),
        ("SpeedStep（MSR 0x1A0 bit16） / C1E（MSR 0x1FC bit1）", "EIST 与增强型 C1 自动降频，允许处理器在空闲时降低频率与电压。"),
        ("EPB（MSR 0x1B0）", "Energy Performance Bias，能效偏置 0–15，0 为最偏向性能，15 为最偏向节能。"),
        ("MISC_ENABLE（MSR 0x1A0）", "杂项使能寄存器。bit16 = SpeedStep 使能，bit38 = 禁用睿频（Turbo Disable）。"),
        ("限制原因（MSR 0x64F / 0x690 / 0x6B0 / 0x6B1）", "性能限制状态位图：bit0 PROCHOT、bit1 温度墙、bit6 VR 过热、bit7 VR 电流、bit10 PL1、bit11 PL2、bit12 最大睿频、bit13 多核衰减等。低 16 位为当前状态，高 16 位为历史日志。"),
        ("field183", "OC Mailbox 0x14 命令返回的状态字中的 bit3。写入电压偏移 / 倍频字段前通常需要先将其置 1 解锁，写完后恢复原值。"),
        ("ACE / SGuard 反作弊", "部分游戏的反作弊内核驱动会拦截或还原对 MSR 的写入。检测到 ACE 进程时，本工具会提示写入可能无效。"),
        ("BCLK（外频）", "基准时钟频率，通常为 100 MHz。实测值可从 MCHBAR（0xFEDC0000）偏移 0x5F60 处读取（单位 kHz），需要 InpOutX64 驱动。"),

        // 后端通道与共存机制
        ("WinRing0 通道", "本程序内置通道，首次运行时自动释放并注册自带内核驱动服务，提供 MSR 读写与逐核操作。无需额外安装，但部分安全软件或开启「内存完整性」的 Windows 11 可能阻止其加载。"),
        ("PawnIO 通道", "使用第三方签名驱动 PawnIO 及其 IntelMSR 模块访问 MSR，兼容安全启动与内存完整性。驱动需用户自行安装官方版本，本程序不随包提供安装器；部分模块版本会拒绝倍频或 HWP 寄存器。"),
        ("iocbios2 / IPF 通道", "复用原厂驱动服务的独立通道：iocbios2 理论对应 8–14 代酷睿的 OC Mailbox 接口，IPF 对应 Ultra 200S/HX 平台。仅用于本机自动注册驱动服务，相关 Intel 驱动与运行库不得对外分发。"),
        ("InpOutX64", "可选组件，提供端口 I/O 与物理内存访问能力，默认不加载。用于实测外频与 MMIO 功耗墙等需要访问芯片寄存器的项目，与 MSR 后端相互独立。"),
        ("全局互斥锁（与 XTU 共存）", "OC Mailbox 是全局共享资源。本程序与 Intel XTU 服务在读写邮箱时共用同一把系统级互斥锁，避免并发命令互相打断；因此可脱离 XTU 独立使用，也可与 XTU 同时打开而不冲突。"),
        ("通道能力与只读降级", "不同平台、驱动和 BIOS 暴露的寄存器不同。程序按当前通道的实际回读结果决定功能显隐：不支持的项目自动隐藏，只读通道禁用全部写入按钮，已调参数不会被默认值覆盖。"),
        ("配置共享与自动应用", "所有通道共用同一份配置文件，不支持的项目不会写入也不生效；开启「启动时自动应用」后，下次启动会在硬件复位后按配置重新套用全部支持项。"),

        // 倍频与分核调校
        ("活跃核数倍频（P/E 核分组表）", "按「同时有几个核心在运行」分档设置倍频：第 N 档对应第 N 个核启用时的目标倍频。核心越多负载越重，倍频通常逐档降低，与睿频表的分组编码一致。"),
        ("全核同频", "将全部核心固定在同一倍频下运行，忽略逐档睿频表。适合稳定性测试或需要恒定频率的场景，日常使用建议按活跃核数分档。"),
        ("物理核心与逻辑线程（P 核 / E 核 / SMT）", "性能核（P-core）与能效核（E-core）是物理核心；开启超线程后一个物理核可呈现两个逻辑线程。倍频分档、逐核电压与分核 TVB 均按物理核心寻址，不受超线程开关影响。"),
        ("分核降压（Per-Core Voltage Offset）", "对单个核心分别施加不同的电压偏移，用于按体质精细降压。与整域偏移独立；当核间偏移存在差异时，应用整域偏移会覆盖分核设置，程序会先弹出确认。"),
        ("电压覆写（Voltage Override / Target）", "直接指定目标电压而非在默认电压上加减偏移，仅在需要精确控制核心电压时使用。设置不当可能导致过压或不稳定，一般优先使用偏移方式。"),
        ("Ring Down Bin", "允许环形总线/非核心频率随核心频率自动下调的位。开启可降低缓存电压与功耗；关闭后 Ring 可维持独立倍频，但可能增加功耗与发热。"),

        // OC Mailbox 高级功能
        ("AVX 倍频偏移与保护带", "执行 AVX2、AVX-512 或 TMUL/AMX 重负载时自动降低的倍频点数，以及对应的电压保护带放缩系数。用于抑制高负载指令集带来的瞬间电流与温度升高；偏移 0 表示不降频。"),
        ("TVB / eTVB（Thermal Velocity Boost）", "温度自适应睿频：在温度低于设定阈值时允许额外提高倍频，超过阈值则按表回落。TVB 表由温度档位和倍频偏移组成，另有按核/按 Tile 的每核 TVB 与活跃核数 TVB 表两套独立寻址。"),
        ("RSR（Residency State Regulation）", "驻留状态调节，通过控制核心处于高频状态的时间比例来平衡性能与功耗，与 TVB 同属 OC Mailbox 开关组。"),
        ("GT / GT Unslice（核显与切片）", "GT 为核显主模块，GT Unslice 为非切片部分（固定功能单元）。两者可分别设置最大倍频与电压偏移；独显机型通常无需调整。"),
        ("VccIN", "处理器核心输入电压（来自主板 VR 的供电轨），可经 OC Mailbox 覆写。属于高阶参数，仅在明确需要时调整；新平台上部分处理器不支持该命令。"),
        ("Core Parking（核心停泊）", "操作系统电源管理将空闲核心置于停泊状态的机制，按 hgs_index 寻址。可单独停泊或解除停泊核心；停泊属于运行时状态，重启后是否保留取决于系统策略。"),
        ("SPD / XMP（内存参数）", "SPD 是内存条上存储出厂时序与容量的非易失数据；XMP 是保存在 SPD 中的超额频配置文件。写入 XMP 会修改内存条非易失存储，需确认内存型号与参数后再操作。"),

        // 监测与系统机制
        ("VID（核心电压标识）", "处理器向供电电路请求的目标电压编码，由硬件根据当前频率与负载自动给出，反映「请求值」而非实测电压。"),
        ("微码（Microcode）", "处理器内部的固件更新，用于修正硬件缺陷与安全漏洞。程序仅读取当前微码版本用于诊断，不会修改它。"),
        ("MMIO（内存映射 I/O）", "将设备寄存器映射到物理内存地址空间进行读写的方式。部分功耗墙与外频测量走 MMIO 而非 MSR，需要 InpOutX64 提供物理内存访问。"),
        ("计划任务自启", "通过 Windows 任务计划程序创建最高权限登录自启任务，登录时自动启动且不弹 UAC 提示。若被安全软件拦截，可在任务计划程序中放行。"),
    };

    public GlossaryPage() : this(App.State!) { }

    public GlossaryPage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("术语表"));
        root.Children.Add(Ui.Muted("Co-Volt 中出现的底层寄存器、电压与功耗术语释义。"));

        var list = Ui.V(0);
        for (int idx = 0; idx < Entries.Length; idx++)
        {
            var (term, desc) = Entries[idx];
            var termText = Ui.T(term, 13.5, "TextPrimaryBrush", semi: true);
            termText.VerticalAlignment = VerticalAlignment.Top;
            termText.LineHeight = 20;
            var descText = Ui.T(desc, 12.5, "TextSecondaryBrush");
            descText.VerticalAlignment = VerticalAlignment.Top;
            descText.LineHeight = 20;

            var rowGrid = new Grid { ColumnSpacing = 18, RowSpacing = 4 };
            bool stacked = false;
            bool? applied = null;
            void ApplyLayout(bool s)
            {
                if (applied == s) return;
                applied = s;
                rowGrid.ColumnDefinitions.Clear();
                rowGrid.RowDefinitions.Clear();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = s ? new GridLength(1, GridUnitType.Star) : new GridLength(220) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.ColumnSpacing = s ? 0 : 18;
                rowGrid.RowSpacing = s ? 4 : 0;
                Grid.SetRow(termText, 0);
                Grid.SetColumn(termText, 0);
                Grid.SetColumnSpan(termText, s ? 2 : 1);
                Grid.SetRowSpan(termText, 1);
                Grid.SetRow(descText, s ? 1 : 0);
                Grid.SetColumn(descText, s ? 0 : 1);
                Grid.SetColumnSpan(descText, s ? 2 : 1);
                Grid.SetRowSpan(descText, 1);
            }
            ApplyLayout(false);
            rowGrid.Children.Add(termText);
            rowGrid.Children.Add(descText);
            rowGrid.SizeChanged += (_, e) =>
            {
                bool s = e.NewSize.Width < 560;
                if (s != stacked)
                {
                    stacked = s;
                    ApplyLayout(s);
                }
            };

            var row = new Border
            {
                Background = new SolidColorBrush(Colors.Transparent),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 11, 8, 11),
                Child = rowGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var hover = Ui.B("SubtleFillBrush");
            row.PointerEntered += (_, _) => row.Background = hover;
            row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Colors.Transparent);
            list.Children.Add(row);
            if (idx < Entries.Length - 1)
            {
                list.Children.Add(new Border
                {
                    Height = 1,
                    Background = Ui.B("DividerBrush"),
                    Margin = new Thickness(8, 0, 8, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                });
            }
        }

        var card = Ui.CardEl(list, new Thickness(12, 6, 12, 6));
        card.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(card);
        Content = Ui.ScrollPage(root);
    }
}