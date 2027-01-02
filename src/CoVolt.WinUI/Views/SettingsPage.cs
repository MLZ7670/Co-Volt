using System.Diagnostics;
using System.IO;
using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Config;
using CoVolt.Core.Interop;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Storage.Pickers;
using Windows.UI;
using Path = System.IO.Path;
using WinColor = Windows.UI.Color;

namespace CoVolt.WinUI.Views;

/// <summary>设置页：常规（含开机自启勾选）、个性化（主题/主题色/背景与透明度）、配置文件、维护、说明、关于。</summary>
public sealed class SettingsPage : PageBase
{
    private bool _loading;
    private string _runningBackend = "winring0";

    private ThemeMode _themeMode = ThemeMode.System;
    private bool _accentFollow = true;
    private string _accent = ThemeService.DefaultAccentHex;
    private int _selectedPreset;
    private readonly List<string> _accentPresets = new();
    private static readonly string[] DefaultAccents =
    {
        "#0078D4", "#60CDFF", "#7B5CD6", "#00897B", "#C42B1C", "#D97706",
        "#0F7B0F", "#B83280", "#4F6D7A", "#9D5D00",
    };

    // 常规
    private readonly ComboBox _languageCombo = new() { MinWidth = 240 };
    private readonly TextBlock _languageStatus = Ui.Muted("--");
    private readonly ComboBox _intervalCombo = new() { MinWidth = 170 };
    private readonly ComboBox _backendCombo = new() { MinWidth = 300 };
    private readonly Button _backendRestartBtn = Ui.Btn("重启以生效", (_, _) => { });
    private readonly ToggleSwitch _trayCheck = new(), _autoMinCheck = new(), _riskCheck = new(), _guideCheck = new(), _noToastCheck = new(),
        _inpOutCheck = new(), _logCheck = new(), _autoApplyCheck = new();
    private readonly TextBlock _configPathText = Ui.Muted("自启加载的配置文件路径: --");

