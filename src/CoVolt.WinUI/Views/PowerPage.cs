using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Views;

/// <summary>功耗与散热页：PL1/PL2/Tau/PL4、IccMax、P/E 倍频与 Ring、HWP/EPP/EPB、CPU 开关、TjMax、PERF_CTL。</summary>
public sealed class PowerPage : PageBase
{
    // 与 Python 版 pages_power.py / power_mix_power.py 一致：
    // PL1/PL2 上限 = 0x7FFF × 功率单位（典型 0.125W → 4095.88W，按机器动态修正）
    // Tau1/Tau2 上限 = 0x7F 时间窗满值（典型 1/1024s → 3670016s，按机器动态修正）
    // PL4 上限 = 0x1FFF × 0.125W = 1023.88W；步进 0.25，两位小数
    private const double PlMaxDefault = 4095.88, Pl4Max = 1023.88, TauMaxDefault = 3670016;
    private readonly NumericBox _pl1 = Ui.Num(45, 0, PlMaxDefault, 0.25, 2, unit: "W"),
                                _pl2 = Ui.Num(65, 0, PlMaxDefault, 0.25, 2, unit: "W");
    private readonly NumericBox _tau1 = Ui.Num(28, 0, TauMaxDefault, 0.25, 2, unit: "s"),
                                _tau2 = Ui.Num(8, 0, TauMaxDefault, 0.25, 2, unit: "s");
    private readonly NumericBox _pl4 = Ui.Num(0, 0, Pl4Max, 0.25, 2, unit: "W");

