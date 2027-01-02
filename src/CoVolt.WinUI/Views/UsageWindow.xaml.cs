using System.Runtime.InteropServices;
using CoVolt.Core.Interop;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinColor = Windows.UI.Color;

namespace CoVolt.WinUI.Views;

/// <summary>使用说明窗口（WinUI 3 原生窗口 + Mica）：与 WPF 版一致的标题头、只读可选正文卡片与“我已了解”按钮，任务栏独立显示。</summary>
public sealed partial class UsageWindow : Window
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private static readonly HashSet<UsageWindow> OpenWindows = new();
    private readonly WindowMessageHook _hook;
    private readonly bool _micaSupported;
    private ThemeMicaBackdrop? _micaBackdrop;
    private bool _backdropReady;
    private bool _closing;

    public FrameworkElement RootElement => Root;

    public static string GuideText()
    {
        // 发布版读取随包完整说明；若资源缺失，明确提示而不展示过时的参数范围。
        try
        {
            // 随包完整说明文档放在 resources\ 下；英文模式优先读取英文版本
            string[] candidates = Loc.IsEnglish
                ? new[] { "UserGuide.txt", "resources\\UserGuide.txt", "resources\\使用说明.txt" }
                : new[] { "使用说明.txt", "resources\\使用说明.txt" };
            foreach (var rel in candidates)
            {
                string path = Path.Combine(AppContext.BaseDirectory, rel);
                if (!File.Exists(path)) continue;
                string t = File.ReadAllText(path);
                if (t.Trim().Length > 0) return t;
            }
        }
        catch { }
        if (Loc.IsEnglish) return GuideTextEn();
        return
            "Co-Volt 使用说明\n\n" +
            "【页面说明】\n" +
            "1. 概览：封装功耗 / 温度 / 电压 / 最高频率、PL1/PL2/TjMax、限制原因（实时 + 历史）；可打开完整位域详情；\n" +
            "   支持“一键应用全部配置”“应用全部并卸载驱动”。\n" +
            "2. CPU 监测：每核（P/E）频率、负载、温度、电压；封装功耗（PP0/PP1）、Ring、BCLK、微码；核心 / 核显 / 环形限制原因。\n" +
            "3. 电压偏移：FIVR 6 个电源域（plane0..5）偏移，数字输入支持 -1000 ~ +1000 mV、步进 1 mV，写入 MSR 0x150 并回读校验；每核心偏移实时回读。\n" +
            "4. 功耗与散热：PL1/PL2/Tau（MSR 0x610，可锁定）、PL4、MMIO 功耗墙（0x59A0）、P 核分档倍频（0x1AD/0x1AE）、\n" +
            "   Ring 最小/最大与 Ring Down Bin、E 核分档倍频（0x650/0x651）、HWP / EPP / 范围 / 定频 / EPB / 电源计划、\n" +
            "   C1E / SpeedStep、Turbo / BD PROCHOT / C-State / 时钟调制 / PROCHOT 偏移 / TjMax、IccMax（6 域）、PERF_CTL。\n" +
            "5. V/F 曲线：P 核（domain 0）/ Ring（domain 2）/ E 核（domain 5）各 V/F 点偏移读取与写入（OC Mailbox 0x10/0x11）。\n" +
            "6. OC Mailbox：AVX2/AVX-512/TMUL 倍频偏移与电压保护带、TVB/eTVB/RSR 开关、GT/Unslice/Ring 最大倍频、VccIN、\n" +
            "   TVB 温度表、P/E 分核倍频与模式（支持 Favored Star、E 簇等化）、内存 SPD / XMP 读取与写入。\n" +
            "7. 设备信息 / 硬件访问：本机硬件、固件与系统信息；数据通道、驱动服务状态与只读探测。\n" +
            "8. 设置：轮询间隔、MSR 数据通道、托盘常驻、静默启动、风险提示、CSV 日志、开机自启（计划任务）、\n" +
            "   配置文件（Profiles）、个性化（亮色 / 深色 / 跟随系统主题、主题色跟随系统或自定义、背景图 / 透明度）、使用说明与维护入口。\n\n" +
            "【使用提示】\n" +
            "· 建议每次只调整一项（通常从核心域 -20 ~ -50 mV 或小幅功耗/倍频开始），改完做稳定性测试。\n" +
            "· 所有写入都会回读校验，但不保证在极端参数下稳定；若出现蓝屏/死机，重启即可恢复默认（未开启自启自动应用时）。\n" +
            "· 若提示“写入失败 / 回读不一致”，说明该寄存器被 BIOS 锁定、平台不支持或数据通道受限。\n" +
            "· 本软件仅提供软件层面修改（MSR / OC Mailbox），如导致硬件损坏与作者无关；\n" +
            "  继续使用即表示你已了解并自行承担相关风险。可在“设置”页关闭启动时的风险提示。\n" +
            "· 随包组件：WinRing0（BSD-3-Clause）、InpOutX64、PawnIO / IntelMSR.bin（遵循其原始许可），\n" +
            "  详见程序目录 resources 下的许可文本；本程序在 resources\\iocbios2、resources\\ipf 随包附带相关 Intel 驱动/运行库，请勿对外分发。";
    }

    public static string BodyText()
    {
        string t = GuideText().Replace("\r\n", "\n").TrimStart();
        if (t.StartsWith("Co-Volt 使用说明")) t = t["Co-Volt 使用说明".Length..].TrimStart('\n');
        else if (t.StartsWith("Co-Volt User Guide")) t = t["Co-Volt User Guide".Length..].TrimStart('\n');
        return t;
    }

    private static string GuideTextEn() =>
        "Co-Volt User Guide\n\n" +
        "[Pages]\n" +
        "1. Overview: package power / temperature / voltage / max frequency, PL1/PL2/TjMax, limit reasons (current + history); open full bitfield details;\n" +
        "   supports \"Apply all settings\" and \"Apply all and unload driver\".\n" +
        "2. CPU Monitor: per-core (P/E) frequency, load, temperature, voltage; package power (PP0/PP1), Ring, BCLK, microcode; Core / Gfx / Ring limit reasons.\n" +
        "3. Voltage Offsets: FIVR offsets for 6 power domains (plane0..5), numeric input -1000 to +1000 mV in 1 mV steps, written via MSR 0x150 with readback verification; per-core offsets read back live.\n" +
        "4. Power & Thermals: PL1/PL2/Tau (MSR 0x610, lockable), PL4, MMIO power limit (0x59A0), P-core ratio groups (0x1AD/0x1AE),\n" +
        "   Ring min/max and Ring Down Bin, E-core ratio groups (0x650/0x651), HWP / EPP / range / fixed frequency / EPB / power plan,\n" +
        "   C1E / SpeedStep, Turbo / BD PROCHOT / C-State / Clock Modulation / PROCHOT offset / TjMax, IccMax (6 domains), PERF_CTL.\n" +
        "5. V/F Curve: read and write V/F point offsets for P-core (domain 0) / Ring (domain 2) / E-core (domain 5) via OC Mailbox 0x10/0x11.\n" +
        "6. OC Mailbox: AVX2/AVX-512/TMUL ratio offsets and voltage guardbands, TVB/eTVB/RSR switches, GT/Unslice/Ring max ratios, VccIN,\n" +
        "   TVB temperature table, per-core P/E ratios and modes (Favored Star, E-cluster leveling), memory SPD / XMP read and write.\n" +
        "7. Device Info / Hardware Access: local hardware, firmware and OS info; data backend, driver service status and read-only probes.\n" +
        "8. Settings: polling interval, MSR backend, tray residency, silent start, risk notice, CSV logging, autostart (Task Scheduler),\n" +
        "   profiles, personalization (light / dark / follow system theme, accent follows system or custom, background image / opacity), display language, usage guide and maintenance.\n\n" +
        "[Tips]\n" +
        "· Change one item at a time (typically start with core domain -20 to -50 mV or small power/ratio changes) and run a stability test.\n" +
        "· Every write is verified by readback, but extreme settings are not guaranteed stable; after a BSOD/freeze a reboot restores defaults (unless auto-apply on startup is enabled).\n" +
        "· If a write fails or readback mismatches, the register is locked by BIOS, unsupported by the platform, or limited by the current backend.\n" +
        "· This software only makes software-level changes (MSR / OC Mailbox); hardware damage caused by its use is the user's own responsibility;\n" +
        "  continued use means you understand and accept the risk. You can disable the startup risk notice in Settings.\n" +
        "· Bundled components: WinRing0 (BSD-3-Clause), InpOutX64, PawnIO / IntelMSR.bin (under their original licenses);\n" +
        "  see the license texts under resources. This program bundles the relevant Intel drivers/runtimes under resources\\iocbios2 and resources\\ipf; do not redistribute them.";

    public UsageWindow()
    {
        InitializeComponent();
        // 立即锁定应用内深浅主题并铺不透明底色，避免窗口创建首帧露出浅色底
        Root.RequestedTheme = ThemeService.ElementTheme;
        Root.Background = ThemeService.Brush("WindowSolidBrush");
        Title = Loc.Tr("使用说明");
        TitleText.Text = Loc.Tr("Co-Volt 使用说明");
        HeaderTitle.Text = Loc.Tr("Co-Volt 使用说明");
        HeaderSubtitle.Text = Loc.Tr("Intel MSR 调校面板 · 页面功能与安全提示");
        FooterText.Text = Loc.Tr("继续使用即表示你已了解并自行承担相关风险 · 可在“设置 → 使用说明”随时再次查看");
        OkBtn.Content = Loc.Tr("我已了解");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        try
        {
            _micaSupported = MicaController.IsSupported();
            if (_micaSupported)
            {
                _micaBackdrop = new ThemeMicaBackdrop { Theme = ThemeService.ElementTheme };
                SystemBackdrop = _micaBackdrop;
            }
        }
        catch { _micaSupported = false; }
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "resources", "CoVolt.ico")); } catch { }
        TitleIcon.Source = Ui.LoadImage("CoVolt.png");
        BodyBox.Text = BodyText();

        // Escape / Enter 均可关闭（对应 WPF 的 IsCancel / IsDefault）。
        // 不用 KeyboardAccelerator：WinUI 3 会为加速键自动显示快捷键 ToolTip（鼠标悬浮出现 "Esc" 气泡）。
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Escape || e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                CloseSafely();
            }
        }), handledEventsToo: true);

        // 窗口尺寸、居中、最小尺寸与 Win11 圆角/深色边框
        try
        {
            uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            int w = (int)Math.Round(840 * scale), h = (int)Math.Round(720 * scale);
            AppWindow.ResizeClient(new SizeInt32(w, h));
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            int x = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - w) / 2);
            int y = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - h) / 2);
            AppWindow.Move(new PointInt32(x, y));
        }
        catch { }
        WindowMessageHook.ApplyWin11Chrome(this);
        _hook = new WindowMessageHook(this, null, 640, 480, OnInterceptMessage);

        ThemeService.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            OpenWindows.Remove(this);
            try { ThemeService.Changed -= OnThemeChanged; } catch { }
            try { _hook.Dispose(); } catch { }
        };
        OpenWindows.Add(this);
        // 标题栏 X / Alt+F4 等关闭路径同样先恢复不透明底，避免 Mica 拆除瞬间露出浅色白帧
        AppWindow.Closing += (_, _) => PrepareForClose();
        ApplyTheme();
        // Mica 合成就绪后再切透明，让首帧始终是不透明深色/浅色底
        Root.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_closing) return;
            _backdropReady = true;
            ApplyTheme();
        });
    }

    /// <summary>首次 WM_CLOSE 拦下并同步隐藏 HWND，跳过 WinUI 关闭淡出时的浅色闪帧，下一帧再真正 Close()。</summary>
    private bool OnInterceptMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != 0x0010 || _closing) return false; // WM_CLOSE
        PrepareForClose(hWnd);
        DispatcherQueue.TryEnqueue(() => { try { Close(); } catch { } });
        return true;
    }

    private void PrepareForClose(IntPtr? hWnd = null)
    {
        if (_closing) return;
        _closing = true;
        try { ShowWindow(hWnd ?? WinRT.Interop.WindowNative.GetWindowHandle(this), 0 /* SW_HIDE */); } catch { }
    }

    private void CloseSafely()
    {
        PrepareForClose();
        DispatcherQueue.TryEnqueue(() => { try { Close(); } catch { } });
    }

    private void OnOkClick(object sender, RoutedEventArgs e) => CloseSafely();

    private void OnThemeChanged()
    {
        if (DispatcherQueue.HasThreadAccess) ApplyTheme();
        else DispatcherQueue.TryEnqueue(ApplyTheme);
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = ThemeService.ElementTheme;
        Root.Background = (_micaSupported && _backdropReady && !_closing)
            ? new SolidColorBrush(Colors.Transparent)
            : ThemeService.Brush("WindowSolidBrush");
        try { if (_micaBackdrop is not null) _micaBackdrop.Theme = ThemeService.ElementTheme; } catch { }
        AppTitleBar.Background = new SolidColorBrush(Colors.Transparent);
        TitleText.Foreground = ThemeService.Brush("TextPrimaryBrush");
        IconBadge.Background = ThemeService.Brush("AccentSubtleBrush");
        BadgeGlyph.Foreground = ThemeService.Brush("AccentBrush");
        HeaderTitle.Foreground = ThemeService.Brush("TextPrimaryBrush");
        HeaderSubtitle.Foreground = ThemeService.Brush("TextSecondaryBrush");
        BodyCard.Background = ThemeService.Brush("CardBrush");
        BodyCard.BorderBrush = ThemeService.Brush("StrokeBrush");
        BodyBox.Foreground = ThemeService.Brush("TextPrimaryBrush");
        BodyBox.SelectionHighlightColor = ThemeService.Brush("AccentFillBrush");
        FooterText.Foreground = ThemeService.Brush("TextTertiaryBrush");
        WindowMessageHook.ApplyWin11Chrome(this);
        try
        {
            bool dark = ThemeService.IsDark;
            WinColor fg = dark ? Colors.White : Colors.Black;
            WinColor fgInactive = dark ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x80, 0x80, 0x80);
            var tb = AppWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = fgInactive;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonPressedForegroundColor = dark ? Color.FromArgb(255, 0xCC, 0xCC, 0xCC) : Color.FromArgb(255, 0x33, 0x33, 0x33);
            tb.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
            tb.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
        }
        catch { }
    }

    public static void ShowHelp()
    {
        var w = new UsageWindow();
        w.Activate();
    }

    /// <summary>首次启动：模态等待窗口关闭后继续（对应 WPF ShowDialog）。</summary>
    public static Task ShowFirstRunAsync()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w = new UsageWindow();
        w.Closed += (_, _) => tcs.TrySetResult(true);
        w.Activate();
        return tcs.Task;
    }

    public static void ShowFirstRun() => ShowHelp();
}