    // 个性化
    private readonly WrapPanel _themeTiles = new() { HorizontalSpacing = 14, VerticalSpacing = 10 };
    private readonly TextBlock _themeStatus = Ui.Muted("--");
    private readonly ToggleSwitch _accentFollowCheck = new();
    private readonly Border _systemAccentRow = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10) };
    private readonly Border _systemAccentSwatch = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _systemAccentText = Ui.Muted("--");
    private readonly StackPanel _customAccentPanel = Ui.V(6);
    private readonly WrapPanel _accentPanel = new() { HorizontalSpacing = 4, VerticalSpacing = 4, MinWidth = 216, MaxWidth = 480 };
    private readonly TextBlock _accentLabel = Ui.T(ThemeService.DefaultAccentHex, 13, "TextPrimaryBrush");
    private readonly TextBox _bgPathBox = Ui.Edit("", "（未设置，使用纯色背景）", 360);
    private readonly Slider _cardOpacity = new() { Minimum = 10, Maximum = 100, StepFrequency = 5, Value = 100, Width = 260 };
    private readonly TextBlock _cardOpacityText = Ui.Muted("100%", 12.5);
    private readonly TextBlock _appearanceStatus = Ui.Muted("--");

    // 自启
    private readonly ToggleSwitch _autostartCheck = new(), _hwWarnCheck = new();
    private readonly ComboBox _autostartProfileCombo = new() { MinWidth = 220 };

    // 配置文件
    private readonly TextBox _profileBox = Ui.Edit("", "输入配置文件名称", 220);
    private readonly TextBox _profileNameBox = Ui.Edit("", "新配置文件名称", 220);
    private readonly TextBlock _profileStatus = Ui.Muted("--");
    private bool _inpOutBusy;

    // 维护
    private readonly TextBlock _maintenanceStatus = Ui.Muted("");

    public SettingsPage() : this(App.State!) { }

    public SettingsPage(AppState state) : base(state)
    {
        _loading = true;
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("设置"));

        root.Children.Add(BuildGeneralCard());
        root.Children.Add(BuildMaintenanceCard());
        root.Children.Add(OsdSettingsPanel.Build(State));
        root.Children.Add(BuildAppearanceCard());
        root.Children.Add(BuildProfileCard());
        root.Children.Add(BuildNotesCard());
        root.Children.Add(BuildAboutCard());

        Content = Ui.ScrollPage(root);

        // 主题色块面板由 WrapPanel 在 MinWidth/MaxWidth 约束下随可用宽度自然换行，
        // 不再在 SizeChanged 中写 Width（那会在侧栏动画的每一帧触发布局中的二次布局）。
    }

    /// <summary>未点击“应用背景与透明度”前的输入框文本（主题切换重建页面时保留）。</summary>
    public string UnsavedBackgroundText => _bgPathBox.Text;

    public void RestoreUnsavedBackgroundText(string text)
    {
        if (!string.IsNullOrEmpty(text)) _bgPathBox.Text = text;
    }

    private const string BuiltinBgDisplay = "@builtin（内置背景图）";

    public override void OnFirstShow() => Reload();
    internal static int FileDialogStructSizeForSelfTest() => System.Runtime.InteropServices.Marshal.SizeOf<OPENFILENAMEW>();

    public override void OnShow() => Reload();
    public override void OnConfigReloaded() => Reload();

    // ---------------- 常规 ----------------

    private static readonly (string Text, int Value)[] Intervals =
    {
        ("500 ms", 500), ("1000 ms（推荐）", 1000), ("1500 ms", 1500), ("2000 ms", 2000),
    };

    private static readonly (string Text, string Tag)[] BackendItems =
    {
        ("WinRing0（自带驱动，兼容性最广泛，可能会被杀软拦截）", "winring0"),
        ("PawnIO（需手动安装驱动，驱动自带签名）", "pawnio"),
        ("iocbios2（自带驱动，8-14代可用）", "iocbios2"),
        ("实验性功能：IPF 独立通道（Ultra 200S/HX，未做兼容性实测；附带 IPF 运行库与驱动）", "ipf"),
    };

    private FrameworkElement BuildGeneralCard()
    {
        var card = Ui.Card("常规", out var body);

        // 界面语言（跟随系统 / 简体中文 / English）
        var langRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 2) };
        langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        langRow.Children.Add(Ui.T("界面语言", 13, "TextSecondaryBrush"));
        foreach (var (label, tag) in new[]
                 {
                     (Loc.Pick("跟随系统", "Follow system"), Loc.ModeSystem),
                     ("简体中文", Loc.ModeChinese),
                     ("English", Loc.ModeEnglish),
                 })
            _languageCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        _languageCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || _languageCombo.SelectedItem is not ComboBoxItem it || it.Tag is not string mode) return;
            mode = Loc.NormalizeMode(mode);
            State.Config.Set("UI", "language", mode);
            State.Config.Save();
            Loc.SetMode(mode);
            AppLog.Write($"language: {mode} -> {Loc.EffectiveCode}");
            App.MainWin?.RefreshLanguage();
        };
        Grid.SetColumn(_languageCombo, 1);
        langRow.Children.Add(_languageCombo);
        body.Children.Add(langRow);
        _languageStatus.Margin = new Thickness(150, 0, 0, 8);
        body.Children.Add(_languageStatus);

        // 轮询间隔
        var row1 = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 6) };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.Children.Add(Ui.T("轮询间隔", 13, "TextSecondaryBrush"));
        foreach (var (text, value) in Intervals)
            _intervalCombo.Items.Add(new ComboBoxItem { Content = Loc.Tr(text), Tag = value });
        _intervalCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || _intervalCombo.SelectedItem is not ComboBoxItem it || it.Tag is not int ms) return;
            State.Config.Set("UI", "interval", ms);
            _maintenanceStatus.Text = "轮询间隔已保存";
        };
        Grid.SetColumn(_intervalCombo, 1);
        row1.Children.Add(_intervalCombo);
        body.Children.Add(row1);

        // 数据通道
        var row2 = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 8) };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.Children.Add(Ui.T("MSR 数据通道", 13, "TextSecondaryBrush"));
        var beWrap = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        foreach (var (text, tag) in BackendItems) _backendCombo.Items.Add(new ComboBoxItem { Content = Loc.Tr(text), Tag = tag });
        _backendCombo.SelectionChanged += (_, _) =>
        {
            if (_loading || _backendCombo.SelectedItem is not ComboBoxItem it || it.Tag is not string value) return;
            State.Config.Set("UI", "backend", value);
            State.Config.Save();
            if (value == _runningBackend)
            {
                _backendRestartBtn.Visibility = Visibility.Collapsed;
                _maintenanceStatus.Text = "MSR 数据通道与当前运行一致，无需重启";
            }
            else
            {
                _backendRestartBtn.Visibility = Visibility.Visible;
                _maintenanceStatus.Text = "MSR 数据通道已保存，点“重启以生效”或重启 Co-Volt 后生效";
            }
        };
        beWrap.Children.Add(_backendCombo);
        _backendRestartBtn.Click += (_, _) =>
        {
            State.Config.Save();
            AppLog.Write($"restart to apply backend: {State.Config.Get("UI", "backend", "winring0")}");
            App.MainWin?.Restart();
        };
        _backendRestartBtn.Visibility = Visibility.Collapsed;
        _backendRestartBtn.VerticalAlignment = VerticalAlignment.Center;
        beWrap.Children.Add(_backendRestartBtn);
        Grid.SetColumn(beWrap, 1);
        row2.Children.Add(beWrap);
        body.Children.Add(row2);

        body.Children.Add(ToggleRow("关闭窗口时最小化到托盘", "后台常驻；隐藏时暂停轮询以降低占用", _trayCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("启动时直接最小化到托盘", "静默启动（等同 --minimized）", _autoMinCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("启动时显示风险提示", "首次启动始终显示一次", _riskCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("启动时显示使用说明", "每次启动 Co-Volt 时自动弹出使用说明窗口", _guideCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("关闭托盘通知提示", "关闭窗口最小化到托盘时不再弹出提示", _noToastCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("启用 InpOutX64", "用于 MMIO 功耗墙与实测外频读取（与 MSR 通道无关）", _inpOutCheck, null));
        _inpOutCheck.Toggled += async (_, _) => await OnInpOutToggled();
        body.Children.Add(ToggleRow("记录 CSV 日志", "按天写入 Co-Volt-log-YYYYMMDD.csv：功耗 / 温度 / 电压 / PL / 最高频", _logCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("启动时自动应用已保存设置", "无需 --apply；电压 / VF / 功耗页“应用并保存”会自动开启本项", _autoApplyCheck, () => { SaveToggles(); }));
        body.Children.Add(ToggleRow("登录 Windows 后自动启动 Co-Volt", "计划任务 · 最高权限，登录即启动且不弹 UAC", _autostartCheck, () =>
        {
            if (_loading) return;
            bool enable = _autostartCheck.IsOn;
            State.Config.Set("UI", "autostart", enable);
            ApplyAutostart(enable);
        }));
        body.Children.Add(ToggleRow("每次进入硬件访问页显示蓝屏风险提示", "关闭后进入硬件访问页不再弹提示", _hwWarnCheck, () => { SaveToggles(); }));
        return card;
    }

    /// <summary>旧版行为：启用 InpOutX64 前弹出未签名内核驱动风险确认；关闭时有正在使用的功能则先警告。</summary>
    private async Task OnInpOutToggled()
    {
        if (_loading) return;
        if (_inpOutBusy) { RevertInpOutCheck(State.InpOut.IsOpen); return; }
        bool want = _inpOutCheck.IsOn;
        _inpOutBusy = true;
        try
        {
            if (App.MainWin is null) { RevertInpOutCheck(!want); return; }
            if (want)
            {
                bool ok = await Dialogs.ConfirmAsync(App.MainWin, "启用 InpOutX64",
                    Loc.Pick(
                        "确定启用 InpOutX64 吗？\n\n• InpOutX64 是一个未签名的第三方内核驱动，用于端口 I/O 与物理内存读写（MMIO 需要它）。\n• 可能与第三方安全软件冲突，或与支持“内存完整性”的系统不兼容。\n• 仅在你明确了解风险并信任本机环境时启用。\n\n不确定请点“取消”。",
                        "Enable InpOutX64?\n\n• InpOutX64 is an unsigned third-party kernel driver used for port I/O and physical memory access (required for MMIO).\n• It may conflict with third-party security software or systems with Memory Integrity enabled.\n• Enable it only if you understand the risks and trust this environment.\n\nChoose Cancel if unsure."),
                    Loc.Pick("确认启用", "Enable"), Loc.Pick("取消", "Cancel"), Dialogs.Win11DialogKind.Warning, dangerPrimary: true);
                if (!ok) { RevertInpOutCheck(false); return; }
                State.SetInpOutEnabled(true);
                if (State.InpOut.IsOpen)
                {
                    _maintenanceStatus.Text = Loc.Pick("已启用 InpOutX64 驱动", "InpOutX64 driver enabled");
                }
                else
                {
                    string err = State.InpOut.StatusText();
                    _maintenanceStatus.Text = Loc.Pick("已保存启用设置，但 InpOutX64 未能打开：" + err, "Setting saved, but InpOutX64 could not be opened: " + err);
                    await Ui.InfoAsync(App.MainWin, "InpOutX64",
                        Loc.Pick("已保存启用设置，但驱动未能打开：\n" + err + "\n\n可确认已安装 inpoutx64 服务，再到“硬件访问”页点“重新检测”。",
                                 "The setting was saved, but the driver could not be opened:\n" + err + "\n\nMake sure the inpoutx64 service is installed, then click Re-detect on the Hardware Access page."));
                }
            }
            else
            {
                bool mmioWrite = State.Config.GetBool("UI", "mmio_exp", false);
                string msg = mmioWrite
                    ? Loc.Pick("以下功能正在使用 InpOutX64：\n\n• 功耗与散热 → MMIO 功耗限制（实验性写入已开启，关闭 InpOutX64 时会自动关闭该实验性写入）\n\n关闭后 MMIO 读取 / 写入与硬件访问页的端口 I/O、物理内存探测将不可用（不影响 MSR 通道）。确定仍要关闭吗？",
                               "The following feature is using InpOutX64:\n\n• Power & Thermals → MMIO power limit (experimental writes are on; they will also be turned off)\n\nAfter disabling, MMIO read/write and port I/O / physical memory probing on the Hardware Access page will be unavailable (MSR backends are unaffected). Disable anyway?")
                    : Loc.Pick("InpOutX64 主要用于 MMIO 功耗墙与硬件访问页的端口 I/O、物理内存探测。\n关闭后这些功能将不可用（不影响 MSR 通道）。确定关闭吗？",
                               "InpOutX64 is used for the MMIO power limit and port I/O / physical memory probing on the Hardware Access page.\nThese features will be unavailable after disabling (MSR backends are unaffected). Disable it?");
                bool ok = await Dialogs.ConfirmAsync(App.MainWin, Loc.Pick("关闭 InpOutX64", "Disable InpOutX64"), msg,
                    mmioWrite ? Loc.Pick("仍要关闭", "Disable anyway") : Loc.Pick("确认关闭", "Disable"), Loc.Pick("取消", "Cancel"), Dialogs.Win11DialogKind.Warning, dangerPrimary: mmioWrite);
                if (!ok) { RevertInpOutCheck(true); return; }
                State.SetInpOutEnabled(false);
                _maintenanceStatus.Text = Loc.Pick("已关闭 InpOutX64 驱动", "InpOutX64 driver disabled");
            }
        }
        finally { _inpOutBusy = false; }
    }

    private void RevertInpOutCheck(bool value)
    {
        _loading = true;
        try { _inpOutCheck.IsOn = value; }
        finally { _loading = false; }
    }

    private static FrameworkElement ToggleRow(string title, string desc, ToggleSwitch toggle, Action? changed)
    {
        var outer = Ui.V(0);
        var g = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = Ui.V(1);
        sp.Children.Add(Ui.T(title, 13));
        sp.Children.Add(Ui.Muted(desc, 12));
        g.Children.Add(sp);
        toggle.OnContent = "";
        toggle.OffContent = "";
        toggle.MinWidth = 0;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        toggle.Toggled += (_, _) => changed?.Invoke();
        Grid.SetColumn(toggle, 1);
        g.Children.Add(toggle);
        outer.Children.Add(g);
        outer.Children.Add(new Border { Height = 1, Background = ThemeService.Brush("DividerBrush"), Margin = new Thickness(0, 2, 0, 2) });
        return outer;
    }

    private void SaveToggles()
    {
        if (_loading) return;
        var cfg = State.Config;
        bool autoApplyBefore = cfg.GetBool("UI", "auto_apply", false);
        cfg.Set("UI", "tray", _trayCheck.IsOn, defer: true);
        cfg.Set("UI", "auto_min", _autoMinCheck.IsOn, defer: true);
        cfg.Set("UI", "risk_tip", _riskCheck.IsOn, defer: true);
        // 关闭风险提示时同步确认已阅，避免 firstRun 仍强制弹窗
        if (!_riskCheck.IsOn) cfg.Set("UI", "risk_ack", true, defer: true);
        cfg.Set("UI", "show_guide", _guideCheck.IsOn, defer: true);
        cfg.Set("UI", "no_toast", _noToastCheck.IsOn, defer: true);
        // inpout 由 OnInpOutToggled 带确认对话框单独处理，不在此处覆盖
        cfg.Set("UI", "log", _logCheck.IsOn, defer: true);
        cfg.Set("UI", "auto_apply", _autoApplyCheck.IsOn, defer: true);
        cfg.Set("UI", "hw_warn", _hwWarnCheck.IsOn, defer: true);
        cfg.Save();
        _maintenanceStatus.Text = Loc.Tr("设置已保存");
        // auto_apply 决定自启时是否套用已保存设置；旧版任务命令行带 --apply，
        // 切换本项时异步按新命令行重建一次任务（--minimized [--profile]），使其立即生效。
        if (autoApplyBefore != _autoApplyCheck.IsOn && _autostartCheck.IsOn) ApplyAutostart(true);
    }

    // ---------------- 个性化 ----------------

    private FrameworkElement BuildAppearanceCard()
    {
        var card = Ui.Card("个性化", out var body);

        body.Children.Add(Ui.T("应用主题", 14, semi: true));
        body.Children.Add(Ui.Muted("选择 Co-Volt 的亮色或暗色外观；选择“跟随系统”后，会随 Windows 的深浅色设置自动切换。"));
        var tileHost = new Border { HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 10, 0, 2), Child = _themeTiles };
        body.Children.Add(tileHost);
        body.Children.Add(_themeStatus);
        body.Children.Add(Divider());

        // 主题色跟随系统
        var followRow = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 2, 0, 4) };
        followRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        followRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fs = Ui.V(1);
        fs.Children.Add(Ui.T("主题色跟随系统", 13));
        fs.Children.Add(Ui.Muted("自动使用 Windows“个性化 → 颜色”中的主题色（强调色），在系统中更改后立即同步"));
        followRow.Children.Add(fs);
        _accentFollowCheck.OnContent = ""; _accentFollowCheck.OffContent = ""; _accentFollowCheck.MinWidth = 0; _accentFollowCheck.VerticalAlignment = VerticalAlignment.Center;
        _accentFollowCheck.Toggled += (_, _) => OnAccentFollowChanged();
        Grid.SetColumn(_accentFollowCheck, 1);
        followRow.Children.Add(_accentFollowCheck);
        body.Children.Add(followRow);

        // 系统主题色行
        _systemAccentRow.Background = ThemeService.Brush("ControlFillBrush");
        _systemAccentRow.BorderBrush = ThemeService.Brush("CardStrokeBrush");
        _systemAccentRow.BorderThickness = new Thickness(1);
        _systemAccentRow.Margin = new Thickness(0, 6, 0, 6);
        var sg = new Grid { ColumnSpacing = 12 };
        sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _systemAccentSwatch.BorderBrush = ThemeService.Brush("CardStrokeBrush");
        sg.Children.Add(_systemAccentSwatch);
        var st = Ui.V(1);
        st.Children.Add(Ui.T("系统主题色", 13));
        st.Children.Add(_systemAccentText);
        Grid.SetColumn(st, 1); sg.Children.Add(st);
        var openColor = Ui.Btn("打开系统颜色设置", (_, _) => OpenColorSettings());
        openColor.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(openColor, 2); sg.Children.Add(openColor);
        _systemAccentRow.Child = sg;
        body.Children.Add(_systemAccentRow);

        // 自定义主题色
        _customAccentPanel.Margin = new Thickness(0, 6, 0, 6);
        _customAccentPanel.Children.Add(Ui.Muted("自定义主题色（点击色块立即生效；先点一个色块，再点“自定义颜色…”可修改该槽位）", 12));
        var ca = new WrapPanel { HorizontalSpacing = 10, VerticalSpacing = 8 };
        ca.Children.Add(_accentPanel);
        var caBtns = Ui.H(8);
        caBtns.VerticalAlignment = VerticalAlignment.Top;
        caBtns.Children.Add(Ui.Btn("自定义颜色…", async (_, _) => await PickCustomAccentAsync()));
        _accentLabel.VerticalAlignment = VerticalAlignment.Center;
        caBtns.Children.Add(_accentLabel);
        ca.Children.Add(caBtns);
        _customAccentPanel.Children.Add(ca);
        body.Children.Add(_customAccentPanel);

        body.Children.Add(Divider());

        // 背景与卡片不透明度
        body.Children.Add(Ui.T("背景与卡片不透明度", 14, semi: true));
        body.Children.Add(Ui.Muted("可为界面设置背景图片，并调整卡片不透明度；保持 100% 为默认 Mica 质感。修改后点“应用背景”。"));
        var bgRow = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6, Margin = new Thickness(0, 8, 0, 6) };
        bgRow.Children.Add(_bgPathBox);
        bgRow.Children.Add(Ui.Btn("浏览", (_, _) => PickBackground()));
        bgRow.Children.Add(Ui.Btn("内置背景", (_, _) =>
        {
            _bgPathBox.Text = Loc.Tr(BuiltinBgDisplay);
            _appearanceStatus.Text = "已选择内置背景图（点“应用背景”生效）";
        }));
        bgRow.Children.Add(Ui.Btn("清除", (_, _) =>
        {
            _bgPathBox.Text = "";
            _appearanceStatus.Text = "已清除背景图（点“应用背景”生效）";
        }));
        body.Children.Add(bgRow);

        body.Children.Add(SliderRow("卡片不透明度", _cardOpacity, _cardOpacityText));
        _cardOpacity.ValueChanged += (_, e) => _cardOpacityText.Text = $"{(int)e.NewValue}%";

        var applyRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        applyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        applyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var applyBtn = Ui.Btn("应用背景", (_, _) => ApplyAppearance());
        applyBtn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(applyBtn, 0); applyRow.Children.Add(applyBtn);
        _appearanceStatus.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_appearanceStatus, 1); applyRow.Children.Add(_appearanceStatus);
        body.Children.Add(applyRow);
        return card;
    }

    private static FrameworkElement Divider() => new Border { Height = 1, Background = ThemeService.Brush("DividerBrush"), Margin = new Thickness(0, 10, 0, 10) };

    private static FrameworkElement SliderRow(string label, Slider slider, TextBlock value)
    {
        var g = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Ui.T(label, 13, "TextSecondaryBrush"));
        Grid.SetColumn(slider, 1); g.Children.Add(slider);
        Grid.SetColumn(value, 2); g.Children.Add(value);
        return g;
    }

    private void Reload()
    {
        _loading = true;
        try
        {
            var cfg = State.Config;
            string languageMode = Loc.NormalizeMode(cfg.Get("UI", "language", "system"));
            _loading = true;
            _languageCombo.SelectedIndex = 0;
            for (int i = 0; i < _languageCombo.Items.Count; i++)
                if (_languageCombo.Items[i] is ComboBoxItem lit && (string?)lit.Tag == languageMode) _languageCombo.SelectedIndex = i;
            _languageStatus.Text = languageMode == Loc.ModeSystem
                ? Loc.Pick(
                    $"正在跟随系统：Windows 首选界面语言为{Loc.SystemLanguageName}，Co-Volt 使用{Loc.EffectiveLanguageName}界面；修改 Windows 显示语言并重新登录后会自动同步。",
                    $"Following system: Windows prefers {Loc.SystemLanguageName}; Co-Volt is using {Loc.EffectiveLanguageName}. It syncs after you change the Windows display language and sign in again.")
                : Loc.Pick(
                    $"已固定为{Loc.EffectiveLanguageName}界面（不随 Windows 语言切换）。",
                    $"Fixed to {Loc.EffectiveLanguageName} (does not follow the Windows display language).");

            int interval = cfg.GetInt("UI", "interval", 1000);
            _intervalCombo.SelectedIndex = 1;
            for (int i = 0; i < _intervalCombo.Items.Count; i++)
                if (_intervalCombo.Items[i] is ComboBoxItem it && it.Tag is int ms && ms == interval) _intervalCombo.SelectedIndex = i;

            _runningBackend = BackendFactory.Normalize(State.ActiveBackend);
            string configuredBackend = BackendFactory.Normalize(cfg.Get("UI", "backend", "winring0"));
            SelectBackend(configuredBackend);
            _backendRestartBtn.Visibility = configuredBackend == _runningBackend ? Visibility.Collapsed : Visibility.Visible;

            _trayCheck.IsOn = cfg.GetBool("UI", "tray", true);
            _autoMinCheck.IsOn = cfg.GetBool("UI", "auto_min", false);
            _riskCheck.IsOn = cfg.GetBool("UI", "risk_tip", true);
            _guideCheck.IsOn = cfg.GetBool("UI", "show_guide", false);
            _noToastCheck.IsOn = cfg.GetBool("UI", "no_toast", false);
            _inpOutCheck.IsOn = cfg.GetBool("UI", "inpout", false);
            _logCheck.IsOn = cfg.GetBool("UI", "log", false);
            _autoApplyCheck.IsOn = cfg.GetBool("UI", "auto_apply", false);
            _autostartCheck.IsOn = cfg.GetBool("UI", "autostart", false);
            _ = RefreshAutostartEnabledAsync();
            _hwWarnCheck.IsOn = cfg.GetBool("UI", "hw_warn", true);
            RefreshProfileList();
            _profileStatus.Text = State.ProfileName.Length > 0 ? $"当前配置文件：{State.ProfileName}" : "当前使用默认配置 Co-Volt.ini";

            // 个性化
            _themeMode = ThemeService.EffectiveMode(ParseMode(cfg.Get("UI", "theme", "system")));
            _accentFollow = ThemeService.EffectiveFollow(cfg.GetBool("UI", "accent_follow_system", true));
            _accent = ThemeService.EffectiveAccent(ThemeService.NormalizeHex(cfg.Get("UI", "accent", ""), ThemeService.DefaultAccentHex));
            _accentFollowCheck.IsOn = _accentFollow;
            RebuildAccentSwatches(cfg.Get("UI", "accent_presets", ""));
            UpdateAccentSection();
            RebuildThemeTiles();
            UpdateThemeStatus();

            string bg = cfg.Get("UI", "bg_image", "");
            _bgPathBox.Text = bg.Length == 0 ? "" : bg == "@builtin" || bg.StartsWith("@builtin", StringComparison.OrdinalIgnoreCase) ? Loc.Tr(BuiltinBgDisplay) : bg;
            _cardOpacity.Value = Math.Clamp(cfg.GetInt("UI", "card_opacity", 100), 10, 100);
            _cardOpacityText.Text = $"{(int)_cardOpacity.Value}%";
            _appearanceStatus.Text = "主题与主题色点击即生效并自动保存；背景图与卡片不透明度修改后点“应用背景”";
        }
        finally { _loading = false; }
    }

    private static ThemeMode ParseMode(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeMode.Light,
        "dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    private static string ModeKey(ThemeMode m) => m switch { ThemeMode.Light => "light", ThemeMode.Dark => "dark", _ => "system" };

    private void SelectBackend(string value)
    {
        for (int i = 0; i < _backendCombo.Items.Count; i++)
            if (_backendCombo.Items[i] is ComboBoxItem it && (string?)it.Tag == value) { _backendCombo.SelectedIndex = i; return; }
        _backendCombo.SelectedIndex = 0;
    }

    private void SaveAccentConfig()
    {
        var cfg = State.Config;
        cfg.Set("UI", "accent_follow_system", _accentFollow, defer: true);
        cfg.Set("UI", "accent", _accent, defer: true);
        cfg.Set("UI", "accent_presets", string.Join(",", _accentPresets), defer: true);
        cfg.Save();
        ThemeService.Apply(cfg);
    }

    private void SelectTheme(ThemeMode mode)
    {
        if (_loading) return;
        _themeMode = mode;
        State.Config.Set("UI", "theme", ModeKey(mode));
        ThemeService.Apply(State.Config);   // Changed → MainWindow 重建页面
    }

    private void UpdateThemeStatus()
    {
        string sys = ThemeService.SystemIsDark ? "深色" : "浅色";
        string eff = ThemeService.IsDark ? "深色" : "浅色";
        _themeStatus.Text = _themeMode switch
        {
            ThemeMode.System => $"正在跟随系统：Windows 当前为{sys}模式，Co-Volt 使用{eff}主题；在 Windows 中切换深浅色后会自动同步。",
            _ => $"已固定为{eff}主题（Windows 当前为{sys}模式，不随系统切换）。",
        };
    }

    private void RebuildThemeTiles()
    {
        _themeTiles.Children.Clear();
        foreach (var (mode, label, tip) in new[]
                 {
                     (ThemeMode.Light, "浅色", "始终使用亮色外观"),
                     (ThemeMode.Dark, "深色", "始终使用暗色外观"),
                     (ThemeMode.System, "跟随系统", "随 Windows 的深浅色设置自动切换"),
                 })
            _themeTiles.Children.Add(BuildThemeTile(mode, label, tip, _themeMode == mode));
    }

    private FrameworkElement BuildThemeTile(ThemeMode mode, string label, string tip, bool selected)
    {
        bool dark = mode == ThemeMode.Dark;
        FrameworkElement art;
        if (mode == ThemeMode.System)
        {
            var split = new Grid { Width = 132, Height = 76, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            var leftHost = new Canvas { Width = 66, Height = 76, }; leftHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 66, 76) };
            leftHost.Children.Add(BuildPreviewArt(false, ThemeService.RawAccent));
            var rightHost = new Canvas { Width = 66, Height = 76 }; rightHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 66, 76) };
            var rightArt = BuildPreviewArt(true, ThemeService.RawAccent);
            Canvas.SetLeft(rightArt, -66);
            rightHost.Children.Add(rightArt);
            Grid.SetColumn(rightHost, 1);
            split.Children.Add(leftHost); split.Children.Add(rightHost);
            art = split;
        }
        else art = BuildPreviewArt(dark, ThemeService.RawAccent);

        var previewClip = new Border
        {
            Width = 132, Height = 76, CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = art,
        };
        previewClip.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 132, 76) };
        var accent = ThemeService.Brush("AccentBrush");
        var frame = new Border
        {
            Width = 140, Height = 84, CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? accent : ThemeService.Brush("CardStrokeBrush"),
            Background = ThemeService.Brush("CardBrush"),
            Child = previewClip,
        };
        var labelRow = new Grid { Margin = new Thickness(2, 6, 2, 0), ColumnSpacing = 4 };
        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labelRow.Children.Add(new TextBlock
        {
            Text = Loc.Tr(label), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeService.Brush("TextPrimaryBrush"),
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        });
        var badge = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
            Background = selected ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            Child = new FontIcon { Glyph = "\uE73E", FontSize = 10, Foreground = ThemeService.Brush("OnAccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Grid.SetColumn(badge, 1);
        labelRow.Children.Add(badge);

        var stack = Ui.V(0);
        stack.Children.Add(frame);
        stack.Children.Add(labelRow);

        var btn = new Button
        {
            Content = stack, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4),
            HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        ToolTipService.SetToolTip(btn, Loc.Tr(tip));
        btn.Click += (_, _) => SelectTheme(mode);
        return btn;
    }

    private static Canvas BuildPreviewArt(bool dark, WinColor accent)
    {
        WinColor win = dark ? Color.FromArgb(255, 0x20, 0x20, 0x20) : Color.FromArgb(255, 0xF3, 0xF3, 0xF3);
        WinColor pane = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xE7, 0xE7, 0xE7);
        WinColor card = dark ? Color.FromArgb(255, 0x2E, 0x2E, 0x2E) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        WinColor cardStroke = dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00);
        WinColor navLine = dark ? Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00);
        WinColor navSel = dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00);
        WinColor textA = dark ? Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD9, 0x00, 0x00, 0x00);
        WinColor textB = dark ? Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x59, 0x00, 0x00, 0x00);

        var canvas = new Canvas { Width = 132, Height = 76, Background = new SolidColorBrush(win) };
        void Rect(double x, double y, double w, double h, WinColor fill, double radius = 0, WinColor? stroke = null)
        {
            var sh = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = w, Height = h, Fill = new SolidColorBrush(fill), RadiusX = radius, RadiusY = radius,
            };
            if (stroke.HasValue) { sh.Stroke = new SolidColorBrush(stroke.Value); sh.StrokeThickness = 1; }
            Canvas.SetLeft(sh, x); Canvas.SetTop(sh, y);
            canvas.Children.Add(sh);
        }
        Rect(0, 0, 30, 76, pane);
        Rect(6, 12, 21, 12, navSel, 2.5);
        Rect(6, 15, 2.2, 6, accent, 1.1);
        Rect(12, 16.2, 10, 3.2, navLine, 1.6);
        for (int i = 0; i < 3; i++) Rect(11, 31 + i * 11, 14, 2.6, navLine, 1.3);
        Rect(37, 9, 86, 27, card, 3, cardStroke);
        Rect(43, 14, 34, 3.4, textA, 1.7);
        Rect(43, 21.5, 52, 2.6, textB, 1.3);
        Rect(96, 14.5, 21, 7.5, accent, 2);
        Rect(37, 42, 86, 25, card, 3, cardStroke);
        Rect(43, 47, 28, 3.4, textA, 1.7);
        Rect(43, 53.5, 40, 2.6, textB, 1.3);
        Rect(103, 48, 14, 7.5, accent, 3.75);
        var knob = new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(Microsoft.UI.Colors.White) };
        Canvas.SetLeft(knob, 110.8); Canvas.SetTop(knob, 49.25);
        canvas.Children.Add(knob);
        return canvas;
    }

    private void OnAccentFollowChanged()
    {
        if (_loading) return;
        _accentFollow = _accentFollowCheck.IsOn;
        SaveAccentConfig();
        _appearanceStatus.Text = _accentFollow
            ? $"主题色已设为跟随系统（{ThemeService.ToHex(ThemeService.RawAccent)}）"
            : $"主题色已切换为自定义色 {_accent}";
    }

    private void OpenColorSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:colors") { UseShellExecute = true }); }
        catch (Exception ex) { _appearanceStatus.Text = "无法打开系统设置：" + ex.Message; }
    }

    private void UpdateAccentSection()
    {
        _accentFollowCheck.IsOn = _accentFollow;
        _systemAccentRow.Visibility = _accentFollow ? Visibility.Visible : Visibility.Collapsed;
        _customAccentPanel.Visibility = _accentFollow ? Visibility.Collapsed : Visibility.Visible;
        if (_accentFollow)
        {
            WinColor sc = ThemeService.SystemAccentColor;
            _systemAccentSwatch.Background = new SolidColorBrush(sc);
            string modeText = ThemeService.SystemIsDark ? "暗色" : "亮色";
            _systemAccentText.Text = $"当前系统主题色 {ThemeService.ToHex(sc)}（系统为{modeText}模式），Co-Volt 已自动跟随";
        }
        _accentLabel.Text = _accent;
    }

    private void RebuildAccentSwatches(string saved)
    {
        var valid = new List<string>();
        foreach (string raw in saved.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string c = ThemeService.NormalizeHex(raw, "");
            if (c.Length > 0 && !valid.Contains(c)) valid.Add(c);
        }
        foreach (string c in DefaultAccents)
        {
            if (valid.Count >= 10) break;
            if (!valid.Contains(c)) valid.Add(c);
        }
        if (!valid.Contains(_accent) && valid.Count >= 10) valid[^1] = _accent;
        _accentPresets.Clear();
        _accentPresets.AddRange(valid.Take(10));
        _selectedPreset = Math.Max(0, _accentPresets.FindIndex(c => c == _accent));

        _accentPanel.Children.Clear();
        for (int i = 0; i < _accentPresets.Count; i++)
        {
            string color = _accentPresets[i];
            int idx = i;
            bool selected = color == _accent;
            WinColor col = ThemeService.ParseHex(color, Color.FromArgb(255, 128, 128, 128));
            var check = new FontIcon
            {
                Glyph = "\uE73E", FontSize = 13,
                Foreground = new SolidColorBrush(ThemeService.Darken(col, 0.8).R + ThemeService.Darken(col, 0.8).G + ThemeService.Darken(col, 0.8).B > 300 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            };
            var swatch = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(col), Child = check,
            };
            var ring = new Button
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(8), Padding = new Thickness(3),
                BorderThickness = new Thickness(selected ? 2 : 0),
                BorderBrush = selected ? ThemeService.Brush("TextPrimaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = swatch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            ToolTipService.SetToolTip(ring, $"主题色槽位 {i + 1}：{color}（点击立即选用；选中后点“自定义颜色…”可修改该槽位）");
            ring.Click += (_, _) => SelectAccentSwatch(idx, color);
            _accentPanel.Children.Add(ring);
        }
        _accentLabel.Text = _accent;
    }

    private void SelectAccentSwatch(int idx, string color)
    {
        if (_loading) return;
        _accent = color;
        _selectedPreset = idx;
        _accentFollow = false;
        SaveAccentConfig();
        _appearanceStatus.Text = $"主题色已切换为 {_accent} 并保存";
    }

    private async Task PickCustomAccentAsync()
    {
        if (App.MainWin is null) return;
        string? picked = await Dialogs.PickColorAsync(App.MainWin, _accent, "选择自定义主题色");
        if (string.IsNullOrEmpty(picked)) return;
        string hex = ThemeService.NormalizeHex(picked, "");
        if (hex.Length == 0) return;
        if (_selectedPreset < 0 || _selectedPreset >= _accentPresets.Count) _selectedPreset = 0;
        if (_accentPresets.Count == 0) _accentPresets.Add(hex);
        else _accentPresets[_selectedPreset] = hex;
        _accent = hex;
        _accentFollow = false;
        SaveAccentConfig();
        _appearanceStatus.Text = $"已将第 {_selectedPreset + 1} 个主题色槽位改为 {hex} 并立即生效";
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct OPENFILENAMEW
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public IntPtr lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public IntPtr lpstrInitialDir;
        public IntPtr lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public IntPtr lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public IntPtr lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [System.Runtime.InteropServices.DllImport("comdlg32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

    /// <summary>打开文件管理器选择文件（提权进程下 WinRT FileOpenPicker 不可用，使用纯 blittable 的 Win32 OPENFILENAMEW）。</summary>
    private static string PickOpenFile(string filterText, string title)
    {
        const int fileChars = 32768;
        IntPtr filter = IntPtr.Zero, file = IntPtr.Zero, titlePtr = IntPtr.Zero;
        try
        {
            filter = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(filterText);
            file = System.Runtime.InteropServices.Marshal.AllocHGlobal(fileChars * sizeof(char));
            System.Runtime.InteropServices.Marshal.WriteInt16(file, 0);
            titlePtr = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(title);
            var ofn = new OPENFILENAMEW
            {
                lStructSize = System.Runtime.InteropServices.Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = App.MainWin is null ? IntPtr.Zero : WinRT.Interop.WindowNative.GetWindowHandle(App.MainWin),
                lpstrFilter = filter,
                lpstrFile = file,
                nMaxFile = fileChars,
                lpstrTitle = titlePtr,
                Flags = unchecked((int)(0x00080000 | 0x00001000 | 0x00000800 | 0x00000004 | 0x00000008)),
            };
            if (!GetOpenFileNameW(ref ofn)) return "";
            return System.Runtime.InteropServices.Marshal.PtrToStringUni(file)?.Trim() ?? "";
        }
        finally
        {
            if (filter != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeHGlobal(filter);
            if (file != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeHGlobal(file);
            if (titlePtr != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeHGlobal(titlePtr);
        }
    }

    private void PickBackground()
    {
        try
        {
            string path = PickOpenFile("图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)\0*.png;*.jpg;*.jpeg;*.bmp;*.webp\0所有文件 (*.*)\0*.*\0\0", "选择背景图片");
            if (path.Length == 0) return;
            _bgPathBox.Text = path;
            _appearanceStatus.Text = "已选择背景图（点“应用背景”生效）";
        }
        catch (Exception ex) { _appearanceStatus.Text = "无法打开文件选择器：" + ex.Message; }
    }

    private void ApplyAppearance()
    {
        string bg = _bgPathBox.Text.Trim();
        if (bg.StartsWith("@builtin", StringComparison.OrdinalIgnoreCase)) bg = "@builtin";
        else if (bg.Length > 0 && !File.Exists(bg))
        {
            _appearanceStatus.Text = "找不到背景图片文件：" + bg;
            return;
        }
        var cfg = State.Config;
        cfg.Set("UI", "bg_image", bg, defer: true);
        cfg.Set("UI", "card_opacity", (int)_cardOpacity.Value, defer: true);
        cfg.Save();
        App.MainWin?.RefreshAppearance();
        _appearanceStatus.Text = "背景图与卡片不透明度已应用并保存";
    }

    // ---------------- 自启参数 / 配置文件 ----------------

    private static string ExePath() => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Co-Volt.exe");

    private string AutostartArgs()
    {
        var cfg = State.Config;
        string profile = cfg.Get("UI", "autostart_profile", "");
        // 是否自动套用已保存设置由配置 UI.auto_apply 决定（MainWindow 读取它判断）：
        // 命令行不再携带 --apply，否则关掉 auto_apply 后自启仍会被 --apply 强制应用。
        return profile.Length > 0 ? $"--minimized --profile \"{profile}\"" : "--minimized";
    }

    private void ApplyAutostart(bool enable) => _ = ApplyAutostartAsync(enable);

    /// <summary>计划任务创建/删除走 schtasks + PowerShell，耗时可到数秒；放到后台线程执行，避免修改设置时 UI 冻结。</summary>
    private async Task ApplyAutostartAsync(bool enable)
    {
        string exe = ExePath();
        string args = AutostartArgs();
        _maintenanceStatus.Text = Loc.Pick("正在更新开机自启…", "Updating autostart...");
        var (ok, msg) = await Task.Run(() => AppConfig.SetAutostart(enable, exe, args));
        if (!ok)
        {
            _maintenanceStatus.Text = "设置自启失败：" + msg.Replace('\n', ' ');
            return;
        }
        _maintenanceStatus.Text = enable
            ? $"已启用：{AppConfig.TaskName} → {exe} {args}"
            : "已关闭开机自启";
    }

    private async Task RefreshAutostartEnabledAsync()
    {
        bool enabled = await Task.Run(AppConfig.IsAutostartEnabled);
        _loading = true;
        try { _autostartCheck.IsOn = enabled; }
        finally { _loading = false; }
    }

    // ---------------- 配置文件 ----------------

    private FrameworkElement BuildProfileCard()
    {
        var card = Ui.Card("配置文件（Profiles）", out var body);

        // 开机自启加载的配置（原“开机自启”卡片并入本卡片；自启开关已移至“常规”卡片）
        var r0 = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        r0.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        r0.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l0 = Ui.T("自启加载的配置文件", 13, "TextSecondaryBrush");
        l0.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(l0, 0); r0.Children.Add(l0);
        _autostartProfileCombo.SelectionChanged += async (_, _) =>
        {
            if (_loading || _autostartProfileCombo.SelectedItem is not ComboBoxItem it || it.Tag is not string name) return;
            State.Config.Set("UI", "autostart_profile", name);
            RefreshAutostartConfigPath();
            if (await Task.Run(AppConfig.IsAutostartEnabled))
            {
                await ApplyAutostartAsync(true);
                _maintenanceStatus.Text = $"自启配置已切换为：{(name.Length > 0 ? name : "默认")}";
            }
        };
        _autostartProfileCombo.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_autostartProfileCombo, 1); r0.Children.Add(_autostartProfileCombo);
        body.Children.Add(r0);
        body.Children.Add(_configPathText);
        body.Children.Add(Divider());

        // 描述在上、输入框在下、操作按钮再下一行（与 HWP / EPP 控件同一上下结构）
        var r1 = Ui.V(6);
        r1.Margin = new Thickness(0, 2, 0, 10);
        r1.Children.Add(Ui.T("已保存配置", 13, "TextSecondaryBrush"));
        r1.Children.Add(_profileBox);
        var r1Btns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        r1Btns.Children.Add(Ui.Btn("浏览", (_, _) =>
        {
            string path;
            try { path = PickOpenFile("配置文件 (*.ini)\0*.ini\0所有文件 (*.*)\0*.*\0\0", "选择配置文件"); }
            catch (Exception ex) { _profileStatus.Text = "无法打开文件选择器：" + ex.Message; return; }
            if (path.Length == 0) { _profileStatus.Text = "未选择配置文件"; return; }
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length == 0) { _profileStatus.Text = "配置文件名无效"; return; }
            string target = AppConfig.ProfilePath(name);
            try
            {
                // 选中的文件若不在 profiles 目录内，导入到 profiles 目录，保持与下拉框/删除/自启选择一致。
                if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, target, overwrite: true);
            }
            catch (Exception ex) { _profileStatus.Text = $"导入配置文件失败：{ex.Message}"; return; }
            State.SwitchProfile(name);
            RefreshProfileList();
            _profileBox.Text = name;
            _profileStatus.Text = $"已加载配置文件：{name}（各页面已按配置刷新，点击“应用”后生效）";
        }));
        r1Btns.Children.Add(Ui.Btn("加载", (_, _) =>
        {
            string name = _profileBox.Text.Trim();
            if (name.Length == 0) { _profileStatus.Text = "请先在输入框填写配置文件名称"; return; }
            State.SwitchProfile(name);
            _profileStatus.Text = $"已加载配置文件：{name}（各页面已按配置刷新，点击“应用”后生效）";
            RefreshProfileList();
        }));
        r1Btns.Children.Add(Ui.Btn("删除", async (_, _) =>
        {
            string name = _profileBox.Text.Trim();
            if (name.Length == 0) { _profileStatus.Text = "请先填写要删除的配置文件名称"; return; }
            if (App.MainWin is null) return;
            if (!await Ui.ConfirmAsync(App.MainWin, "删除配置文件", $"确定删除配置文件「{name}」吗？\n删除后无法恢复。", "删除", "取消")) return;
            State.DeleteProfile(name);
            if (State.Config.Get("UI", "autostart_profile", "") == name)
            {
                State.Config.Set("UI", "autostart_profile", "");
                if (await Task.Run(AppConfig.IsAutostartEnabled)) await ApplyAutostartAsync(true);
            }
            RefreshProfileList();
            _profileStatus.Text = $"已删除配置文件：{name}";
        }));
        r1.Children.Add(r1Btns);
        body.Children.Add(r1);

        var r2 = Ui.V(6);
        r2.Children.Add(Ui.T("保存", 13, "TextSecondaryBrush"));
        r2.Children.Add(_profileNameBox);
        var r2Btns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        r2Btns.Children.Add(Ui.Btn("保存当前配置为配置文件", (_, _) =>
        {
            string name = _profileNameBox.Text.Trim();
            if (name.Length == 0)
            {
                State.Config.Save();
                _profileStatus.Text = "已保存为默认配置 Co-Volt.ini";
                return;
            }
            foreach (char c in Path.GetInvalidFileNameChars())
                if (name.Contains(c)) { _profileStatus.Text = "名称包含非法字符"; return; }
            State.SaveProfile(name);
            RefreshProfileList();
            _profileBox.Text = name;
            _profileStatus.Text = $"已保存配置文件：{name}";
        }));
        r2Btns.Children.Add(Ui.Btn("切回默认配置", (_, _) =>
        {
            State.SwitchProfile("");
            RefreshProfileList();
            _profileStatus.Text = "已切回默认配置 Co-Volt.ini";
        }));
        r2.Children.Add(r2Btns);
        body.Children.Add(r2);
        body.Children.Add(Ui.Muted("不输入配置文件名称时，保存为默认配置。", 11.5));
        body.Children.Add(_profileStatus);
        return card;
    }

    /// <summary>动态显示自启实际加载的配置文件路径（随自启配置选择切换）。</summary>
    private void RefreshAutostartConfigPath()
    {
        string name = State.Config.Get("UI", "autostart_profile", "");
        string path = name.Length > 0 ? AppConfig.ProfilePath(name) : AppConfig.DefaultConfigPath();
        _configPathText.Text = Loc.Tr("自启加载的配置文件路径: ") + path;
    }

    private void RefreshProfileList()
    {
        var profiles = AppConfig.ListProfiles();
        _profileBox.PlaceholderText = profiles.Count > 0
            ? Loc.Tr("输入配置文件名称（已有：") + string.Join("、", profiles) + "）"
            : Loc.Tr("输入配置文件名称");

        string autoProfile = State.Config.Get("UI", "autostart_profile", "");
        _autostartProfileCombo.Items.Clear();
        _autostartProfileCombo.Items.Add(new ComboBoxItem { Content = Loc.Tr("默认（Co-Volt.ini）"), Tag = "" });
        foreach (string p in profiles) _autostartProfileCombo.Items.Add(new ComboBoxItem { Content = p, Tag = p });
        foreach (var o in _autostartProfileCombo.Items)
            if (o is ComboBoxItem it && (string?)it.Tag == autoProfile) { _autostartProfileCombo.SelectedItem = it; break; }
        if (_autostartProfileCombo.SelectedItem is null) _autostartProfileCombo.SelectedIndex = 0;
        RefreshAutostartConfigPath();
    }

    // ---------------- 维护 / 说明 / 关于 ----------------

    private FrameworkElement BuildMaintenanceCard()
    {
        var card = Ui.Card("维护", out var body);
        var wrap = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        wrap.Children.Add(Ui.Btn("打开程序目录", (_, _) => OpenInExplorer(AppContext.BaseDirectory)));
        wrap.Children.Add(Ui.Btn("打开配置目录", (_, _) => OpenInExplorer(CoVolt.Core.AppPaths.ConfigDir)));
        wrap.Children.Add(Ui.Btn("打开日志目录", (_, _) => OpenInExplorer(CoVolt.Core.AppPaths.LogsDir)));
        wrap.Children.Add(Ui.Btn("查看启动日志", (_, _) =>
        {
            string log = Path.Combine(CoVolt.Core.AppPaths.LogsDir, "Co-Volt-startup.log");
            if (!File.Exists(log)) { _maintenanceStatus.Text = "尚未生成启动日志"; return; }
            try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{log}\"") { UseShellExecute = true }); } catch { }
        }));
        wrap.Children.Add(Ui.Btn("重新加载配置", (_, _) =>
        {
            State.ReloadConfig(State.ProfileName);
            _maintenanceStatus.Text = "已重新加载配置";
        }));
        wrap.Children.Add(Ui.Btn("保存全部设置", (_, _) =>
        {
            State.Config.Save();
            _maintenanceStatus.Text = $"已保存全部设置到 {State.Config.Path}";
        }));
        wrap.Children.Add(Ui.Btn("应用全部并卸载驱动", async (_, _) =>
        {
            if (App.MainWin is null) return;
            if (!await Ui.ConfirmAsync(App.MainWin, "应用全部并卸载驱动", "将先应用当前配置，然后停止并删除 CoVoltWinRing0 驱动服务，并直接退出 Co-Volt。\n设置会保留在硬件寄存器中，直到重启或断电。是否继续？", "应用并退出", "取消")) return;
            string msg = State.ApplyAllAndUnload();
            await Ui.InfoAsync(App.MainWin, "应用全部并卸载驱动", msg);
            App.MainWin.Quit();
        }));
        wrap.Children.Add(Ui.Btn("使用说明", (_, _) => UsageWindow.ShowHelp()));
        body.Children.Add(wrap);
        body.Children.Add(_maintenanceStatus);
        return card;
    }

    // 说明卡正文沿用 Python 版 covolt/pages_info.py 的设置页“说明”，并按 C# 版实际行为与中英文界面同步。
    private const string NotesText =
        "InpOutX64 是可选组件，默认不加载；开启后才启用端口 I/O 与物理内存页面（与 MSR 通道无关）。\n" +
        "配置自动保存：功耗页、电压页、V/F 曲线页与 OC Mailbox 页点击“应用 / 应用并保存”时写入当前配置文件；设置页开关、语言、主题、背景等改动即写。\n" +
        "目录说明：config\\ 存放 Co-Volt.ini 与 profiles\\ 配置文件；logs\\ 存放启动日志 Co-Volt-startup.log（每次启动初始化）与按天 CSV 日志。\n" +
        "更新说明：更新 / 换版本时只需把旧目录的 config\\ 文件夹复制到新版 exe 同级目录，\n" +
        "所有调校参数和方案原样保留，无需重新设置。\n" +
        "通道受限时（如 PawnIO、iocbios2、实验性 IPF 或所选通道不支持某个寄存器）读取与保存都会跳过写不进去的项（倍频 / 环形总线 / E 核倍频 / HWP / C1E / EPB /\n" +
        "PROCHOT / TjMax 等），不会用默认值覆盖你在 WinRing0 下调好的参数；切回 WinRing0 启动即可原样读回。\n" +
        "开机自启使用计划任务（最高权限），登录即启动且不弹 UAC；若被安全软件拦截，请在任务计划程序里允许。\n" +
        "各 MSR 通道均需加载内核驱动（或调用已有内核服务），可能与第三方安全软件互相影响；\n" +
        "是否使用请遵循系统及服务提供方规定。如需主动卸载驱动，可点“应用全部并卸载驱动”：\n" +
        "该按钮会先应用当前配置、卸载 CoVoltWinRing0 驱动并直接完全退出 Co-Volt（托盘图标一并消失），下次打开时按需重新加载。\n\n" +
        "【各数据通道支持的功能】\n" +
        "· Co-Volt WinRing0（自带，首次运行自动释放并创建 CoVoltWinRing0 服务）\n" +
        "  支持：FIVR 6 域电压偏移读写、PL1/PL2/Tau、PL4、P/E 核倍频、环形总线倍频与最小/最大、环形总线降档、IccMax、V/F 点、\n" +
        "        C1E / SpeedStep / PROCHOT 偏移 / 时钟调制、HWP（EPP、最小/最大、定频）、每核频率/温度/负载、封装功耗与温度、限制原因、\n" +
        "        微码读取（MSR 0x8B）、AVX 倍频偏移与电压保护带、TVB/eTVB/RSR、核显 / 核显非切片 / 环形总线最大倍频、VccIN 电压覆写、\n" +
        "        TVB 温度表、P/E 核分核倍频、P/E 核分核降压与电压覆写\n" +
        "  限制：驱动常驻；Win11 开启“内存完整性（内核隔离）”时可能加载失败，也可能与第三方安全软件冲突\n" +
        "· PawnIO（需自行安装官方驱动；不随包分发安装器）\n" +
        "  支持：上面除“微码读取”、内存 SPD / DDR5 XMP 和部分寄存器以外的全部功能；微码读不到时自动回退到注册表查询\n" +
        "  限制：不提供端口 I/O 与物理内存读写（这两项由可选组件 InpOutX64 提供）；部分模块版本拒绝访问倍频（0x1AD/0x650/0x620）、\n" +
        "        HWP（0x770~0x774）与限制原因（0x64F），此时对应项会标注不可用；每次调用延迟高于 WinRing0\n" +
        "  优点：驱动由第三方签名，兼容安全启动与内存完整性；实际可用性取决于系统安全策略与第三方安全软件配置\n" +
        "· iocbios2 独立通道（理论 8–14 代酷睿）：随包附带驱动三件套与仅驱动安装脚本，已有 iocbios2 内核服务时直接启动复用、\n" +
        "  不覆盖原驱动；未注册的干净机器首次使用自动注册 iocbios2 内核服务（仅驱动，不安装原厂调校程序）；\n" +
        "  与 WinRing0 / PawnIO 互斥，需要管理员权限；可访问寄存器范围以 iocbios2 实际放行为准；内存 SPD / DDR5 XMP 仅此通道支持；请勿对外分发相关 Intel 驱动文件\n" +
        "· 实验性功能：IPF 独立通道（Ultra 200S/HX 含 Plus 适用，未做兼容性实测）：随包附带 IPF 运行库与官方驱动包，\n" +
        "  已有 ipfsvc / ipf_cpu 服务时直接启动复用；干净机器首次使用自动仅安装 IPF 驱动并注册服务；需在设置页手动选择并重启生效；\n" +
        "  仅支持 IPF 公开的节点功能（PL1/PL2 功耗墙、IccMax 核心 / 核显、整包 OC Mailbox 命令、电压 / V/F、倍频与环形总线单值上限节点），\n" +
        "  不支持 PL4、环形总线降档、SPD/XMP、分核直写与裸 MSR，BIOS 未开放 OCMB 或平台不匹配时不可用；请勿对外分发相关 Intel 文件\n" +
        "· InpOutX64（可选）：仅用于 MMIO 功耗墙（0xFEDC0000+0x59A0）、实测外频 BCLK（0xFEDC0000+0x5F60）、端口 I/O 与物理内存读写\n\n" +
        "【已验证功能】\n" +
        "FIVR 6 个电压域偏移（支持降压 / 加压 -1000..+1000mV，读-改-写，读数与 HWiNFO 同口径）、PL1/PL2/Tau、PL4、P/E 核倍频、\n" +
        "环形总线倍频与最小/最大、PROCHOT 偏移、温度墙 TjMax（写入无效时自动只读）、V/F 点、IccMax、微码显示、每核频率/温度/负载、\n" +
        "封装功耗/温度、核心电压、限制原因窗口（核心 / 核显 / 环形总线）、OC Mailbox 高级调校（AVX 倍频偏移与电压保护带、TVB/eTVB/RSR、\n" +
        "分核倍频、分核降压、电压覆写、SPD/XMP）与各通道命令路径。\n\n" +
        "【风险提示】\n" +
        "所有写入都会回读校验，但不保证在极端参数下稳定；V/F 点、IccMax 与 OC Mailbox 分核参数属高阶参数，\n" +
        "误改可能导致蓝屏、无法开机或数据丢失。建议一次只改一项并做稳定性测试。\n\n" +
        "联合开发：矿场疾风　｜　DeepSeek-4.1F-1214　｜　Tencent Hunyuan-Hy4.1-flash\n" +
        "作者联系方式：QQ 1137079393\n" +
        "软件仅用于学习研究，请勿商用。";

    private const string NotesTextEn =
        "InpOutX64 is an optional component and is not loaded by default; enabling it provides port I/O and physical memory pages (independent of the MSR backend).\n" +
        "Config auto-save: the Power, Voltage, V/F Curve and OC Mailbox pages write to the current profile when you click \"Apply / Apply and save\"; Settings toggles, language, theme and background save as soon as they change.\n" +
        "Folders: config\\ holds Co-Volt.ini and profiles\\; logs\\ holds Co-Volt-startup.log (reinitialized on each start) and the daily CSV log.\n" +
        "Updating: when updating / switching versions, just copy the config\\ folder from the old directory next to the new exe;\n" +
        "all tuning parameters and profiles are kept as-is, with no need to reconfigure.\n" +
        "When a backend is limited (e.g. PawnIO, iocbios2, experimental IPF, or a register unsupported by the selected backend), reads and saves skip unsupported items (ratios / Ring / E-core ratios / HWP / C1E / EPB /\n" +
        "PROCHOT / TjMax, etc.), and values you tuned under WinRing0 are not overwritten with defaults; start again under WinRing0 to read them back unchanged.\n" +
        "Autostart uses Task Scheduler (highest privileges), starts at sign-in without UAC; if blocked by security software, allow it in Task Scheduler.\n" +
        "Every MSR backend loads a kernel driver (or uses an existing kernel service) and may interact with third-party security software;\n" +
        "use it in accordance with system and service-provider rules. To unload the driver manually, click \"Apply all and unload driver\":\n" +
        "it first applies the current settings, then unloads the CoVoltWinRing0 driver and fully exits Co-Volt (the tray icon disappears too); it reloads on demand next time.\n\n" +
        "[Features supported by each backend]\n" +
        "· Co-Volt WinRing0 (built in; extracted automatically on first run and creates the CoVoltWinRing0 service)\n" +
        "  Supports: FIVR 6-domain voltage offset read/write, PL1/PL2/Tau, PL4, P/E-core ratios, Ring ratio and min/max, Ring Down Bin, IccMax, V/F points,\n" +
        "        C1E / SpeedStep / PROCHOT offset / clock modulation, HWP (EPP, min/max, fixed frequency), per-core frequency/temperature/load, package power and temperature, limit reasons,\n" +
        "        microcode read (MSR 0x8B), AVX ratio offsets and voltage guardband, TVB/eTVB/RSR, GT / GT Unslice / Ring max ratios, VccIN voltage override,\n" +
        "        TVB temperature table, P/E per-core ratios, P/E per-core undervolt and voltage override\n" +
        "  Limits: driver stays resident; may fail to load when Windows 11 \"Memory Integrity (Core Isolation)\" is enabled, and may conflict with third-party security software\n" +
        "· PawnIO (install the official driver yourself; no installer is bundled)\n" +
        "  Supports: everything above except microcode read, memory SPD / DDR5 XMP and some registers; falls back to a registry lookup when microcode is unavailable\n" +
        "  Limits: no port I/O or physical memory access (both provided by the optional InpOutX64 component); some module versions deny ratio registers (0x1AD/0x650/0x620),\n" +
        "        HWP (0x770~0x774) and limit reasons (0x64F), and affected items are marked unavailable; each call is slower than WinRing0\n" +
        "  Advantage: third-party signed driver, compatible with Secure Boot / Memory Integrity; actual availability depends on system security policy and third-party security software configuration\n" +
        "· iocbios2 standalone backend (theoretically 8th-14th gen Core): this package bundles the three driver files and a driver-only install script; an existing iocbios2 kernel service is started and reused without overwriting the driver;\n" +
        "  on an unregistered clean machine the iocbios2 kernel service is registered automatically on first use (driver only, no vendor tuning app installed);\n" +
        "  mutually exclusive with WinRing0 / PawnIO, requires administrator rights; accessible registers depend on what iocbios2 allows; memory SPD / DDR5 XMP is supported only by this backend; do not redistribute these Intel driver files\n" +
        "· Experimental feature: IPF standalone backend (Ultra 200S/HX incl. Plus; compatibility untested): this package bundles the IPF runtime and official driver package;\n" +
        "  an existing ipfsvc / ipf_cpu service is started and reused; on a clean machine only the IPF driver is installed and the service registered on first use; it must be selected manually in Settings, then restart to take effect;\n" +
        "  only IPF-exposed nodes are supported (PL1/PL2 power limits, IccMax core / GT, package-level OC Mailbox commands, voltage / V/F, single-value upper-limit ratio and Ring nodes);\n" +
        "  PL4, Ring Down Bin, SPD/XMP, per-core direct writes and raw MSR items are unsupported; unavailable when BIOS does not expose OCMB or the platform does not match; do not redistribute these Intel files\n" +
        "· InpOutX64 (optional): only for MMIO power limit (0xFEDC0000+0x59A0), measured BCLK (0xFEDC0000+0x5F60), port I/O and physical memory access\n\n" +
        "[Verified features]\n" +
        "FIVR 6 voltage-domain offsets (undervolt / overvolt -1000..+1000mV, read-modify-write, same readings as HWiNFO), PL1/PL2/Tau, PL4, P/E-core ratios,\n" +
        "Ring ratio and min/max, PROCHOT offset, TjMax temperature wall (auto read-only when writes have no effect), V/F points, IccMax, microcode display, per-core frequency/temperature/load,\n" +
        "package power/temperature, core voltage, limit-reason window (core / graphics / Ring), OC Mailbox advanced tuning (AVX ratio offsets and voltage guardband, TVB/eTVB/RSR,\n" +
        "per-core ratios, per-core undervolt, voltage override, SPD/XMP) and per-backend command paths.\n\n" +
        "[Risk notice]\n" +
        "Every write is verified by readback, but stability under extreme settings is not guaranteed; V/F points, IccMax and OC Mailbox per-core parameters are advanced settings,\n" +
        "and mistakes may cause a BSOD, boot failure or data loss. Change one item at a time and run stability tests.\n\n" +
        "Original joint development: KuangChangJiFeng | DeepSeek-4.1F-1214 | Tencent Hunyuan-Hy4.1-flash\n" +
        "Author contact: QQ 1137079393\n" +
        "For research and study only; do not use commercially.";
    private static FrameworkElement BuildNotesCard()
    {
        var card = Ui.Card("说明", out var body);
        // 只读长文本不使用 TextBox：TextBox 自带 PointerOver/Focused 视觉状态（背景、文字颜色、焦点底线会变）。
        // 改用 Border + ScrollViewer + TextBlock，无焦点态、无悬浮态，失焦/悬浮/点击完全一致；
        // 滚轮由 ScrollViewer 自身处理并标记 Handled，只滚动说明文本，不冒泡到外层页面。
        var text = new TextBlock
        {
            Text = Loc.IsEnglish ? NotesTextEn : NotesText,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = ThemeService.Brush("TextSecondaryBrush"),
        };
        var scroll = new ScrollViewer
        {
            Content = text,
            MinHeight = 200,
            MaxHeight = 340,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var panel = new Border
        {
            Background = ThemeService.Brush("SubtleFillBrush"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12),
            Child = scroll,
        };
        panel.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            e.Handled = true;
            int delta = e.GetCurrentPoint(panel).Properties.MouseWheelDelta;
            scroll.ChangeView(null, Math.Max(0, scroll.VerticalOffset - delta / 3.0), null);
        }), handledEventsToo: true);
        body.Children.Add(panel);
        return card;
    }

    private static FrameworkElement BuildAboutCard()
    {
        var card = Ui.Card("关于与许可", out var body);
        body.Children.Add(Ui.Muted("Co-Volt v2.0.0\n仅提供软件层面(MSR/OCMailbox)调校，使用即表示自行承担相关风险。随包组件:WinRing0(BSD-3-Clause，附带许可文本)、InpOutX64(附带许可文本)、PawnIO/IntelMSR.bin(按其原始许可)。本构建在resources\\iocbios2与resources\\ipf中随包附带iocbios2驱动与IPF运行库/驱动(仅用于本机自动注册驱动服务，请勿对外分发这些Intel专有文件)。", 12));
        return card;
    }

    private static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }
}