    // 按 Python 版 apply_support 策略：不支持/不可写的功能直接隐藏，而不是留着灰色控件
    private readonly Dictionary<string, List<UIElement>> _hideGroups = new();
    private readonly List<(UIElement El, Func<bool> Visible)> _supportCards = new();
    private void HideWhen(string key, params UIElement[] els)
    {
        if (!_hideGroups.TryGetValue(key, out var list)) _hideGroups[key] = list = new();
        foreach (var el in els)
        {
            // 开关已包进 ToggleRow，隐藏整行（标签 + 开关），避免只隐藏开关留下孤立标签
            UIElement target = el is ToggleSwitch && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(el) is FrameworkElement parent ? parent : el;
            list.Add(target);
        }
    }
    private void ApplySupportVisibility()
    {
        // 无后端时保留全部控件用于诊断；若此前连接过后端被隐藏过，需要恢复显示
        if (State.Backend is null)
        {
            foreach (var (el, _) in _supportCards) el.Visibility = Visibility.Visible;
            foreach (var (_, els) in _hideGroups)
                foreach (var el in els) el.Visibility = Visibility.Visible;
            _multField.Visibility = Visibility.Visible;
            return;
        }
        foreach (var (el, ok) in _supportCards)
            el.Visibility = ok() ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, els) in _hideGroups)
        {
            // key 支持 "a|b" 表示任一能力成立即显示（对应 Python apply_support 的 bool(hwp or switches)）
            bool vis = key.Split('|').Any(k => State.Support(k.Trim()));
            foreach (var el in els)
                el.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
        }
        // 对应 Python apply_support / _sync_hwp_controls / _sync_mult_box：
        // 读能力决定显隐，写能力决定启用/只读；通道只读（如 PawnIO 拒绝写入）时所有写入按钮与输入框置灰
        bool ro = State.SettingsReadOnly;
        bool wRatio = !ro && State.Support("write_ratio"), wEcore = !ro && State.Support("write_ecore");
        bool wRing = !ro && State.Support("write_ring");
        bool wPl = !ro && State.Support("write_pl");
        // 「不控制 HWP」打开时整模块跳过写入（交由系统控制），仅保留读取 HWP 供查看当前生效值
        bool hwpControl = !_noHwp.IsOn && !ro;
        bool wHwp = hwpControl && State.Support("write_hwp");
        bool wIcc = !ro && State.Support("write_icc");
        bool wRingBin = !ro && State.Support("ringbin_writable");
        bool wSw = !ro && (State.Support("switches") || State.Support("write_prochot") || State.Support("tj_writable"));
        foreach (var box in _pBoxes) box.IsEnabled = wRatio;
        foreach (var box in _eBoxes) box.IsEnabled = wEcore;
        _allCoreRatio.IsEnabled = wRatio;
        _btnApplyRatio.IsEnabled = wRatio || wRing;
        _btnRatioSave.IsEnabled = wRatio || wRing;
        _btnAllCore.IsEnabled = wRatio;
        _ringMin.IsEnabled = wRing;
        _ringMax.IsEnabled = wRing;
        _ringBin.IsEnabled = wRingBin;
        _btnRingBin.IsEnabled = wRingBin;
        _btnApplyPl.IsEnabled = wPl;
        _btnSavePl.IsEnabled = wPl;
        _btnApplyIcc.IsEnabled = wIcc;
        _btnSaveIcc.IsEnabled = wIcc;
        // 「读取 HWP」的启用态由 SyncHwpLockView 统一设（定频时置灰）
        _btnApplyHwp.IsEnabled = wHwp;
        _btnSaveHwp.IsEnabled = wHwp;
        // EPP / HWP Min / HWP Max / EPB 的启用态由 SyncHwpLockView 统一裁决（还要算「HWP 定频」与「不控制 HWP」），
        // 这里不再直接置 wHwp，否则切页回来时会把刚被 SyncHwpLockView 置灰的四个框又启用。
        _hwpEn.IsEnabled = wHwp; _hwpLock.IsEnabled = wHwp; _lockPlan.IsEnabled = wHwp;
        _keepEpp.IsEnabled = wHwp; _keepHwp.IsEnabled = wHwp;
        _c1e.IsEnabled = hwpControl && State.Support("switches");
        _speedStep.IsEnabled = hwpControl && State.Support("switches");
        _btnApplySw.IsEnabled = wSw;
        _btnSaveSw.IsEnabled = wSw;
        _tjmax.IsEnabled = !ro && State.Support("tj_writable");
        bool legacyMult = State.Arch is "nehalem" or "sandybridge" or "ivybridge" or "haswell" or "broadwell"
                          || (State.Generation > 0 && State.Generation <= 5);
        _multField.Visibility = !State.IsAmd && (legacyMult || !State.HasHwp)
            ? Visibility.Visible : Visibility.Collapsed;
        _mult.IsEnabled = !ro && State.Support("write_ratio");
        UpdatePlInputsEnabled();
        SyncHwpLockView();
    }
    private readonly ToggleSwitch _noPl = Ui.Toggle("不控制 PL", false, _ => { });
    private readonly ToggleSwitch _en1 = Ui.Toggle("PL1 使能", true, _ => { });
    private readonly ToggleSwitch _en2 = Ui.Toggle("PL2 使能", true, _ => { });
    private readonly ToggleSwitch _plLock = Ui.Toggle("锁定 PL（bit63）", false, _ => { });
    private readonly TextBlock _plStatus = Ui.Muted("");
    private readonly TextBlock _pl4Status = Ui.Muted("");
    private readonly TextBlock _plLockState = Ui.Muted("锁定状态: --");
    private readonly TextBlock _plHint = Ui.Muted("", 12);
    private readonly TextBlock _plPath = Ui.Muted("", 11.5);

    // MMIO 功耗墙
    private readonly ToggleSwitch _mmioExp = new() { Header = Loc.Tr("实验性：允许写入 MMIO（默认关闭）"), OnContent = "", OffContent = "" };
    private readonly NumericBox _mmioPl1 = Ui.Num(130, 0, 4095.88, 0.25, 2, 116, "W"), _mmioPl2 = Ui.Num(170, 0, 4095.88, 0.25, 2, 116, "W");
    private readonly NumericBox _mmioTau1 = Ui.Num(56, 0, 3670016, 0.25, 2, 116, "s"), _mmioTau2 = Ui.Num(56, 0, 3670016, 0.25, 2, 116, "s");
    private readonly TextBlock _mmioStatus = Ui.Muted("");
    private Button _btnReadMmio = null!, _btnApplyMmio = null!, _btnSaveMmio = null!;

    // P 核倍频默认值 / 全核同频
    private readonly NumericBox _allCoreRatio = Ui.Num(48, 8, 85, 1, 0, unit: "×");
    private readonly List<int> _defaultPRatios = new();
    private readonly ToggleSwitch _keepEpp = Ui.Toggle("持续保持 EPP", false, _ => { });
    private readonly ToggleSwitch _keepHwp = Ui.Toggle("持续保持 HWP Min/Max", false, _ => { });
    private readonly ToggleSwitch _keepMult = Ui.Toggle("持续保持（防系统覆盖）", true, _ => { });
    private int _tickCount;
    private bool _plLocked;
    private bool _pl4Locked;
    // 持续保持 / 定频保持定时器：挂在页面实例上（页面被 _pages 缓存复用，切到别的页面仍继续工作）；
    // 页面被主题/语言重建后，旧实例的定时器在下一拍发现已不是当前实例便自行停止，不会重复写或泄漏。
    private static PowerPage? _liveInstance;
    private readonly DispatcherTimer _keepTimer = new() { Interval = TimeSpan.FromMilliseconds(1000) };
    private readonly DispatcherTimer _lockKeepTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private long _lastLockTargetTick, _lastLockPlanTick;
    private int _lockPLevel, _lockELevel;

    private readonly List<(string Key, int Domain, NumericBox Box, Slider Slider, TextBlock Status, FrameworkElement Host)> _icc = new();
    private readonly TextBlock _iccStatus = Ui.Muted("");
    private readonly TextBlock _iccPath = Ui.Muted("", 11.5);

    private readonly List<NumericBox> _pBoxes = new();
    private readonly List<NumericBox> _eBoxes = new();
    private bool _ratioGuard;
    private readonly NumericBox _ringMin = Ui.Num(8, 0, 85, 1, 0, unit: "×"), _ringMax = Ui.Num(45, 0, 85, 1, 0, unit: "×");
    private readonly ToggleSwitch _ringBin = Ui.Toggle("Ring Down Bin", false, _ => { });
    private readonly TextBlock _ratioStatus = Ui.Muted("");
    private readonly TextBlock _ratioPath = Ui.Muted("", 11.5);

    private readonly NumericBox _epp = Ui.Num(128, 0, 255, 1, 0, 116), _hMin = Ui.Num(8, 0, 255, 1, 0, 116), _hMax = Ui.Num(80, 0, 255, 1, 0, 116);
    private readonly NumericBox _lockP = Ui.Num(0, 0, 85, 1, 0, unit: "×"), _lockE = Ui.Num(0, 0, 85, 1, 0, unit: "×"), _epb = Ui.Num(0, 0, 15, 1, 0, 116);
    // HWP 卡片四个字段（EPP / HWP Min / HWP Max / EPB）的标签：定频时在这些标签上追加「（已锁定）」
    private TextBlock? _eppLabel, _hMinLabel, _hMaxLabel, _epbLabel;
    private readonly ToggleSwitch _hwpEn = Ui.Toggle("启用 HWP", false, _ => { });
    private readonly ToggleSwitch _c1e = Ui.Toggle("C1E", false, _ => { });
    private readonly ToggleSwitch _speedStep = Ui.Toggle("SpeedStep (EIST)", true, _ => { });
    private readonly ToggleSwitch _lockPlan = Ui.Toggle("锁电源计划最小状态 100%", false, _ => { });
    private readonly ToggleSwitch _hwpLock = Ui.Toggle("HWP 定频", false, _ => { });
    private readonly TextBlock _hwpLockTarget = Ui.Muted("", 12);
    private readonly TextBlock _hwpStatus = Ui.Muted("");
    private readonly ToggleSwitch _noHwp = Ui.Toggle("不控制 HWP", false, _ => { });
    private bool? _c1eBeforeLock, _eistBeforeLock;
    private int? _minStateBeforeLock;
    private int _autoReadTries, _autoReadStreak;
    private (int Min, int Max)? _autoReadPrev;

    private readonly ToggleSwitch _turboOff = Ui.Toggle("禁用睿频 (Turbo Disable)", false, _ => { });
    private readonly ToggleSwitch _bdProchot = Ui.Toggle("BD PROCHOT", false, _ => { });
    private readonly ToggleSwitch _clockMod = Ui.Toggle("时钟调制 (Clock Mod)", false, _ => { });
    private ComboBox _cstateCombo = null!, _dutyCombo = null!;
    private readonly NumericBox _prochotOff = Ui.Num(0, 0, 63, 1, 0, unit: "°C"), _tjmax = Ui.Num(100, 50, 110, 1, 0, unit: "°C");
    private readonly TextBlock _tjStatus = Ui.Muted("", 12);
    private readonly NumericBox _mult = Ui.Num(0, 0, 85, 1, 0, unit: "×");
    private StackPanel _multField = null!;
    private Button _btnApplyRatio = null!, _btnRatioSave = null!, _btnAllCore = null!, _btnRingBin = null!;
    private Button _btnApplyPl = null!, _btnSavePl = null!, _btnApplyIcc = null!, _btnSaveIcc = null!;
    private Button _btnReadHwp = null!, _btnApplyHwp = null!, _btnSaveHwp = null!;
    private Button _btnApplySw = null!, _btnSaveSw = null!, _btnApplyEpb = null!;
    private readonly TextBlock _swStatus = Ui.Muted("");

    public PowerPage() : this(App.State!) { }

    public PowerPage(AppState state) : base(state)
    {
        _hwpEn.Toggled += (_, _) => SyncHwpLockView();
        _hwpLock.Toggled += (_, _) => OnHwpLockToggled();
        _liveInstance = this;
        _keepTimer.Tick += (_, _) => OnKeepTimerTick(_keepTimer, OnKeepTick);
        _lockKeepTimer.Tick += (_, _) => OnKeepTimerTick(_lockKeepTimer, OnLockKeepTick);
        _keepTimer.Start();
        _lockKeepTimer.Start();
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("功耗与散热"));

        // ===== 功耗墙：MSR 与 MMIO 合并在同一卡片（宽屏双列，窄屏堆叠） =====
        var pwCard = Ui.Card("功耗墙（MSR / MMIO）", out var pwBody);
        _supportCards.Add((pwCard, () => State.Support("read_pl")));

        var msrPanel = Ui.V(6);
        msrPanel.Children.Add(Ui.T("MSR 功耗限制", 13.5, "TextPrimaryBrush", wrap: false, semi: true));
        // 功率项一行、时间项一行、开关一行，3 列完全等宽对齐（按用户布局清单规整）。
        var msrGrid = new Grid { ColumnSpacing = 14, RowSpacing = 10 };
        for (int c = 0; c < 3; c++)
            msrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        msrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        msrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        msrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void PutMsr(FrameworkElement el, int row, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); msrGrid.Children.Add(el); }
        // MSR 区输入框拉伸填满各自列宽，与下方“描述 + 开关”行左右边界完全对齐
        foreach (var box in new[] { _pl1, _pl2, _pl4, _tau1, _tau2 })
        {
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(box, "填 0 = 自动（不控制该项，由系统或原厂控制台管理）；填非 0 才写入 MSR");
        }
        PutMsr(Field("PL1", _pl1), 0, 0);
        PutMsr(Field("PL2", _pl2), 0, 1);
        var pl4Field = Field("PL4", _pl4);
        PutMsr(pl4Field, 0, 2);
        HideWhen("read_pl4", pl4Field);
        PutMsr(Field("Tau1", _tau1), 1, 0);
        PutMsr(Field("Tau2", _tau2), 1, 1);
        // 按用户定稿：第 3 列 Tau 行放“不控制 PL”（垂直居中于 Tau 输入框，
        // 21 DIP = 行内标签高度 + Spacing，使开关中心与输入框中心重合），
        // 下一行并列 PL1 使能 / PL2 使能 / 锁定 PL，三者水平齐平；每项“描述 + 开关”同一行
        var noPlRow = Ui.ToggleRow(_noPl);
        noPlRow.VerticalAlignment = VerticalAlignment.Center;
        noPlRow.Margin = new Thickness(0, 21, 0, 0);
        PutMsr(noPlRow, 1, 2);
        PutMsr(Ui.ToggleRow(_en1), 2, 0);
        PutMsr(Ui.ToggleRow(_en2), 2, 1);
        PutMsr(Ui.ToggleRow(_plLock), 2, 2);
        msrPanel.Children.Add(msrGrid);
        _noPl.Toggled += (_, _) =>
        {
            // 立即落盘（同「不控制 HWP」）：否则切页回来时 LoadConfig 按配置旧值把开关复位，PL 输入框随之解锁可编辑
            State.Config.Set("PL", "nopl", _noPl.IsOn ? 1 : 0);
            UpdatePlInputsEnabled();
        };
        _plLock.Toggled += (_, _) =>
        {
            // 立即落盘：保持勾选状态与 PL 输入禁用态，避免切页回来后 LoadConfig 把「锁定 PL」复位成未勾选
            State.Config.Set("PL", "lock", _plLock.IsOn ? 1 : 0);
            UpdatePlInputsEnabled();
        };
        _pl1.ValueChanged += (_, _) => UpdatePlInputsEnabled();
        _pl2.ValueChanged += (_, _) => UpdatePlInputsEnabled();
        _pl1.TextEdited += (_, _) => UpdatePlInputsEnabled();
        _pl2.TextEdited += (_, _) => UpdatePlInputsEnabled();
        // 按用户定稿：PL 使能开关下面先显示状态与说明，再放操作按钮
        HideWhen("read_pl4", _pl4Status);
        msrPanel.Children.Add(_plStatus);
        msrPanel.Children.Add(_pl4Status);
        msrPanel.Children.Add(_plLockState);
        msrPanel.Children.Add(_plHint);
        msrPanel.Children.Add(Ui.Muted("0 = 自动（不控制该项，由系统 / 原厂控制台管理）；填非 0 才写入 MSR；锁定后需重启才能再改。", 11.5));
        var plBtns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        plBtns.Children.Add(Ui.Btn("读取 MSR", (_, _) => ReadPl()));
        _btnApplyPl = Ui.Btn("应用 MSR", (_, _) => ApplyPower(save: false), primary: true);
        plBtns.Children.Add(_btnApplyPl);
        _btnSavePl = Ui.Btn("应用并保存", (_, _) => ApplyPower(save: true), primary: true);
        plBtns.Children.Add(_btnSavePl);
        msrPanel.Children.Add(plBtns);

        var mmioPanel = Ui.V(6);
        // Python 版 MMIO 面板不因 InpOut 未开启而隐藏，仅由“实验性写入”开关控制写入
        mmioPanel.Children.Add(Ui.T("MMIO 功耗限制（MCHBAR 0x59A0）", 13.5, "TextPrimaryBrush", wrap: false, semi: true));
        _mmioExp.IsOn = State.Config.GetBool("UI", "mmio_exp", false);
        _mmioExp.Toggled += async (_, _) => await OnMmioExpToggled();
        mmioPanel.Children.Add(Ui.ToggleRow(_mmioExp));
        // 按用户定稿：InpOutX64 警告紧贴 MMIO 开关下方
        mmioPanel.Children.Add(_mmioStatus);
        mmioPanel.Children.Add(Ui.Muted("注：大多数平台是 MSR 与 MMIO 两者取其低值运行。写入物理内存需要 InpOutX64，带 EC 锁的机器可能随后覆盖。", 11.5));
        // 功率项一行、时间项一行，2 列等宽对齐（按用户布局清单规整）。
        // 与 MSR 区一致：输入框拉伸填满各自列宽，右边界与上方“描述 + 开关”行齐平
        foreach (var box in new[] { _mmioPl1, _mmioPl2, _mmioTau1, _mmioTau2 })
        {
            box.Width = double.NaN;
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        var mmioGrid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        for (int c = 0; c < 2; c++) mmioGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mmioGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mmioGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void PutMmio(FrameworkElement el, int row, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); mmioGrid.Children.Add(el); }
        PutMmio(Field("MMIO PL1", _mmioPl1), 0, 0);
        PutMmio(Field("MMIO PL2", _mmioPl2), 0, 1);
        PutMmio(Field("时间1", _mmioTau1), 1, 0);
        PutMmio(Field("时间2", _mmioTau2), 1, 1);
        mmioPanel.Children.Add(mmioGrid);
        _btnReadMmio = Ui.Btn("读取 MMIO", (_, _) => RefreshMmio());
        _btnApplyMmio = Ui.Btn("应用 MMIO", async (_, _) => await ApplyMmio(save: false), primary: true);
        _btnSaveMmio = Ui.Btn("应用并保存", async (_, _) => await ApplyMmio(save: true), primary: true);
        var mmioBtns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        mmioBtns.Children.Add(_btnReadMmio);
        mmioBtns.Children.Add(_btnApplyMmio);
        mmioBtns.Children.Add(_btnSaveMmio);
        mmioPanel.Children.Add(mmioBtns);
        UpdateMmioEditEnabled(_mmioExp.IsOn);

        var pwGrid = new Grid { ColumnSpacing = 26, RowSpacing = 14 };
        pwGrid.Children.Add(msrPanel);
        pwGrid.Children.Add(mmioPanel);
        Ui.ResponsiveColumns(pwGrid, 880, (msrPanel, 0, 1, 0, 1), (mmioPanel, 1, 1, 0, 1));
        pwBody.Children.Add(pwGrid);
        root.Children.Add(pwCard);

        // ===== IccMax（对齐 Python 版：每行 域标签 + 滑块 + 输入框 + 状态，读不到的域整行隐藏） =====
        var iccCard = Ui.Card("IccMax", out var iccBody);
        _supportCards.Add((iccCard, () => State.Support("icc")));
        string[] iccLabelsZh = { "核心电流 (Core / IA)", "核显电流 (GT)", "P 缓存电流 (Ring)", "iGPU Unslice (非片)", "SA 电流 (系统代理)", "E 缓存电流 (Atom L2)" };
        string[] iccLabelsEn = { "Core Current (IA)", "GT Current", "P-Cache Current (Ring)", "iGPU Unslice", "SA Current", "E-Cache Current (Atom L2)" };
        foreach (var (key, _, domain) in MsrAccess.IccFields)
        {
            string k = key;
            double init = Math.Clamp(State.Config.GetDouble("ICC", k, 400), 4, 511.75);
            var label = Ui.T(domain >= 0 && domain < iccLabelsZh.Length
                ? Loc.Pick(iccLabelsZh[domain], iccLabelsEn[domain]) : k, 12.5, "TextSecondaryBrush", wrap: false);
            label.VerticalAlignment = VerticalAlignment.Center;
            var slider = new Slider
            {
                Minimum = 4, Maximum = 511.75, StepFrequency = 0.25, Value = init,
                Width = 220, VerticalAlignment = VerticalAlignment.Center,
            };
            var box = Ui.Num(init, 4, 511.75, 0.25, 2, 116, unit: "A");
            var st = Ui.Muted("", 11.5);
            st.VerticalAlignment = VerticalAlignment.Center;
            bool syncGuard = false;
            slider.ValueChanged += (_, _) =>
            {
                if (syncGuard) return;
                syncGuard = true;
                try { box.Value = Math.Round(slider.Value, 2); } finally { syncGuard = false; }
            };
            box.ValueChanged += (_, _) =>
            {
                if (syncGuard) return;
                syncGuard = true;
                try { slider.Value = Math.Clamp(Ui.NumValue(box), 4, 511.75); } finally { syncGuard = false; }
            };
            var row = new Grid { ColumnSpacing = 10, MinHeight = 34 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(label, 0); Grid.SetColumn(slider, 1); Grid.SetColumn(box, 2); Grid.SetColumn(st, 3);
            row.Children.Add(label); row.Children.Add(slider); row.Children.Add(box); row.Children.Add(st);
            iccBody.Children.Add(row);
            _icc.Add((k, domain, box, slider, st, row));
        }
        // 按用户定稿：IccMax 读取状态与说明紧贴标题下方
        iccBody.Children.Insert(1, _iccStatus);
        iccBody.Children.Insert(2, Ui.Muted("0.25A步进，4A-511.75A，511.75A为不限制;拖动滑块或右侧输入框精确输入。读取不到的域自动隐藏。", 11.5));
        var iccBtn = Ui.H(8);
        iccBtn.Children.Add(Ui.Btn("读取IccMAX", (_, _) => RefreshIcc()));
        _btnApplyIcc = Ui.Btn("应用 IccMax", (_, _) => ApplyIcc(save: false), primary: true);
        iccBtn.Children.Add(_btnApplyIcc);
        _btnSaveIcc = Ui.Btn("应用并保存", (_, _) => ApplyIcc(save: true), primary: true);
        iccBtn.Children.Add(_btnSaveIcc);
        iccBody.Children.Add(iccBtn);
        root.Children.Add(iccCard);

        // ===== 倍频策略：活跃核数倍频（原图二）与 P/E 分档倍频/Ring（原图三）合并为一张卡片 =====
        var ratioCard = Ui.Card("倍频策略（P/E 活跃核数 · 全核同频 · Ring）", out var ratioBody);
        _supportCards.Add((ratioCard, () => State.Support("read_ratio") || State.Support("read_ring")
            || State.Backend?.IsOcmb == true));
        int pCount = Math.Min(16, Math.Max(1, State.PCoreCpus().Count > 0 ? State.PCoreCpus().Count : (State.Sampler?.PPhysicalCores ?? 8)));
        int eCount = Math.Min(16, State.ECoreCpus().Count);

        // 按用户定稿：倍频读取状态紧贴卡片标题下方
        ratioBody.Children.Insert(1, _ratioStatus);
        ratioBody.Children.Add(Ui.Muted("每一档对应『同时有几个核在运行』：第 N 档 = 第 N 个核的倍频；核心越多倍频通常越低。", 11.5));

        var titleStyle = "TextPrimaryBrush";
        // 按用户图示：中间列自上而下为「全核同频」组与「Ring 最小/最大倍频」并排组，统一 16 DIP 间距
        var midCol = Ui.V(16);
        midCol.HorizontalAlignment = HorizontalAlignment.Left;

        // 全核同频：标题在上、输入框在下，仅保留「应用全核同频」；「恢复默认」移至卡片底部按钮行
        var allCoreGroup = Ui.V(8);
        allCoreGroup.Children.Add(Ui.Muted("全核同频", 12));
        allCoreGroup.Children.Add(_allCoreRatio);
        _btnAllCore = Ui.Btn("应用全核同频", (_, _) => ApplyAllCoreRatio());
        allCoreGroup.Children.Add(_btnAllCore);
        midCol.Children.Add(allCoreGroup);

        // Ring 最小/最大倍频并排一行，Ring Down Bin 另起一行
        var ringGroup = Ui.V(8);
        var ringFields = new WrapPanel { HorizontalSpacing = 14, VerticalSpacing = 8 };
        var ringMinField = Field("Ring 最小倍频", _ringMin);
        var ringMaxField = Field("Ring 最大倍频", _ringMax);
        ringFields.Children.Add(ringMinField);
        ringFields.Children.Add(ringMaxField);
        ringGroup.Children.Add(ringFields);
        var btnRingBin = Ui.Btn("单独应用 Ring Down Bin", (_, _) => ApplyRingBinOnly());
        _btnRingBin = btnRingBin;
        // Ring Down Bin 开关与标题同一行，「单独应用 Ring Down Bin」在下一行
        var ringBinRow = Ui.V(6);
        ringBinRow.Children.Add(Ui.ToggleRow(_ringBin));
        ringBinRow.Children.Add(btnRingBin);
        ringGroup.Children.Add(ringBinRow);
        midCol.Children.Add(ringGroup);
        HideWhen("read_ring", ringMinField, ringMaxField);
        HideWhen("ringbin_writable", ringBinRow);

        // P 核 / 中间组 / E 核三组：内容自适应列 + 两个等宽弹性间隙列，
        // 间隙随窗口宽度动态伸缩且始终相等，整组限宽居中；宽度不足时自动竖排
        var ratioCols = new Grid { RowSpacing = 12, MaxWidth = 1080 };
        var leftCol = Ui.V(8);
        var rightCol = Ui.V(8);
        leftCol.HorizontalAlignment = HorizontalAlignment.Left;
        rightCol.HorizontalAlignment = HorizontalAlignment.Left;
        AddRatioSection(leftCol, "P 核活跃核数倍频", titleStyle, pCount, _pBoxes, 48, 72);
        if (eCount > 0)
            AddRatioSection(rightCol, "E 核活跃核数倍频", titleStyle, eCount, _eBoxes, 37, 72);
        FrameworkElement[] groups = eCount > 0
            ? new FrameworkElement[] { leftCol, midCol, rightCol }
            : new FrameworkElement[] { leftCol, midCol };
        foreach (var g in groups) ratioCols.Children.Add(g);
        bool stackedRatio = false;
        void ApplyRatioLayout(bool stack)
        {
            stackedRatio = stack;
            ratioCols.ColumnDefinitions.Clear();
            ratioCols.RowDefinitions.Clear();
            if (stack)
            {
                ratioCols.MaxWidth = double.PositiveInfinity;
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < groups.Length; i++)
                {
                    ratioCols.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetColumn(groups[i], 0);
                    Grid.SetRow(groups[i], i);
                }
                ratioCols.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            else if (groups.Length == 2)
            {
                // 无 E 核平台：P 核与中列两组紧凑并排，固定间隙、左对齐，不拉伸出大片空白
                ratioCols.MaxWidth = double.PositiveInfinity;
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ratioCols.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int i = 0; i < 2; i++)
                {
                    Grid.SetColumn(groups[i], i * 2);
                    Grid.SetRow(groups[i], 0);
                }
                ratioCols.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                ratioCols.MaxWidth = 1080;
                // 首尾极轻 Star 列：间隙达到上限后吸收多余空间，使整组保持居中
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) });
                for (int i = 0; i < groups.Length; i++)
                {
                    if (i > 0)
                        ratioCols.ColumnDefinitions.Add(new ColumnDefinition
                        {
                            Width = new GridLength(1, GridUnitType.Star), MinWidth = 16, MaxWidth = 130
                        });
                    ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(groups[i], i * 2 + 1);
                    Grid.SetRow(groups[i], 0);
                }
                ratioCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) });
                ratioCols.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                // Stretch + MaxWidth：两个等宽 Star 间隙列随窗口动态伸缩且始终相等，上限 130 DIP
                ratioCols.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
        }
        ApplyRatioLayout(false);
        void UpdateRatioStack(double available)
        {
            if (available <= 0) return;
            double desired = groups.Sum(g => g.DesiredSize.Width) + (groups.Length - 1) * 16;
            bool shouldStack = desired > available + 2;
            if (shouldStack != stackedRatio) ApplyRatioLayout(shouldStack);
        }
        ratioCols.SizeChanged += (_, _) => UpdateRatioStack(ratioBody.ActualWidth);
        ratioBody.SizeChanged += (_, e) => UpdateRatioStack(e.NewSize.Width);
        ratioBody.Children.Add(ratioCols);

        // 底部操作按钮：「恢复默认」与读取/应用/应用并保存同排
        var ratioBtns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        ratioBtns.Children.Add(Ui.Btn("读取倍频", (_, _) => ReadRatios()));
        ratioBtns.Children.Add(Ui.Btn("恢复默认", (_, _) => RestoreDefaultRatios()));
        _btnApplyRatio = Ui.Btn("应用倍频", (_, _) => ApplyRatios(save: false), primary: true);
        ratioBtns.Children.Add(_btnApplyRatio);
        _btnRatioSave = Ui.Btn("应用并保存", (_, _) => ApplyRatios(save: true), primary: true);
        ratioBtns.Children.Add(_btnRatioSave);
        ratioBody.Children.Add(ratioBtns);

        // 与 PL「不控制 PL」同款：打开后本软件跳过整个 HWP / Speed Shift / EPP 模块，交由系统控制。
        // 「不控制 HWP/Speed Shift/EPP」与主标题同号，开关在右侧。
        var hwpCard = Ui.Card(null, out var hwpBody);
        _noHwp.Header = null;
        _noHwp.OnContent = "";
        _noHwp.OffContent = "";
        _noHwp.MinWidth = 0;
        _noHwp.Padding = new Thickness(0);
        _noHwp.Margin = new Thickness(0);
        _noHwp.HorizontalAlignment = HorizontalAlignment.Left;
        _noHwp.VerticalAlignment = VerticalAlignment.Center;
        // 标题行按用户定稿：[HWP/Speed Shift/EPP]  间距  [不控制 HWP/Speed Shift/EPP] [开关]，左对齐紧凑排布
        var hwpTitleRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 8) };
        hwpTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hwpTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        hwpTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hwpTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hwpTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hwpTitleText = Ui.T("HWP/Speed Shift/EPP", 14, "TextPrimaryBrush", wrap: false, semi: true);
        hwpTitleText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(hwpTitleText, 0);
        hwpTitleRow.Children.Add(hwpTitleText);
        var noHwpText = Ui.T("不控制 HWP/Speed Shift/EPP", 14, "TextPrimaryBrush", wrap: false);
        noHwpText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(noHwpText, 2);
        hwpTitleRow.Children.Add(noHwpText);
        Grid.SetColumn(_noHwp, 3);
        hwpTitleRow.Children.Add(_noHwp);
        hwpBody.Children.Insert(0, hwpTitleRow);
        _supportCards.Add((hwpCard, () => State.Support("hwp") || State.Support("epb")
            || State.Support("switches")));
        // 第一行四个输入框与第一行四个开关共用 4 列 × 140 DIP、统一 30 DIP 列距；
        // 输入框与开关行均 136 DIP，列宽多留 4 DIP 余量，避免边框/胶囊右端被裁
        var hwpGrid = new Grid { ColumnSpacing = 30, RowSpacing = 10 };
        for (int c = 0; c < 4; c++)
            hwpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        hwpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        hwpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void PutCell(FrameworkElement el, int col, int row)
        {
            el.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(el, col); Grid.SetRow(el, row);
            hwpGrid.Children.Add(el);
        }
        // 第一行开关：整行宽 136 DIP 与输入框等宽，标签左、胶囊右对齐
        FrameworkElement FirstRowToggle(ToggleSwitch sw)
        {
            string label = sw.Header as string ?? "";
            sw.Header = null; sw.OnContent = ""; sw.OffContent = "";
            sw.MinWidth = 0; sw.Padding = new Thickness(0);
            sw.Margin = new Thickness(0, 0, -12, 0);
            sw.HorizontalAlignment = HorizontalAlignment.Right;
            sw.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnSpacing = 2, MinWidth = 136, MinHeight = 30 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = Ui.T(label, 12.5, "TextPrimaryBrush", wrap: false, ellipsis: true);
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 0); row.Children.Add(text);
            Grid.SetColumn(sw, 2); row.Children.Add(sw);
            return row;
        }
        var eppField = Field("EPP (0-255)", _epp);
        var hMinField = Field("HWP Min", _hMin);
        var hMaxField = Field("HWP Max", _hMax);
        var epbField = Field("EPB (0-15)", _epb);
        _eppLabel = (TextBlock)eppField.Children[0];
        _hMinLabel = (TextBlock)hMinField.Children[0];
        _hMaxLabel = (TextBlock)hMaxField.Children[0];
        _epbLabel = (TextBlock)epbField.Children[0];
        if (State.Support("hwp"))
        {
            PutCell(eppField, 0, 0); PutCell(hMinField, 1, 0);
            PutCell(hMaxField, 2, 0); PutCell(epbField, 3, 0);
            PutCell(FirstRowToggle(_hwpEn), 0, 1);
            PutCell(FirstRowToggle(_hwpLock), 1, 1);
            PutCell(FirstRowToggle(_keepEpp), 2, 1);
            PutCell(FirstRowToggle(_speedStep), 3, 1);
            hwpBody.Children.Add(hwpGrid);
            // 第二行开关：按内容自适应排布，不绑定列宽
            var hwpTogglesRow2 = Ui.H(18);
            hwpTogglesRow2.Children.Add(Ui.ToggleRow(_lockPlan, 0));
            hwpTogglesRow2.Children.Add(Ui.ToggleRow(_keepHwp, 0));
            hwpTogglesRow2.Children.Add(Ui.ToggleRow(_c1e, 0));
            hwpBody.Children.Add(hwpTogglesRow2);
        }
        else
        {
            // 不支持 HWP 的旧平台：不用 4×140 固定列，按可见项紧凑排布，避免大片空白
            var compact = new WrapPanel { HorizontalSpacing = 24, VerticalSpacing = 10 };
            compact.Children.Add(epbField);
            compact.Children.Add(Ui.ToggleRow(_speedStep, 0));
            compact.Children.Add(Ui.ToggleRow(_c1e, 0));
            hwpBody.Children.Add(compact);
        }
        _hwpLockTarget.Visibility = Visibility.Collapsed;
        hwpBody.Children.Add(_hwpLockTarget);
        var hwpBtns = Ui.H(8);
        _btnReadHwp = Ui.Btn("读取 HWP", (_, _) => ReadHwp());
        _btnApplyHwp = Ui.Btn("应用 HWP", (_, _) => ApplyHwp(save: false), primary: true);
        _btnSaveHwp = Ui.Btn("应用并保存", (_, _) => ApplyHwp(save: true), primary: true);
        _btnApplyEpb = Ui.Btn("应用 EPB", (_, _) => ApplyEpb());
        hwpBtns.Children.Add(_btnReadHwp);
        hwpBtns.Children.Add(_btnApplyHwp);
        hwpBtns.Children.Add(_btnSaveHwp);
        hwpBtns.Children.Add(_btnApplyEpb);
        // 三条说明放按钮上方
        var hwpNote1 = Ui.Muted("关闭HWP定频时，建议先点击读取再点击应用", 11.5);
        var hwpNote2 = Ui.Muted("注：开启定频前请确认 CPU 支持 HWP；部分寄存器需要解锁字段。", 11.5);
        hwpBody.Children.Add(_hwpStatus);
        hwpBody.Children.Add(hwpNote1);
        hwpBody.Children.Add(hwpNote2);
        hwpBody.Children.Add(hwpBtns);
        HideWhen("hwp", eppField, hMinField, hMaxField, _hwpEn, _hwpLock, _lockPlan, _keepEpp, _keepHwp, hwpNote1, hwpNote2);
        HideWhen("epb", epbField, _btnApplyEpb);
        HideWhen("hwp|switches", _btnReadHwp, _btnApplyHwp, _btnSaveHwp);
        HideWhen("switches", _c1e, _speedStep);

        // 与其他页面一致：倍频策略与 HWP 两张卡片竖向排列，间距统一由 CardGap 提供
        root.Children.Add(ratioCard);
        root.Children.Add(hwpCard);

        // （原“活跃核数倍频”卡片已合并进上方“倍频策略”卡片，不再单独显示）

        // ===== CPU 开关 / TjMax / PERF_CTL =====
        var swCard = Ui.Card("CPU 开关 / 温度墙 / TjMax / PERF_CTL", out var swBody);
        _supportCards.Add((swCard, () => State.Support("switches") || State.Support("write_prochot")
            || !State.IsAmd));
        // 开关与下方输入框同宽（136 DIP），字号不动（12.5），通过缩小描述与胶囊间隙对齐
        FrameworkElement SwToggle(ToggleSwitch sw)
        {
            string label = sw.Header as string ?? "";
            sw.Header = null; sw.OnContent = ""; sw.OffContent = "";
            sw.MinWidth = 0; sw.Padding = new Thickness(0);
            sw.Margin = new Thickness(0, 0, -12, 0);
            sw.HorizontalAlignment = HorizontalAlignment.Right;
            sw.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnSpacing = 2, MinWidth = 136, MinHeight = 30 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = Ui.T(label, 12.5, "TextPrimaryBrush", wrap: false, ellipsis: true);
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 0); row.Children.Add(text);
            Grid.SetColumn(sw, 2); row.Children.Add(sw);
            return row;
        }
        var swWrap = new WrapPanel { HorizontalSpacing = 14, VerticalSpacing = 6 };
        swWrap.Children.Add(SwToggle(_turboOff));
        swWrap.Children.Add(SwToggle(_bdProchot));
        swWrap.Children.Add(SwToggle(_clockMod));
        swBody.Children.Add(swWrap);
        _cstateCombo = Ui.Combo(new[] { ("C0/C1", 0), ("C2", 1), ("C3", 2), ("C6", 3), ("C7", 4), ("C7s", 5), ("C8", 6), ("C9", 7), ("C10", 8) }, 0);
        _dutyCombo = Ui.Combo(new[] { ("100%", 15), ("93.75%", 14), ("87.5%", 13), ("81.25%", 12), ("75%", 11), ("68.75%", 10), ("62.5%", 9), ("56.25%", 8), ("50%", 7), ("43.75%", 6), ("37.5%", 5), ("31.25%", 4), ("25%", 3), ("18.75%", 2), ("12.5%", 1), ("6.25%", 0) }, 15);
        var swFields = new WrapPanel { HorizontalSpacing = 14, VerticalSpacing = 10 };
        var cstateField = Field("C-State 限制", _cstateCombo);
        var dutyField = Field("时钟调制占空比", _dutyCombo);
        var prochotField = Field("PROCHOT 偏移", _prochotOff);
        var tjmaxField = Field("TjMax", _tjmax);
        swFields.Children.Add(cstateField);
        swFields.Children.Add(dutyField);
        swFields.Children.Add(prochotField);
        swFields.Children.Add(tjmaxField);
        _multField = new StackPanel { Spacing = 3 };
        _multField.Children.Add(Ui.Muted("PERF_CTL 倍频", 12));
        var multRow = Ui.H(6);
        multRow.Children.Add(_mult);
        multRow.Children.Add(Ui.Btn("读取", (_, _) => ReadMultiplier()));
        _multField.Children.Add(Ui.ToggleRow(_keepMult, 160));
        _multField.Children.Add(multRow);
        swFields.Children.Add(_multField);
        swBody.Children.Add(swFields);
        // 按用户定稿：TjMax 状态紧贴输入框下方、按钮上方
        swBody.Children.Add(_tjStatus);
        var swBtns = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var btnReadSw = Ui.Btn("读取开关", (_, _) => ReadSwitches());
        _btnApplySw = Ui.Btn("应用开关 / 温度墙", (_, _) => ApplySwitches(save: false), primary: true);
        _btnSaveSw = Ui.Btn("应用并保存", (_, _) => ApplySwitches(save: true), primary: true);
        swBtns.Children.Add(btnReadSw);
        swBtns.Children.Add(_btnApplySw);
        swBtns.Children.Add(_btnSaveSw);
        swBody.Children.Add(swBtns);
        HideWhen("switches", _turboOff, _bdProchot, _clockMod, cstateField, dutyField);
        HideWhen("write_prochot", prochotField);
        HideWhen("switches|write_prochot", btnReadSw, _btnApplySw, _btnSaveSw);
        // TjMax 与 Python 版 _update_tj_view 一致：始终显示，写入无效时置只读并给出状态文字
        root.Children.Add(swCard);

        Content = Ui.ScrollPage(root);
        _noHwp.Toggled += (_, _) =>
        {
            State.Config.Set("HWP", "nohwp", _noHwp.IsOn ? 1 : 0); // 立即落盘，不依赖退出时统一保存
            ApplySupportVisibility();
            if (_noHwp.IsOn)
                Ui.SetStatus(_hwpStatus, "不控制 HWP：交由系统 / 原厂控制台管理", true);
        };
    }

    private static StackPanel Field(string label, UIElement control)
    {
        var sp = new StackPanel { Spacing = 3 };
        sp.Children.Add(Ui.Muted(label, 12));
        sp.Children.Add(control);
        return sp;
    }

    private static StackPanel Field(string label, ToggleSwitch sw)
    {
        var sp = new StackPanel { Spacing = 2 };
        sw.Header = Loc.Tr(label);
        sp.Children.Add(sw);
        return sp;
    }

    public override void OnShow() { LoadConfig(); ApplySupportVisibility(); UpdateChannelPaths(); RefreshCurrentValues(); }
    public override void OnBackendChanged()
    {
        ApplySupportVisibility();
        // InpOutX64 启用状态 / mmio_exp 可能被设置页修改：同步“实验性写入”开关与编辑状态，再刷新数值
        _inMmioFlow = true;
        try
        {
            bool exp = State.Config.GetBool("UI", "mmio_exp", false) && State.InpOut.IsOpen;
            _mmioExp.IsOn = exp;
            UpdateMmioEditEnabled(exp);
            UpdateChannelPaths();
            SyncHwpLockView();
            UpdateTjView();
            RefreshCurrentValues();
        }
        finally { _inMmioFlow = false; }
    }
    public override void OnConfigReloaded() { LoadConfig(); ApplySupportVisibility(); RefreshCurrentValues(); }

    private void UpdateChannelPaths()
    {
        var b = State.Backend;
        _plPath.Text = ChannelCommands.DescribePower(b);
        _iccPath.Text = ChannelCommands.DescribePower(b);
        _ratioPath.Text = ChannelCommands.DescribeRatios(b);
    }

    private void RefreshCurrentValues()
    {
        ReadPl();
        ReadRatios();
        ReadMultiplier();
        RefreshIcc();
        ReadHwp();
        ReadSwitches();
        RefreshMmio();
    }

    private void RefreshIcc(Dictionary<int, bool>? writeMarks = null)
    {
        if (State.Backend is null) { Ui.SetStatus(_iccStatus, "驱动未连接", false); return; }
        lock (State.Gate)
        {
            int okCount = 0;
            foreach (var (key, domain, box, slider, status, host) in _icc)
            {
                var value = ChannelCommands.ReadIccMaxRaw(State.Backend, domain);
                if (value is null)
                {
                    // 读取不到的域整行（标签 + 滑块 + 输入框 + 状态）自动隐藏，避免显示“读取失败”红字
                    host.Visibility = Visibility.Collapsed;
                    box.IsEnabled = false;
                    slider.IsEnabled = false;
                    continue;
                }
                host.Visibility = Visibility.Visible;
                bool editable = !State.SettingsReadOnly && State.Support("write_icc");
                box.IsEnabled = editable;
                slider.IsEnabled = editable;
                double amps = Math.Clamp(value.Value.Raw * 0.25, 4, 511.75);
                box.Value = amps;
                slider.Value = amps;
                // 与 Python refresh_icc(write_marks=...) 一致：刚写入的域显示写入结果，否则显示读取成功
                bool hasMark = writeMarks is not null && writeMarks.TryGetValue(domain, out _);
                bool markOk = hasMark && writeMarks![domain];
                Ui.SetStatus(status, hasMark ? (markOk ? "写入成功" : "写入失败") : "读取成功", !hasMark || markOk);
                okCount++;
            }
            if (writeMarks is null)
                Ui.SetStatus(_iccStatus, $"IccMax 已读取：{okCount}/{_icc.Count} 个域可用", okCount > 0);
        }
    }

    /// <summary>与 SyncHwpLockView 一致的「定频生效中」判定，供回读等路径提前拦截。</summary>
    private bool HwpLockOn()
    {
        bool hwpControl = !State.SettingsReadOnly && !_noHwp.IsOn && State.Support("write_hwp");
        return hwpControl && _hwpEn.IsOn && _hwpLock.IsOn;
    }

    private void ReadHwp()
    {
        if (State.Backend is null) return;
        // 定频期间回读是竞态的：Windows PPM 会在两次保底写入的间隙把 EPP/Min 改回系统瞬时值，
        // 回读会把已锁定的输入框展示冲掉——此时改为重新断言定频展示值，状态行保持定频信息不变。
        if (HwpLockOn()) { SyncHwpLockView(); return; }
        lock (State.Gate)
        {
            var h = State.HasHwp ? MsrAccess.ReadHwp(State.Backend) : null;
            if (h is not null)
            {
                _hwpEn.IsOn = h.Value.Enabled; _epp.Value = h.Value.Epp;
                _hMin.Value = h.Value.Min; _hMax.Value = h.Value.Max;
            }
            var epb = MsrAccess.ReadEpb(State.Backend);
            if (epb is not null) _epb.Value = epb.Value;
            var c1e = MsrAccess.ReadC1e(State.Backend);
            if (c1e is not null) _c1e.IsOn = c1e.Value;
            var speed = MsrAccess.ReadSpeedStep(State.Backend);
            if (speed is not null) _speedStep.IsOn = speed.Value;
            _hwpStatus.Text = h is null
                ? (State.HasHwp
                    ? Loc.Pick("HWP 读取失败；EPB / C1E / SpeedStep 已尝试读取", "Failed to read HWP; EPB / C1E / SpeedStep were read")
                    : Loc.Pick("当前 CPU / 通道不支持 HWP；其余项目已读取", "HWP is not supported on this CPU / channel; other items were read"))
                : Loc.Pick(
                    $"HWP：启用={h.Value.Enabled}，EPP={h.Value.Epp}，Min={h.Value.Min}，Max={h.Value.Max}",
                    $"HWP: Enabled={h.Value.Enabled}, EPP={h.Value.Epp}, Min={h.Value.Min}, Max={h.Value.Max}");
        }
    }

    private void ReadSwitches()
    {
        if (State.Backend is null) return;
        lock (State.Gate)
        {
            var turbo = MsrAccess.ReadTurboDisabled(State.Backend);
            if (turbo is not null) _turboOff.IsOn = turbo.Value;
            var bd = MsrAccess.ReadBdProchot(State.Backend);
            if (bd is not null) _bdProchot.IsOn = bd.Value;
            var clock = MsrAccess.ReadClockMod(State.Backend);
            if (clock is not null) { _clockMod.IsOn = clock.Value.Enabled; Ui.SetCombo(_dutyCombo, clock.Value.Duty); }
            var cstate = MsrAccess.ReadCstateLimit(State.Backend);
            if (cstate is not null) Ui.SetCombo(_cstateCombo, cstate.Value);
            var offset = MsrAccess.ReadProchotOffset(State.Backend);
            if (offset is not null) _prochotOff.Value = offset.Value;
            int tj = MsrAccess.ReadTjmax(State.Backend);
            if (tj > 0) _tjmax.Value = tj;
            UpdateTjView();
        }
    }

    private void OnKeepTimerTick(DispatcherTimer timer, Action tick)
    {
        if (!ReferenceEquals(_liveInstance, this))
        {
            timer.Stop();
            return;
        }
        tick();
    }

    /// <summary>
    /// 每 1 秒的「持续保持」：非定频时按界面输入框写 EPP / HWP Min·Max；定频时跳过 HWP/EPP
    /// （定频期间由 250ms 的 OnLockKeepTick 写定频目标，避免这里按界面里的系统读数值把定频冲掉）。
    /// </summary>
    private void OnKeepTick()
    {
        if (!_keepEpp.IsOn && !_keepHwp.IsOn && !_keepMult.IsOn) return;
        var b = State.Backend;
        if (b is null) return;
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            if (!_hwpLock.IsOn)
            {
                if (_keepEpp.IsOn)
                    MsrAccess.WriteEpp(State.Backend, (int)Math.Round(Ui.NumValue(_epp)), State.Sampler?.CpuCount ?? Environment.ProcessorCount);
                if (_keepHwp.IsOn)
                    MsrAccess.WriteHwpRequest(State.Backend,
                        hmin: (int)Math.Round(Ui.NumValue(_hMin)), hmax: (int)Math.Round(Ui.NumValue(_hMax)),
                        cpuCount: State.Sampler?.CpuCount ?? Environment.ProcessorCount);
            }
            if (_keepMult.IsOn)
            {
                int m = (int)Math.Round(Ui.NumValue(_mult));
                if (m >= 8) MsrAccess.SetPerfCtl(State.Backend, m);
            }
        }
    }

    /// <summary>
    /// HWP 定频保持（每 250ms）：这是「保底」不是「封顶」——只把每核 HWP_REQUEST 的 min（下限）钉在
    /// 倍频表最后一档（全核睿频，如 P 48X / E 37X），不改 max / desired，也不改倍频档位上限表：
    /// 轻载时不会再掉到 798MHz，至少按全核睿频跑；有负载时 Windows 仍可按单/双核睿频（如 52X）向上 boost。
    /// 同时维持 EPP=0，并每 5 秒确认电源计划最小处理器状态=100%。
    /// </summary>
    private void OnLockKeepTick()
    {
        if (!_hwpLock.IsOn || !_hwpEn.IsOn || !State.HasHwp || !State.Support("hwp_readable")) return;
        var b = State.Backend;
        if (b is null) return;
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            var pIdx = State.Sampler?.PIndices ?? Enumerable.Range(0, State.Sampler?.CpuCount ?? Environment.ProcessorCount).ToList();
            var eIdx = State.Sampler?.EIndices ?? new List<int>();
            long now = Environment.TickCount64;
            if (now - _lastLockTargetTick >= 1000 || (_lockPLevel == 0 && _lockELevel == 0))
            {
                _lastLockTargetTick = now;
                var (pv, ev, _, _, _, _) = LockTargets();
                _lockPLevel = pv; _lockELevel = ev;
            }
            // Windows PPM 会时不时把 min 改回 0，所以 250ms 抢写一次下限；max/desired 原样保留（min 字段以外的位不动）
            if (_lockPLevel > 0)
                WriteHwpFloor(b, pIdx, _lockPLevel);
            if (_lockELevel > 0)
                WriteHwpFloor(b, eIdx, _lockELevel);
            MsrAccess.WriteHwpRequest(b, epp: 0, indices: pIdx.Concat(eIdx).ToList());
            MsrAccess.WriteHwpPkgRequest(b, epp: 0);
            if (now - _lastLockPlanTick >= 5000)
            {
                _lastLockPlanTick = now;
                try
                {
                    if (CoVolt.Core.Hardware.PowerPlan.GetMinState() != 100) CoVolt.Core.Hardware.PowerPlan.SetMinState(100);
                }
                catch { }
            }
        }
    }

    /// <summary>只写 HWP_REQUEST 的 min（下限）字段，max/desired/EPP 原样保留。</summary>
    private static void WriteHwpFloor(CoVolt.Core.MsrBackendBase backend, List<int> indices, int floorLevel)
    {
        if (indices.Count == 0 || floorLevel <= 0) return;
        MsrAccess.WriteHwpRequest(backend, hmin: floorLevel, indices: indices);
    }

    private void LoadConfig()
    {
        var cfg = State.Config;
        _pl1.Value = cfg.GetDouble("PL", "pl1", 45);
        _pl2.Value = cfg.GetDouble("PL", "pl2", 65);
        _tau1.Value = cfg.GetDouble("PL", "tau1_sec", 28);
        _tau2.Value = cfg.GetDouble("PL", "tau2_sec", 8);
        _pl4.Value = cfg.GetDouble("PL4", "w", 0);
        _noPl.IsOn = cfg.GetBool("PL", "nopl", false);
        _en1.IsOn = cfg.GetBool("PL", "en1", true);
        _en2.IsOn = cfg.GetBool("PL", "en2", true);
        _ringMin.Value = cfg.GetInt("RATIO", "ring_min", 8);
        _ringMax.Value = cfg.GetInt("RATIO", "ring_max", 45);
        // Ring Down Bin 与 Python 版一致：以探针结果为准；探测不可写时仍允许切换开关，
        // 但「单独应用」会拦截，用户可点「强制设置」绕过探测直接写 0x620 bit63 并回读校验。
        bool ringWritable = State.SupportMap.TryGetValue("ringbin", out var rw) && rw;
        _ringBin.IsEnabled = true;
        ToolTipService.SetToolTip(_ringBin, ringWritable
            ? "写 MSR 0x620 bit63；开启后 Ring 频率始终低于核心频率（实验性）"
            : "本机探测为不可写或已锁定；若 BIOS 未硬锁，可切换后点「强制设置 Ring Down Bin」尝试写入");
        _ringBin.IsOn = ringWritable ? State.RingBinState : cfg.GetBool("RATIO", "ringbin", false);
        var pCsv = cfg.Get("RATIO", "p", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < _pBoxes.Count; i++)
        {
            if (i < pCsv.Length && int.TryParse(pCsv[i].Trim(), out int v)) _pBoxes[i].Value = v;
        }
        var eCsv = cfg.Get("RATIO", "e", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < _eBoxes.Count; i++)
        {
            if (i < eCsv.Length && int.TryParse(eCsv[i].Trim(), out int v)) _eBoxes[i].Value = v;
        }
        _keepEpp.IsOn = cfg.GetBool("HWP", "keep", false);
        _keepHwp.IsOn = cfg.GetBool("HWP", "keep_minmax", false);
        _noHwp.IsOn = cfg.GetBool("HWP", "nohwp", false);
        _keepMult.IsOn = cfg.GetBool("MULT", "keep", true);
        _hwpEn.IsOn = cfg.GetBool("HWP", "hwp_en", cfg.GetBool("HWP", "enable", false));
        _epp.Value = cfg.GetInt("HWP", "epp", 128);
        _hMin.Value = cfg.GetInt("HWP", "hwp_min", 8);
        _hMax.Value = cfg.GetInt("HWP", "hwp_max", 80);
        _lockP.Value = cfg.GetInt("HWP", "lock_p", 0);
        _lockE.Value = cfg.GetInt("HWP", "lock_e", 0);
        _epb.Value = cfg.GetInt("HWP", "epb", 0);
        _c1e.IsOn = cfg.GetBool("HWP", "c1e", false);
        _speedStep.IsOn = cfg.GetBool("HWP", "speedstep", true);
        _lockPlan.IsOn = cfg.GetBool("HWP", "lock_plan", false);
        _hwpLock.IsOn = cfg.GetBool("HWP", "lock", false);
        _turboOff.IsOn = cfg.GetBool("SW", "turbo_disable", false);
        _bdProchot.IsOn = cfg.GetBool("SW", "bd_prochot", false);
        _clockMod.IsOn = cfg.GetBool("SW", "clock_mod", cfg.GetBool("SW", "clockmod", false));
        Ui.SetCombo(_cstateCombo, cfg.GetInt("SW", "cstate", 0));
        Ui.SetCombo(_dutyCombo, cfg.GetInt("SW", "clock_duty", cfg.GetInt("SW", "duty", 15)));
        _prochotOff.Value = cfg.GetInt("SW", "prochot_offset", 0);
        _tjmax.Value = cfg.GetInt("SW", "tjmax", cfg.GetInt("TEMP", "tjmax", 100));
        _mult.Value = cfg.GetInt("MULT", "ratio", 0);
        for (int i = 0; i < _icc.Count; i++)
            _icc[i].Box.Value = Math.Clamp(cfg.GetDouble("ICC", _icc[i].Key, 400), 4, 511.75);
        _inMmioFlow = true;
        try
        {
            bool exp = cfg.GetBool("UI", "mmio_exp", false);
            // 修复历史脏状态：mmio_exp=1 但 InpOutX64 未打开时，实验性写入不可能工作，直接回退为关闭。
            if (exp && !State.InpOut.IsOpen)
            {
                exp = false;
                cfg.Set("UI", "mmio_exp", 0, defer: true);
                cfg.Save();
            }
            _mmioExp.IsOn = exp;
        }
        finally { _inMmioFlow = false; }
        _plLock.IsOn = cfg.GetBool("PL", "lock", false);
        UpdatePlInputsEnabled();
        UpdateMmioEditEnabled(_mmioExp.IsOn);
        SyncHwpLockView();
        UpdateTjView();
    }

    private void ReadPl()
    {
        var b = State.Backend;
        if (b is null) { Ui.SetStatus(_plStatus, "驱动未连接", false); return; }
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            // 输入框为 0（不控制该项）= 交由自动：在状态回读后标出目前哪些项是自动
            bool p1Auto = Ui.NumValue(_pl1) <= 0;
            bool p2Auto = Ui.NumValue(_pl2) <= 0;
            string plAutoText = p1Auto && p2Auto ? "，目前：PL1自动，PL2自动"
                : p1Auto ? "，目前：PL1自动"
                : p2Auto ? "，目前：PL2自动" : "";
            // 与 Python power_mix_power.refresh_power 一致：按机器 MSR 0x606 功率/时间单位动态计算上限
            var (pu, _) = MsrAccess.ReadUnits(State.Backend);
            double plMax = MsrAccess.PowerLimitMax(pu);
            double tauMax = MsrAccess.TimeWindowMax(State.Backend);
            _pl1.SetRange(0, plMax); _pl2.SetRange(0, plMax);
            _tau1.SetRange(0, tauMax); _tau2.SetRange(0, tauMax);
            _pl4.SetRange(0, Pl4Max);
            var pl = MsrAccess.ReadPowerLimit(State.Backend);
            if (pl is not null)
            {
                // 与 Python power_mix_power.refresh_power 一致：读取到的硬件实时值回填输入框，
                // 保证输入框与状态栏一致；0 = 不控制该项，保留用户的 0 哨兵不被覆盖。
                if (Ui.NumValue(_pl1) > 0)
                {
                    _pl1.Value = Math.Clamp(pl.Value.Pl1, 1, plMax);
                    _en1.IsOn = pl.Value.En1;
                }
                if (Ui.NumValue(_pl2) > 0)
                {
                    _pl2.Value = Math.Clamp(pl.Value.Pl2, 1, plMax);
                    _en2.IsOn = pl.Value.En2;
                }
                if (Ui.NumValue(_tau1) > 0) _tau1.Value = Math.Clamp(pl.Value.Tau1, 0, tauMax);
                if (Ui.NumValue(_tau2) > 0) _tau2.Value = Math.Clamp(pl.Value.Tau2, 0, tauMax);
                Ui.SetStatus(_plStatus, $"当前：PL1={pl.Value.Pl1:F2} W，PL2={pl.Value.Pl2:F2} W，Tau={pl.Value.Tau1:F2}/{pl.Value.Tau2:F2} s，{(pl.Value.Locked ? "已锁定" : "未锁定")}{plAutoText}", pl.Value.Locked ? null : true);
            }
            else Ui.SetStatus(_plStatus, "读取 PL 失败", false);
            _plLocked = pl?.Locked == true;
            _plLockState.Text = pl is null ? "锁定状态: --" : _plLocked ? "锁定状态: 已锁定（重启前不可修改）" : "锁定状态: 未锁定";
            var pl4 = MsrAccess.ReadPl4(State.Backend);
            _pl4Locked = pl4.Supported && pl4.Locked;
            _pl4Status.Text = (!pl4.Supported
                ? Loc.Pick("PL4 状态: 不支持", "PL4 status: unsupported")
                : pl4.Locked
                    ? Loc.Pick($"PL4 状态: 已锁定（bit31，当前 {pl4.Watts:F2} W）", $"PL4 status: locked (bit31, current {pl4.Watts:F2} W)")
                    : Loc.Pick($"PL4 状态: 未锁定（当前 {pl4.Watts:F2} W）", $"PL4 status: unlocked (current {pl4.Watts:F2} W)"))
                + (pl4.Supported && Ui.NumValue(_pl4) <= 0 ? Loc.Pick("，目前：PL4自动", ", now: PL4 auto") : "");
            _pl4Status.Foreground = Ui.B(!pl4.Supported ? "TextSecondaryBrush" : pl4.Locked ? "BadBrush" : "GoodBrush");
            // 与 PL1/PL2/Tau 一致：0 = 不控制该项（交由 BIOS/EC 自动），保留用户的 0 哨兵不被硬件读数覆盖
            if (pl4.Supported && Ui.NumValue(_pl4) > 0) _pl4.Value = Math.Clamp(pl4.Watts, 0, Pl4Max);
        }
        _plLock.IsEnabled = !_plLocked;
        UpdatePlInputsEnabled();
    }

    private void UpdatePlInputsEnabled()
    {
        // 硬件锁定（bit63）或“不控制 PL”均禁用 PL1/PL2/PL4/Tau 五个输入框，
        // 但两者语义不同：前者是硬件锁，后者是本软件跳过写入。
        bool noPl = _noPl.IsOn;
        bool locked = _plLocked || _plLock.IsOn;
        bool en = !noPl && !locked && !State.SettingsReadOnly && State.Support("write_pl");
        bool p1Auto = (_pl1.DraftValue ?? _pl1.CommittedValue) <= 0;
        bool p2Auto = (_pl2.DraftValue ?? _pl2.CommittedValue) <= 0;
        _pl1.IsEnabled = en; _pl2.IsEnabled = en;
        _tau1.IsEnabled = en && !p1Auto;
        _tau2.IsEnabled = en && !p2Auto;
        _pl4.IsEnabled = en && !_pl4Locked && State.Support("write_pl4");
        _en1.IsEnabled = en && !p1Auto;
        _en2.IsEnabled = en && !p2Auto;
        _plLock.IsEnabled = en && !_plLocked;
        if (_plLocked)
        {
            _plHint.Text = Loc.Pick(
                "已硬件锁定 PL（bit63）：PL1 / PL2 / PL4 / Tau 均不可修改，重启后才能再改。",
                "PL hardware-locked (bit63): PL1/PL2/PL4/Tau are locked until reboot.");
            _plHint.Foreground = Ui.B("BadBrush");
            _plHint.Visibility = Visibility.Visible;
        }
        else if (noPl)
        {
            _plHint.Text = Loc.Pick(
                "已开启「不控制 PL」：本软件不写入 PL1 / PL2 / PL4 / Tau，硬件原值保持不变。",
                "No PL control: this app does not write PL1/PL2/PL4/Tau; hardware values stay unchanged.");
            _plHint.Foreground = Ui.B("WarnBrush");
            _plHint.Visibility = Visibility.Visible;
        }
        else if (_plLock.IsOn)
        {
            _plHint.Text = Loc.Pick(
                "已勾选「锁定 PL（bit63）」：点「应用 MSR」后 PL1 / PL2 / PL4 / Tau 将被硬件锁定，需重启解除。",
                "PL lock (bit63) checked: click Apply MSR to hardware-lock PL1/PL2/PL4/Tau until reboot.");
            _plHint.Foreground = Ui.B("WarnBrush");
            _plHint.Visibility = Visibility.Visible;
        }
        else _plHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>仅离屏自检使用：切换 PL 开关并截图核对置灰与提示文案。</summary>
    internal void SelfTestSetPlSwitches(bool noPl, bool lockPl)
    {
        _noPl.IsOn = noPl;
        _plLock.IsOn = lockPl;
        UpdatePlInputsEnabled();
    }

    internal void SelfTestSetNoHwp(bool noHwp)
    {
        _noHwp.IsOn = noHwp;
        State.Config.Set("HWP", "nohwp", noHwp ? 1 : 0, defer: true);
        ApplySupportVisibility();
    }

    private void UpdateMmioEditEnabled(bool enabled)
    {
        bool driverOpen = State.InpOut.IsOpen;
        bool canWrite = enabled && driverOpen;
        _mmioPl1.IsEnabled = canWrite; _mmioPl2.IsEnabled = canWrite;
        _mmioTau1.IsEnabled = canWrite; _mmioTau2.IsEnabled = canWrite;
        // 写按钮必须同时满足“实验性写入已开启”且“InpOutX64 已打开”，否则关闭时只读对照
        _btnApplyMmio.IsEnabled = canWrite;
        _btnSaveMmio.IsEnabled = canWrite;
        _btnReadMmio.IsEnabled = driverOpen;
        if (!driverOpen && enabled)
            Ui.SetStatus(_mmioStatus, "未启用 InpOutX64：无法读取/写入 MMIO（可在设置页开启，立即生效）", false);
    }

    private bool _inMmioFlow;

    private void RevertMmioToggle(bool value, string status)
    {
        _inMmioFlow = true;
        try
        {
            _mmioExp.IsOn = value;
            State.Config.Set("UI", "mmio_exp", 0, defer: true);
            State.Config.Save();
            UpdateMmioEditEnabled(false);
            Ui.SetStatus(_mmioStatus, status, false);
        }
        finally { _inMmioFlow = false; }
    }

    private async Task OnMmioExpToggled()
    {
        if (_inMmioFlow) return;
        bool want = _mmioExp.IsOn;
        _inMmioFlow = true;
        try
        {
            if (want)
            {
                bool ok = await Dialogs.ConfirmAsync(App.MainWin!, "实验性功能",
                    "确定启用 MMIO 写入吗？\n\n• 直接写物理内存修改 MMIO 功耗限制，需要 InpOutX64 驱动。\n• 带 EC/BIOS 的机器可能随后把值改回，不保证生效。\n• 写入错误的值可能导致系统不稳定或无法启动。\n仅建议了解风险的高级用户使用；不确定请点“取消”。",
                    "我已了解，启用", "取消");
                if (!ok)
                {
                    // 任一步拒绝都视为整体拒绝：恢复开关、不写入 mmio_exp=1
                    RevertMmioToggle(false, "已取消：实验性写入未启用（MMIO 保持只读）");
                    return;
                }
                // 未启用 InpOutX64 时询问是否现在打开驱动；选“否”也视为整体拒绝
                if (!State.InpOut.IsOpen)
                {
                    bool enableDriver = await Dialogs.ConfirmAsync(App.MainWin!, "打开 InpOutX64",
                        "MMIO 读写需要 InpOutX64 驱动，是否现在打开？\n\n• 不打开则无法读取/写入 MMIO，编辑框无法预填当前值。\n• InpOutX64 是未签名的内核驱动，可能与第三方安全软件冲突，或与支持“内存完整性”的系统不兼容。\n选“是”立即打开；选“否”则取消启用实验性写入（仍可在设置页手动开启驱动后再来启用）。",
                        "是，打开驱动", "否，取消启用");
                    if (!enableDriver)
                    {
                        RevertMmioToggle(false, "未打开 InpOutX64：实验性写入已取消（MMIO 保持只读）");
                        return;
                    }
                    State.SetInpOutEnabled(true);
                    if (!State.InpOut.IsOpen)
                    {
                        RevertMmioToggle(false, "InpOutX64 未能打开：实验性写入未启用（MMIO 保持只读）");
                        return;
                    }
                }
                // 最终再次确认驱动已打开，避免任何竞态下出现“写入已启用但无法使用”
                if (!State.InpOut.IsOpen)
                {
                    RevertMmioToggle(false, "InpOutX64 未打开：实验性写入未启用（MMIO 保持只读）");
                    return;
                }
                State.Config.Set("UI", "mmio_exp", 1, defer: true);
                State.Config.Save();
                UpdateMmioEditEnabled(true);
                RefreshMmio();
                Ui.SetStatus(_mmioStatus, "实验性写入已启用：改完点“应用 MMIO”", true);
            }
            else
            {
                State.Config.Set("UI", "mmio_exp", 0, defer: true);
                State.Config.Save();
                UpdateMmioEditEnabled(false);
                RefreshMmio();
                Ui.SetStatus(_mmioStatus, "实验性写入已关闭（MMIO 恢复只读）", true);
            }
        }
        finally { _inMmioFlow = false; }
    }

    private void RefreshMmio()
    {
        if (!State.InpOut.IsOpen)
        {
            _btnReadMmio.IsEnabled = false;
            Ui.SetStatus(_mmioStatus, "未启用 InpOutX64：无法读取 MMIO（可在设置页开启，立即生效）", false);
            return;
        }
        _btnReadMmio.IsEnabled = true;
        var pl = MsrAccess.ReadMmioPowerLimit(State.InpOut, State.Backend);
        if (pl is null)
        {
            Ui.SetStatus(_mmioStatus, "MMIO 读取失败（地址受保护或平台不支持）", false);
            return;
        }
        // 与 Python refresh_mmio 一致：MMIO 功率上限按 MMIO 单位寄存器动态计算
        try
        {
            uint unitRaw = State.InpOut.ReadPhysicalDword(MsrRegisters.MCHBAR_BASE + MsrRegisters.MMIO_RAPL_UNIT);
            var (mmioPu, _, _) = MsrAccess.MmioUnits(unitRaw, State.Backend);
            double mmioPlMax = MsrAccess.PowerLimitMax(mmioPu);
            _mmioPl1.SetRange(0, mmioPlMax); _mmioPl2.SetRange(0, mmioPlMax);
        }
        catch { }
        _mmioPl1.Value = Math.Max(0, Math.Min(_mmioPl1.Maximum, pl.Value.Pl1));
        _mmioPl2.Value = Math.Max(0, Math.Min(_mmioPl2.Maximum, pl.Value.Pl2));
        _mmioTau1.Value = Math.Max(0, Math.Min(3670016, pl.Value.Tau1));
        _mmioTau2.Value = Math.Max(0, Math.Min(3670016, pl.Value.Tau2));
        string msg = pl.Value.UnitFallback
            ? "⚠ MMIO 单位寄存器未获取到有效数据，读数由 MSR 单位推算，可能不可靠；请以 MSR 值为准。"
            : "只读对照：本机若由 EC/BIOS 管理功耗，实际生效的可能是 MMIO 值" + (pl.Value.Locked ? "（已锁定）" : "");
        Ui.SetStatus(_mmioStatus, msg, !pl.Value.UnitFallback);
    }

    private async Task ApplyMmio(bool save)
    {
        if (!State.InpOut.IsOpen) { Ui.SetStatus(_mmioStatus, "MMIO 写入失败：未启用 InpOutX64", false); return; }
        bool confirm = await Dialogs.ConfirmAsync(App.MainWin!, "写入 MMIO 功耗墙",
            "将把当前 MMIO PL1/PL2 与时间窗写入物理内存，确定继续吗？", "写入", "取消");
        if (!confirm) return;
        var res = MsrAccess.WriteMmioPowerLimit(State.InpOut,
            Ui.NumValue(_mmioPl1), Ui.NumValue(_mmioPl2), Ui.NumValue(_mmioTau1), Ui.NumValue(_mmioTau2));
        string msg = $"MMIO 写入{(res.Ok ? "成功" : "失败")}：{res.Message}";
        if (res.Ok && save)
        {
            var cfg = State.Config;
            cfg.Set("UI", "mmio_exp", 1, defer: true);
            cfg.Set("MMIO", "pl1", Math.Round(Ui.NumValue(_mmioPl1), 2), defer: true);
            cfg.Set("MMIO", "pl2", Math.Round(Ui.NumValue(_mmioPl2), 2), defer: true);
            cfg.Set("MMIO", "tau1", Math.Round(Ui.NumValue(_mmioTau1), 2), defer: true);
            cfg.Set("MMIO", "tau2", Math.Round(Ui.NumValue(_mmioTau2), 2), defer: true);
            SaveConfig();
            msg += "（已保存开关与数值；启动时若未开启 InpOutX64 会自动跳过）";
        }
        Ui.SetStatus(_mmioStatus, msg, res.Ok);
        App.MainWin?.SetStatus(msg);
        if (res.Ok) RefreshMmio();
    }

    private void ReadRatios()
    {
        var b = State.Backend;
        if (b is null) { Ui.SetStatus(_ratioStatus, "驱动未连接", false); return; }
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            var pCores = State.PCoreCpus();
            var eCores = State.ECoreCpus();
            var p = ChannelCommands.ReadPcoreRatios(State.Backend, State.Arch, pCores, _pBoxes.Count);
            List<int>? e = null;
            if (p is not null && p.Count > 0)
            {
                if (_defaultPRatios.Count == 0)
                    _defaultPRatios.AddRange(p.Select(v => Math.Clamp(v, 8, 85)));
                _ratioGuard = true;
                try
                {
                    for (int i = 0; i < _pBoxes.Count; i++)
                    {
                        int v = p.Count == 1 ? p[0] : (i < p.Count ? p[i] : p[p.Count - 1]);
                        _pBoxes[i].Value = Math.Clamp(v, 8, 85);
                    }
                    _allCoreRatio.Value = Math.Clamp(_pBoxes.Count > 0 ? Ui.NumValue(_pBoxes[^1]) : 48, 8, 85);
                }
                finally { _ratioGuard = false; }
            }
            if (_eBoxes.Count > 0)
            {
                e = ChannelCommands.ReadEcoreRatios(State.Backend, eCores, _eBoxes.Count);
                if (e is not null && e.Count > 0)
                {
                    _ratioGuard = true;
                    try
                    {
                        for (int i = 0; i < _eBoxes.Count; i++)
                        {
                            int v = e.Count == 1 ? e[0] : (i < e.Count ? e[i] : e[e.Count - 1]);
                            _eBoxes[i].Value = Math.Clamp(v, 8, 85);
                        }
                    }
                    finally { _ratioGuard = false; }
                }
            }
            var ring = ChannelCommands.ReadRing(State.Backend);
            if (ring is not null)
            {
                _ringMin.Value = ring.Value.Min;
                _ringMax.Value = ring.Value.Max;
                if (ring.Value.DownBin is not null) _ringBin.IsOn = ring.Value.DownBin.Value;
            }
            bool any = p is { Count: > 0 } || e is { Count: > 0 } || ring is not null;
            Ui.SetStatus(_ratioStatus, any ? "已读取当前倍频（按当前通道命令路径）" : "未读到倍频（当前通道可能不支持或驱动未就绪）", any);
            _ratioPath.Text = ChannelCommands.DescribeRatios(State.Backend);
        }
    }

    private void SaveConfig()
    {
        State.EnableAutoApply();
        State.Config.Save();
    }

    private void ApplyPower(bool save) => WithTransientConfig(save, () =>
    {
        var cfg = State.Config;
        cfg.Set("PL", "pl1", Math.Round(Ui.NumValue(_pl1), 2), defer: true);
        cfg.Set("PL", "pl2", Math.Round(Ui.NumValue(_pl2), 2), defer: true);
        cfg.Set("PL", "tau1_sec", Math.Round(Ui.NumValue(_tau1), 2), defer: true);
        cfg.Set("PL", "tau2_sec", Math.Round(Ui.NumValue(_tau2), 2), defer: true);
        cfg.Set("PL", "en1", _en1.IsOn ? 1 : 0, defer: true);
        cfg.Set("PL", "en2", _en2.IsOn ? 1 : 0, defer: true);
        cfg.Set("PL", "nopl", _noPl.IsOn ? 1 : 0, defer: true);
        cfg.Set("PL", "lock", _plLock.IsOn ? 1 : 0, defer: true);
        cfg.Set("PL4", "w", Math.Round(Ui.NumValue(_pl4), 2), defer: true);
        string msg = State.ApplyPowerFromConfig(silent: false);
        if (_plLock.IsOn && !_noPl.IsOn && State.Backend is not null)
        {
            lock (State.Gate)
            {
                if (State.Backend is not null)
                {
                    var (lok, lerr) = MsrAccess.WritePowerLimit(State.Backend, pl1: Ui.NumValue(_pl1), pl2: Ui.NumValue(_pl2), tau1: Ui.NumValue(_tau1), tau2: Ui.NumValue(_tau2), en1: _en1.IsOn, en2: _en2.IsOn, lockBit: true);
                    msg += lok ? "；PL 已锁定" : $"；锁定失败: {lerr}";
                }
            }
        }
        if (save) { SaveConfig(); msg += "（已保存）"; }
        Ui.SetStatus(_plStatus, msg, !msg.Contains("失败"));
        App.MainWin?.SetStatus(msg);
        // 应用后回读硬件生效值回填输入框
        ReadPl();
        RefreshMmio();
    });

    private void ApplyIcc(bool save) => WithTransientConfig(save, () =>
    {
        if (State.Backend is null) { Ui.SetStatus(_iccStatus, "驱动未连接", false); return; }
        // 与 Python power_mix_power.apply_icc 一致：只写已检测可用的域，不夹带 PL/PL4，
        // 不对已隐藏的不存在 domain 发 0x17 命令（避免 status=6 假失败）。
        int okCount = 0, failCount = 0, skipCount = 0;
        var marks = new Dictionary<int, bool>();
        var errors = new List<string>();
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            foreach (var (key, domain, box, slider, status, host) in _icc)
            {
                if (host.Visibility != Visibility.Visible || !box.IsEnabled) { skipCount++; continue; }
                double amps = Math.Round(Ui.NumValue(box), 2);
                State.Config.Set("ICC", key, amps, defer: true);
                var (ok, err) = ChannelCommands.WriteIccMax(State.Backend, domain, amps);
                marks[domain] = ok;
                if (ok) okCount++;
                else { failCount++; if (err is not null) errors.Add(err); }
            }
        }
        // 应用后回读硬件生效值回填输入框（不保留写入标记）
        RefreshIcc();
        string msg = $"IccMax 已应用：成功 {okCount} 个域";
        if (skipCount > 0) msg += $"，跳过 {skipCount} 个不可用域";
        if (failCount > 0) msg += $"，失败 {failCount} 个域" + (errors.Count > 0 ? $"（{string.Join("；", errors)}）" : "");
        if (save) { SaveConfig(); msg += "（已保存）"; }
        Ui.SetStatus(_iccStatus, msg, failCount == 0);
        App.MainWin?.SetStatus(msg);
    });

    private void ApplyRatios(bool save) => WithTransientConfig(save, () =>
    {
        NormalizePBase();
        var cfg = State.Config;
        string pCsv = string.Join(",", _pBoxes.Select(b => ((int)Math.Round(Ui.NumValue(b))).ToString()));
        if (pCsv.Length > 0) cfg.Set("RATIO", "p", pCsv, defer: true);
        if (_eBoxes.Count > 0)
        {
            string eCsv = string.Join(",", _eBoxes.Select(b => ((int)Math.Round(Ui.NumValue(b))).ToString()));
            cfg.Set("RATIO", "e", eCsv, defer: true);
        }
        cfg.Set("RATIO", "ring_min", (int)Math.Round(Ui.NumValue(_ringMin)), defer: true);
        cfg.Set("RATIO", "ring_max", (int)Math.Round(Ui.NumValue(_ringMax)), defer: true);
        // 与 Python 版一致：仅当探测到 0x620 bit63 可写时才写入 ringbin，避免不可写平台误报失败。
        if (State.SupportMap.TryGetValue("ringbin", out var rb) && rb)
            cfg.Set("RATIO", "ringbin", _ringBin.IsOn ? 1 : 0, defer: true);
        string msg = State.ApplyRatiosFromConfig();
        if (save) { SaveConfig(); msg += "（已保存）"; }
        Ui.SetStatus(_ratioStatus, msg.Length > 0 ? msg : "无需修改", msg.Length > 0 && !msg.Contains("失败"));
        App.MainWin?.SetStatus(msg);
        ReadRatios();
    });

    /// <summary>
    /// 倍频实时防呆（与 Python 版 _ratio_changed / _ecore_changed 一致）：
    /// 8..max 夹取；第 N 档不能高于第 N-1 档；第 N 档下调时同步下调所有更高档；给出状态提示。
    /// </summary>
    private void OnRatioChanged(bool isP, int index)
    {
        if (_ratioGuard) return;
        var boxes = isP ? _pBoxes : _eBoxes;
        if (index < 0 || index >= boxes.Count) return;
        int max = 85;
        string kind = Loc.Pick(isP ? "P 核" : "E 核", isP ? "P-core" : "E-core");
        _ratioGuard = true;
        try
        {
            int value = (int)Math.Round(Ui.NumValue(boxes[index]));
            int target = Math.Clamp(value, 8, max);
            if (target != value)
            {
                boxes[index].Value = target;
                Ui.SetStatus(_ratioStatus, Loc.Pick(
                    $"倍频需在 8-{max} 之间，{index + 1} 核档已自动调整为 {target}x",
                    $"Ratio must be 8-{max}; tier {index + 1} adjusted to {target}x"), true);
                value = target;
            }
            if (index > 0)
            {
                int prev = (int)Math.Round(Ui.NumValue(boxes[index - 1]));
                if (value > prev)
                {
                    boxes[index].Value = prev;
                    Ui.SetStatus(_ratioStatus, Loc.Pick(
                        $"{index + 1} 核档不能高于 {index} 核档，已自动调整为 {prev}x",
                        $"Tier {index + 1} cannot exceed tier {index}; adjusted to {prev}x"), true);
                    value = prev;
                }
            }
            var lowered = new List<int>();
            for (int j = index + 1; j < boxes.Count; j++)
            {
                if (Math.Round(Ui.NumValue(boxes[j])) > value)
                {
                    boxes[j].Value = value;
                    lowered.Add(j + 1);
                }
            }
            if (lowered.Count > 0)
                Ui.SetStatus(_ratioStatus, Loc.Pick(
                    $"{index + 1} 核档设为 {value}x，{string.Join("、", lowered)} 核档已同步下调",
                    $"Tier {index + 1} set to {value}x; tiers {string.Join(", ", lowered)} lowered to match"), true);
        }
        finally { _ratioGuard = false; }
    }

    private void NormalizePBase()
    {
        _ratioGuard = true;
        try
        {
            int prev = 85;
            bool changed = false;
            for (int i = 0; i < _pBoxes.Count; i++)
            {
                int v = Math.Clamp((int)Math.Round(Ui.NumValue(_pBoxes[i])), 8, 85);
                if (v > prev) { v = prev; changed = true; }
                if (Math.Abs(Ui.NumValue(_pBoxes[i]) - v) > 0.01) { _pBoxes[i].Value = v; changed = true; }
                prev = v;
            }
            if (changed) Ui.SetStatus(_ratioStatus, "已按“核心越多、倍频不高于核心越少”的规则修正倍频顺序", true);
        }
        finally { _ratioGuard = false; }
    }

    private void ApplyAllCoreRatio()
    {
        int v = Math.Clamp((int)Math.Round(Ui.NumValue(_allCoreRatio)), 8, 85);
        _ratioGuard = true;
        try { foreach (var b in _pBoxes) b.Value = v; }
        finally { _ratioGuard = false; }
        Ui.SetStatus(_ratioStatus, $"已把全部 {_pBoxes.Count} 个 P 核档位设为 {v}x，点“应用倍频”写入", true);
    }

    private void RestoreDefaultRatios()
    {
        if (_defaultPRatios.Count == 0)
        {
            Ui.SetStatus(_ratioStatus, "还没有读到默认 P 核倍频，请先点“读取”", false);
            return;
        }
        _ratioGuard = true;
        try
        {
            for (int i = 0; i < _pBoxes.Count && i < _defaultPRatios.Count; i++)
                _pBoxes[i].Value = Math.Clamp(_defaultPRatios[i], 8, 85);
        }
        finally { _ratioGuard = false; }
        Ui.SetStatus(_ratioStatus, "已恢复为启动时读取的默认 P 核倍频（点“应用倍频”写入）", true);
    }

    private void ReadMultiplier()
    {
        var b = State.Backend;
        if (b is null) { Ui.SetStatus(_swStatus, "驱动未连接", false); return; }
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            var m = MsrAccess.ReadPerfCtl(State.Backend);
            if (m is not null) _mult.Value = (m.Value >> 8) & 0xFF;
        }
    }

    private void ReadRingBin()
    {
        var b = State.Backend;
        if (b is null) return;
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            var rb = ChannelCommands.ReadRingDownBin(State.Backend);
            if (rb is not null) _ringBin.IsOn = rb.Value;
        }
    }

    private void ApplyRingBinOnly()
    {
        var b = State.Backend;
        if (b is null) { Ui.SetStatus(_ratioStatus, "驱动未连接", false); return; }
        if (!State.SupportMap.TryGetValue("ringbin", out var rb) || !rb)
        {
            Ui.SetStatus(_ratioStatus, "本机 Ring Down Bin 探测为不可写（当前通道可能不允许 / 已锁定）", false);
            return;
        }
        bool ok = false, verified = false;
        lock (State.Gate)
        {
            if (State.Backend is not null)
            {
                ok = ChannelCommands.SetRingDownBin(State.Backend, _ringBin.IsOn);
                // 与 Python 版一致：写入后回读校验，防止 BIOS 锁定或通道静默拒绝。
                var back = ChannelCommands.ReadRingDownBin(State.Backend);
                verified = ok && back is not null && back.Value == _ringBin.IsOn;
            }
        }
        if (verified)
        {
            State.Config.Set("RATIO", "ringbin", _ringBin.IsOn ? 1 : 0, defer: true);
            State.Config.Save(); // 立即落盘
            Ui.SetStatus(_ratioStatus, $"Ring Down Bin 已应用：{(_ringBin.IsOn ? "开启" : "关闭")}", true);
        }
        else Ui.SetStatus(_ratioStatus, "Ring Down Bin 写入失败或回读不一致（当前通道可能不允许 / 已锁定）", false);
        ReadRingBin();
    }

    private void AddRatioSection(StackPanel body, string title, string colorKey, int count,
        List<NumericBox> boxes, double defaultValue, double boxWidth = 86)
    {
        body.Children.Add(Ui.T(title, 13, colorKey, wrap: false, semi: true));
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
        for (int c = 0; c < 4; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int rows = Math.Max(1, (count + 1) / 2);
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < count; i++)
        {
            int pair = i / rows;
            int row = i % rows;
            int labelCol = pair * 2;
            int boxCol = labelCol + 1;
            var label = Ui.T($"{i + 1} 核", 12.5, "TextSecondaryBrush", wrap: false);
            var box = Ui.Num(defaultValue, 8, 85, 1, 0, boxWidth, "×");
            int idx = boxes.Count;
            bool isP = ReferenceEquals(boxes, _pBoxes);
            box.ValueChanged += (_, _) => OnRatioChanged(isP, idx);
            boxes.Add(box);
            Grid.SetRow(label, row); Grid.SetColumn(label, labelCol); grid.Children.Add(label);
            Grid.SetRow(box, row); Grid.SetColumn(box, boxCol); grid.Children.Add(box);
        }
        body.Children.Add(grid);
    }

    // ---------------- HWP 定频联动（对应 Python power_mix_hwp.py） ----------------

    private static int RatioToHwpLevel(int ratio, int highest, int maxRatio)
    {
        if (ratio <= 0 || highest <= 0 || maxRatio <= 0) return Math.Clamp(ratio, 0, 255);
        return (int)Math.Round(ratio * (double)highest / maxRatio, MidpointRounding.AwayFromZero);
    }

    private static int HwpLevelToRatio(int level, int highest, int maxRatio)
    {
        if (level <= 0 || highest <= 0 || maxRatio <= 0) return level;
        return (int)Math.Round(level * (double)maxRatio / highest, MidpointRounding.AwayFromZero);
    }

    /// <summary>定频目标：P 核取倍频表最后一档（全核睿频），E 核取 E 核倍频；倍频→性能级别按硬件端点反推比例因子。</summary>
    private (int PLevel, int ELevel, int PHighest, int EHighest, int PMaxRatio, int EMaxRatio) LockTargets()
    {
        int pRatio = _pBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_pBoxes[^1])) : 0;
        int eRatio = _eBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_eBoxes[^1])) : 0;
        int pH = 0, eH = 0, pMax = 0, eMax = 0;
        var b = State.Backend;
        if (b is not null)
        {
            lock (State.Gate)
            {
                if (State.Backend is null) return (0, 0, 0, 0, 0, 0);
                var pIdx = State.Sampler?.PIndices ?? new List<int> { 0 };
                pH = MsrAccess.ReadHwpCapability(b, pIdx.Count > 0 ? pIdx[0] : 0)?.Highest ?? 0;
                var eIdx = State.Sampler?.EIndices ?? new List<int>();
                if (eIdx.Count > 0) eH = MsrAccess.ReadHwpCapability(b, eIdx[0])?.Highest ?? 0;
                var pr = MsrAccess.ReadTurboRatios(b, State.Arch);
                pMax = pr is { Count: > 0 } ? pr.Max() : 0;
                var er = MsrAccess.ReadEcoreRatios(b);
                eMax = er is { Count: > 0 } ? er.Max() : 0;
            }
        }
        int pLevel = Math.Clamp(RatioToHwpLevel(pRatio, pH, pMax), 0, 255);
        int eLevel = Math.Clamp(RatioToHwpLevel(eRatio, eH, eMax), 0, 255);
        if (pH > 0) pLevel = Math.Min(pLevel, pH);
        if (eH > 0) eLevel = Math.Min(eLevel, eH);
        return (pLevel, eLevel, pH, eH, pMax, eMax);
    }

    /// <summary>
    /// EPP / HWP Min / HWP Max / EPB 启用态的唯一裁决处（ApplySupportVisibility、LoadConfig、_hwpEn.Toggled、_noHwp.Toggled
    /// 等都会调用）：可写、可读、未开「不控制 HWP」、且「HWP 定频」开启时一并置灰。两处规则统一，切页回来不会把已置灰的框又启用。
    /// </summary>
    private void SyncHwpLockView()
    {
        bool readable = !State.SupportMap.TryGetValue("hwp_readable", out bool r) || r;
        bool hwpControl = !State.SettingsReadOnly && !_noHwp.IsOn && State.Support("write_hwp");
        bool enabled = hwpControl && _hwpEn.IsOn;
        bool lockOn = enabled && _hwpLock.IsOn;
        _hwpLockTarget.Visibility = lockOn ? Visibility.Visible : Visibility.Collapsed;
        // 定频时四个字段标签追加「（已锁定）」，输入框显示实际写入的设定值
        SetHwpFieldLabel(_eppLabel, "EPP (0-255)", lockOn);
        SetHwpFieldLabel(_hMinLabel, "HWP Min", lockOn);
        SetHwpFieldLabel(_hMaxLabel, "HWP Max", lockOn);
        SetHwpFieldLabel(_epbLabel, "EPB (0-15)", lockOn);
        foreach (var box in new[] { _epp, _hMin, _hMax })
            box.IsEnabled = enabled && readable && !lockOn;
        bool epbOk = !State.SettingsReadOnly && !_noHwp.IsOn && State.Support("epb") && State.Support("write_epb") && !lockOn;
        _epb.IsEnabled = epbOk;
        _btnApplyEpb.IsEnabled = epbOk;
        // 定频期间「读取 HWP」置灰：读取会把输入框改成系统实时值、与定频展示冲突（关闭定频时自动读取恢复）
        _btnReadHwp.IsEnabled = State.Support("hwp_readable") && !lockOn;
        if (!lockOn) { _hwpLockTarget.Text = ""; return; }
        var (pVal, eVal, pH, eH, pMax, eMax) = LockTargets();
        // 输入框同步为实际写入的设定值：EPP=0、EPB=0、HWP Min=P 核保底档（Max 未被修改，保持原值）
        _epp.Value = 0;
        _epb.Value = 0;
        if (pVal > 0) _hMin.Value = pVal;
        var parts = new List<string>();
        if (pVal > 0) parts.Add($"P核{HwpLevelToRatio(pVal, pH, pMax)}X");
        if (eVal > 0) parts.Add($"E核{HwpLevelToRatio(eVal, eH, eMax)}X");
        _hwpLockTarget.Text = Loc.Pick(
            parts.Count > 0 ? "定频目标：" + string.Join("/", parts) + "（可向上睿频）" : "定频目标：无（倍频为 0）",
            parts.Count > 0 ? "Fixed-frequency target: " + string.Join("/", parts) + " (can boost higher)" : "Fixed-frequency target: none (ratio 0)");
    }

    /// <summary>字段标签追加/移除「（已锁定）」后缀。</summary>
    private void SetHwpFieldLabel(TextBlock? label, string baseText, bool locked)
    {
        if (label is null) return;
        label.Text = baseText + (locked ? Loc.Pick("（已锁定）", " (locked)") : "");
    }

    private void OnHwpLockToggled()
    {
        bool on = _hwpLock.IsOn;
        if (on)
        {
            _c1eBeforeLock = _c1e.IsOn;
            _eistBeforeLock = _speedStep.IsOn;
            try { _minStateBeforeLock ??= CoVolt.Core.Hardware.PowerPlan.GetMinState(); } catch { }
            _hwpEn.IsOn = true;
            _keepEpp.IsOn = true;
            _keepHwp.IsOn = true;
            _c1e.IsOn = false;
            _speedStep.IsOn = true;
            _lockPlan.IsOn = true;
        }
        else
        {
            _hwpEn.IsOn = true;
            _keepEpp.IsOn = false;
            _keepHwp.IsOn = false;
            _lockPlan.IsOn = false;
            _c1e.IsOn = _c1eBeforeLock ?? true;
            _speedStep.IsOn = _eistBeforeLock ?? true;
        }
        SyncHwpLockView();
        ApplyHwpLockPreset(on);
    }

    /// <summary>定频开关立即生效：开=min=max=目标 + EPP=0 + 电源计划 100%；关=放开 HWP 请求并自动读取稳定值。</summary>
    private void ApplyHwpLockPreset(bool on)
    {
        var cfg = State.Config;
        cfg.Set("HWP", "lock", on ? 1 : 0, defer: true);
        cfg.Set("HWP", "lock_plan", on ? 1 : 0, defer: true);
        cfg.Set("HWP", "keep", on ? 1 : 0, defer: true);
        cfg.Set("HWP", "keep_minmax", on ? 1 : 0, defer: true);
        cfg.Save(); // 先落盘定频开关状态（关闭分支后续无配置写入）
        var b = State.Backend;
        if (b is null || !State.HasHwp) return;
        var pIdx = State.Sampler?.PIndices ?? Enumerable.Range(0, State.Sampler?.CpuCount ?? Environment.ProcessorCount).ToList();
        var eIdx = State.Sampler?.EIndices ?? new List<int>();
        if (on)
        {
            var (pVal, eVal, _, _, _, _) = LockTargets();
            // 定频保持定时器（250ms）从这里缓存的目标级别开始写
            _lockPLevel = pVal; _lockELevel = eVal;
            _lastLockTargetTick = Environment.TickCount64;
            _lastLockPlanTick = Environment.TickCount64;
            int pRatio = _pBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_pBoxes[^1])) : 0;
            int eRatio = _eBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_eBoxes[^1])) : 0;
            cfg.Set("HWP", "lock_p", pRatio, defer: true);
            cfg.Set("HWP", "lock_e", eRatio, defer: true);
            cfg.Set("HWP", "epp", 0, defer: true);
            cfg.Set("HWP", "epb", 0, defer: true);
            cfg.Set("HWP", "c1e", 0, defer: true);
            cfg.Set("HWP", "speedstep", 1, defer: true);
            cfg.Set("HWP", "hwp_en", 1, defer: true);
            cfg.Save(); // 定频预设写入后立即落盘
            string status;
            lock (State.Gate)
            {
                try
                {
                    bool planOk = CoVolt.Core.Hardware.PowerPlan.SetMinState(100);
                    // 先确保 HWP 真正启用（0x770 bit0），否则 HWP_REQUEST 写了也不生效
                    MsrAccess.SetHwpEnabled(b, true);
                    // 只钉下限（min=全核睿频档），max/desired 不动：轻载保底全核睿频，向上睿频不受影响
                    if (pVal > 0) WriteHwpFloor(b, pIdx, pVal);
                    if (eVal > 0) WriteHwpFloor(b, eIdx, eVal);
                    MsrAccess.WriteHwpRequest(b, epp: 0, indices: pIdx.Concat(eIdx).ToList());
                    MsrAccess.WriteHwpPkgRequest(b, epp: 0);
                    MsrAccess.SetC1e(b, false);
                    MsrAccess.SetSpeedStep(b, true);
                    MsrAccess.SetEpb(b, 0);
                    string pTxt = pRatio > 0 ? pRatio + "X" : "-";
                    string eTxt = eRatio > 0 ? eRatio + "X" : "-";
                    status = Loc.Pick(
                        $"HWP 定频已开启：保底下限 P {pTxt} / E {eTxt}（轻载不低于全核睿频，可向上睿频；{(planOk ? "电源计划=100%" : "电源计划设置失败")}）",
                        $"HWP fixed frequency enabled: floor P {pTxt} / E {eTxt} (won't drop below all-core turbo, can boost higher; {(planOk ? "plan=100%" : "plan failed")})");
                }
                catch (Exception ex) { status = Loc.Pick("HWP 定频失败：" + ex.Message, "HWP fixed frequency failed: " + ex.Message); }
            }
            Ui.SetStatus(_hwpStatus, status, !status.Contains("失败") && !status.Contains("failed"));
        }
        else
        {
            lock (State.Gate)
            {
                try
                {
                    // 放开下限：把 min 清回 0（max/desired 本就没被改，不需要还原倍频上限表）
                    MsrAccess.WriteHwpRequest(b, hmin: 0, indices: pIdx.Concat(eIdx).ToList());
                }
                catch { }
            }
            State.RestorePowerPlan();
            Ui.SetStatus(_hwpStatus, Loc.Pick("HWP 定频已关闭：频率下限已放开、电源计划已恢复，正在读取当前值", "HWP fixed frequency disabled: frequency floor released, restoring power plan and reading"), true);
            _autoReadTries = 0;
            _autoReadStreak = 0;
            _autoReadPrev = null;
            _ = AutoReadAfterUnlockAsync();
        }
    }

    /// <summary>关定频后自动读取硬件当前值：跳过 min&lt;=1 的放开过渡态，连续 2 次 min/max 一致才算稳定，最多 8 轮。</summary>
    private async Task AutoReadAfterUnlockAsync()
    {
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(800);
            if (_hwpLock.IsOn) return;
            (int Min, int Max)? cur = null;
            lock (State.Gate)
            {
                if (State.Backend is not null && State.HasHwp)
                {
                    var h = MsrAccess.ReadHwp(State.Backend);
                    if (h is not null) cur = (h.Value.Min, h.Value.Max);
                }
            }
            if (cur is null) continue;
            bool isRelease = cur.Value.Min <= 1;
            bool same = !isRelease && _autoReadPrev is not null && cur.Value == _autoReadPrev.Value;
            _autoReadStreak = same ? _autoReadStreak + 1 : 0;
            _autoReadPrev = cur;
            if ((!isRelease && _autoReadStreak >= 2) || i == 7)
            {
                ReadHwp();
                return;
            }
        }
    }

    private void UpdateTjView()
    {
        bool writable = !State.SettingsReadOnly && State.Support("tjmax");
        _tjmax.IsEnabled = writable;
        _tjStatus.Text = writable
            ? Loc.Pick($"TjMax: {Ui.NumValue(_tjmax):F0} °C（可修改）", $"TjMax: {Ui.NumValue(_tjmax):F0} °C (writable)")
            : Loc.Pick("TjMax：本机写入无效/已锁定（只读）", "TjMax: locked / not writable (read-only)");
        _tjStatus.Foreground = Ui.B(writable ? "GoodBrush" : "BadBrush");
    }

    private void ApplyEpb()
    {
        var b = State.Backend;
        if (b is null || State.SettingsReadOnly || !State.Support("epb") || !State.Support("write_epb"))
        {
            Ui.SetStatus(_hwpStatus, "当前通道不支持写入 EPB", false);
            return;
        }
        int epb = (int)Math.Round(Ui.NumValue(_epb));
        bool ok = MsrAccess.SetEpb(b, epb);
        if (ok) State.Config.Set("HWP", "epb", epb);
        string msg = ok ? $"已应用 EPB={epb}" : "EPB 写入失败";
        Ui.SetStatus(_hwpStatus, msg, ok);
        App.MainWin?.SetStatus(msg);
        ReadHwp();
    }

    private void ApplyHwp(bool save) => WithTransientConfig(save, () =>
    {
        var cfg = State.Config;
        cfg.Set("HWP", "nohwp", _noHwp.IsOn ? 1 : 0, defer: true);
        if (_noHwp.IsOn)
        {
            string skip = "不控制 HWP：已交由系统 / 原厂控制台管理";
            if (save) { SaveConfig(); skip += "（已保存）"; }
            Ui.SetStatus(_hwpStatus, skip, true);
            App.MainWin?.SetStatus(skip);
            ReadHwp();
            return;
        }
        cfg.Set("HWP", "hwp_en", _hwpEn.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "epp", (int)Math.Round(Ui.NumValue(_epp)), defer: true);
        cfg.Set("HWP", "hwp_min", (int)Math.Round(Ui.NumValue(_hMin)), defer: true);
        cfg.Set("HWP", "hwp_max", (int)Math.Round(Ui.NumValue(_hMax)), defer: true);
        cfg.Set("HWP", "lock", _hwpLock.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "lock_p", _pBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_pBoxes[^1])) : 0, defer: true);
        cfg.Set("HWP", "lock_e", _eBoxes.Count > 0 ? (int)Math.Round(Ui.NumValue(_eBoxes[^1])) : 0, defer: true);
        cfg.Set("HWP", "epb", (int)Math.Round(Ui.NumValue(_epb)), defer: true);
        cfg.Set("HWP", "c1e", _c1e.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "speedstep", _speedStep.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "lock_plan", _lockPlan.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "keep", _keepEpp.IsOn ? 1 : 0, defer: true);
        cfg.Set("HWP", "keep_minmax", _keepHwp.IsOn ? 1 : 0, defer: true);
        cfg.Set("MULT", "keep", _keepMult.IsOn ? 1 : 0, defer: true);
        if (_hwpLock.IsOn) SyncHwpLockView();
        string msg = State.ApplyHwpFromConfig();
        if (save) { SaveConfig(); msg += "（已保存）"; }
        Ui.SetStatus(_hwpStatus, msg.Length > 0 ? msg : "无需修改", msg.Length > 0 && !msg.Contains("失败"));
        App.MainWin?.SetStatus(msg);
        // 应用后回读 HWP/EPB 生效值回填输入框
        ReadHwp();
    });

    private void ApplySwitches(bool save) => WithTransientConfig(save, () =>
    {
        var cfg = State.Config;
        cfg.Set("SW", "turbo_disable", _turboOff.IsOn ? 1 : 0, defer: true);
        cfg.Set("SW", "bd_prochot", _bdProchot.IsOn ? 1 : 0, defer: true);
        cfg.Set("SW", "clock_mod", _clockMod.IsOn ? 1 : 0, defer: true);
        cfg.Set("SW", "cstate", Ui.ComboValue(_cstateCombo), defer: true);
        cfg.Set("SW", "clock_duty", Ui.ComboValue(_dutyCombo), defer: true);
        cfg.Set("SW", "prochot_offset", (int)Math.Round(Ui.NumValue(_prochotOff)), defer: true);
        // TjMax 不可写时仅只读显示，不写入也不修改配置
        if (State.Support("tjmax")) cfg.Set("SW", "tjmax", (int)Math.Round(Ui.NumValue(_tjmax)), defer: true);
        cfg.Set("MULT", "ratio", (int)Math.Round(Ui.NumValue(_mult)), defer: true);
        string msg = State.ApplySwitchesFromConfig();
        if (save) { SaveConfig(); msg = (msg.Length > 0 ? msg + "；" : "") + "已保存"; }
        Ui.SetStatus(_swStatus, msg.Length > 0 ? msg : "无需修改", msg.Length > 0 && !msg.Contains("失败"));
        App.MainWin?.SetStatus(msg);
        // 应用后回读开关与 HWP 生效值回填输入框
        ReadSwitches();
        ReadHwp();
    });
}