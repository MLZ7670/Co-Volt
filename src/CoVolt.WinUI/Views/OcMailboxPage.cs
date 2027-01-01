using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Hardware;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using System.Globalization;
using FontWeights = Microsoft.UI.Text.FontWeights;

namespace CoVolt.WinUI.Views;

/// <summary>OC Mailbox 高级功能页：
/// AVX 偏移/保护带、TVB 开关、GT/Unslice/Ring 倍频、VccIN、TVB 温度表、P/E 分核调校、内存 SPD/XMP。</summary>
public sealed class OcMailboxPage : PageBase
{
    private const uint VoltOffsetMask = 0x7FFu << 21;
    private const uint VoltTargetMask = 0xFFFu << 8;
    private const uint VoltModeMask = 1u << 20;

    private readonly TextBlock _status = Ui.Muted("");
    private readonly TextBlock _notOcmb = Ui.Muted("本页高级功能需要 OC Mailbox。当前通道不支持时全部只读。");
    private FrameworkElement _memCardHost = null!;

    // AVX
    private readonly ComboNum _avx2 = Combo(0, 31, 0, unit: "×"), _avx512 = Combo(0, 31, 0, unit: "×"), _tmul = Combo(0, 31, 0, unit: "×");
    private readonly ComboNum _scale2 = Combo(0, 2, 1.0, 0.008, 3), _scale512 = Combo(0, 2, 1.0, 0.008, 3); // 保护带为缩放系数，不显示单位

    // TVB flags
    private readonly ToggleSwitch _r2cOff = new() { Header = Loc.Tr("禁用 Ring-to-Core Offset") };
    private readonly ToggleSwitch _tvb = new() { Header = Loc.Tr("启用 Thermal Velocity Boost"), IsOn = true };
    private readonly ToggleSwitch _etvbOff = new() { Header = Loc.Tr("禁用 eTVB") };

    // GT ratios
    private readonly NumericBox _gtRatio = Num(0, 85, 0, unit: "×"), _gtUnsliceRatio = Num(0, 85, 0, unit: "×"), _ringRatio = Num(0, 85, 0, unit: "×");
    private readonly TextBlock _ratioCaps = Ui.Muted("支持状态：--", 12);

    // VccIN
    private readonly NumericBox _vccin = Num(500, 2000, 1000, unit: "mV");

    // TVB table
    private readonly List<FrameworkElement[]> _tvbRows = new();
    private readonly StackPanel _tvbPanel = Ui.V(4);
    private readonly StackPanel _tvbTableBody = Ui.V(6);
    private Button? _tvbToggle;
    private FrameworkElement? _tvbTableCard;
    private TextBlock? _tvbTableTitle, _tvbRowHeader0, _pageNote;
    private StackPanel? _pTvbSection;
    private FrameworkElement? _pParkingRow;
    private bool _xtu10TvbWritable = true;   // XTU10 IPF：Settable=false 时隐藏 TVB 表与分核 TVB 输入
    private uint?[] _tvbActiveWords = Array.Empty<uint?>();   // 包级活跃核数 TVB：XTU7 整字 / XTU10 两组合成同形字
    private uint?[] _pCoreTvbWords = Array.Empty<uint?>();    // 单核 TVB：XTU7 p1=0,p2=核索引整字 / XTU10 按 Tile 两组合成同形字
    private int[] _pCoreTiles = Array.Empty<int>();           // XTU10：P 核索引 -> CCP/Tile
    private bool _tvbTableExpanded;

    // Per-core P
    private readonly Dictionary<int, int> _pActive = new(), _pFused = new();
    private readonly Dictionary<int, int> _pVoltActive = new(), _pOvrActive = new(), _pModeActive = new();
    private readonly Dictionary<int, int> _pProposed = new(), _eProposed = new();
    private readonly Dictionary<int, int> _pVoltProposed = new(), _pOvrProposed = new(), _pModeProposed = new();
    private readonly Dictionary<int, int> _eActive = new(), _eVoltActive = new(), _eOvrActive = new(), _eModeActive = new();
    private readonly Dictionary<int, int> _eVoltProposed = new(), _eOvrProposed = new(), _eModeProposed = new();
    private readonly Dictionary<int, int> _eProps = new();
    private readonly List<int> _pCpus = new(), _eCpus = new();
    private readonly Dictionary<int, uint> _pParkingStatus = new(), _pCoreHgs = new();
    private bool _parkingSupported;
    private readonly ComboBox _pParking = new() { Width = 130 };
    private readonly List<Button> _pButtons = new(), _eButtons = new();
    private readonly StackPanel _pWrap = new() { Orientation = Orientation.Vertical, Spacing = 6 },
                                _eWrap = new() { Orientation = Orientation.Vertical, Spacing = 6 };
    private readonly TextBlock _pTitle = Ui.T("性能核 0", 13, "TextPrimaryBrush", semi: true);
    private readonly TextBlock _eTitle = Ui.T("能效核 0", 13, "TextPrimaryBrush", semi: true);
    private readonly NumericBox _pRatio = Num(8, 85, 48, unit: "×"), _pOvr = Num(0, 2000, 0, unit: "mV"), _pOffset = Num(-1000, 999, 0, unit: "mV");
    private readonly NumericBox _eRatio = Num(8, 85, 48, unit: "×"), _eOvr = Num(0, 2000, 0, unit: "mV"), _eOffset = Num(-1000, 999, 0, unit: "mV");
    private readonly ComboBox _pMode = ModeCombo(), _eMode = ModeCombo();
    // 界面列顺序对齐 XTU：[温度1, 倍频偏移1(负), 温度2, 倍频偏移2(负)]
    // XTU7（iocbios2）：0x24 整字 byte0=偏移1幅值、byte1=温度1、byte2=温度2、byte3=偏移2幅值
    // XTU10（IPF/U200）：每组 32 位字仅低 16 位有效，byte0=温度、byte1=偏移幅值，第 2 组换 p1
    private readonly ComboNum _pTemp = Combo(0, 100, 0, unit: "°C"), _pTRatio = Combo(-20, 0, 0, unit: "×"), _pTemp2 = Combo(0, 100, 0, unit: "°C"), _pTRatio2 = Combo(-20, 0, 0, unit: "×");
    private readonly List<List<int>> _clusters = new();

    // 分核倍频配色：
    // P 核跟随当前主题色（常态=主题色、选中=加深、改动=提亮 / 更亮+黑字，文字颜色按亮度自动取黑/白）；
    // E 核按簇分色，固定准备 4 种簇颜色（橄榄绿 / 青绿 / 紫 / 棕），选中加深；
    // 改动高亮与 P 核同一策略：由本簇底色提亮（改动 42%，改动+选中 68%），无描边。
    private static readonly uint[] EClusterBase = { 0x708541, 0x4F7A6B, 0x6B5B8A, 0x8A6B4F };
    private static readonly uint[] EClusterSel = { 0x515A3D, 0x38584D, 0x4E4066, 0x654E3A };
    private const int FavoredCoreCount = 2; // 与 Python 版一致：标记 Fused Ratio 最高的前 2 个优选 P 核（★）
    private int _selP, _selE;
    private bool _busy;
    private bool _tvbBuilt;
    private bool _tvbBuildQueued;
    private bool _memoryRealized;
    private bool _realizingDeferred;
    private int _deferredDone;
    private readonly ScrollViewer _scroll;
    private readonly List<DeferredCard> _deferred = new();
    private bool _realizeQueued;

    // Memory
    private readonly ComboBox _memSlot = new() { Width = 90 }, _memProfile = new() { Width = 90 };
    private readonly TextBlock _spdInfo = Ui.Muted("SPD: --", 12);
    private readonly TextBox _xmpHex = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontSize = 12, MinHeight = 80, PlaceholderText = Loc.Tr("XMP profile 64 字节（十六进制，空格分隔）"),
    };

    public OcMailboxPage() : this(App.State!) { }

    public OcMailboxPage(AppState state) : base(state)
    {
        _pCpus.AddRange(State.PCoreCpus());
        if (_pCpus.Count == 0) _pCpus.AddRange(Enumerable.Range(0, Math.Max(1, State.Sampler?.PCount ?? 8)));
        _eCpus.AddRange(State.ECoreCpus());
        _clusters = SplitClusters(_eCpus);
        _pParking.Items.Add(Loc.Pick("UnParked", "UnParked"));
        _pParking.Items.Add(Loc.Pick("Parked", "Parked"));
        _pParking.SelectedIndex = 0;

        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("OC Mailbox 高级功能"));
        _notOcmb.Visibility = Visibility.Collapsed;
        root.Children.Add(_notOcmb);
        root.Children.Add(_status);

        // AVX
        var avxCard = ActionCard("AVX 倍频偏移 / 电压保护带放缩系数", out var avxBody);
        avxBody.Children.Add(DetailRow("AVX2 偏移", _avx2));
        avxBody.Children.Add(DetailRow("AVX-512 偏移", _avx512));
        avxBody.Children.Add(DetailRow("TMUL/AMX 偏移", _tmul));
        avxBody.Children.Add(DetailRow("AVX2 保护带", _scale2));
        avxBody.Children.Add(DetailRow("AVX-512 保护带", _scale512));
        avxBody.Children.Add(Ui.Muted("保护带 1.000x 为默认；步进约 0.008x，2.000x 为上限", 11.5));
        avxBody.Children.Add(Ui.Muted(Loc.Pick(
            "AVX倍频偏移：一检测到AVX负载，自动把倍频往下压多少。0.0x 就是不降频。比如填 2x，跑 AVX2 时所有 P 核频率上限减 0.2GHz，用来换稳定、防过热。",
            "AVX ratio offset: how much the ratio is automatically reduced when an AVX workload is detected. 0.0x means no downclock; for example 2x lowers all P-core frequency limits by 0.2 GHz during AVX2 for stability and thermal control."), 11.5));
        avxBody.Children.Add(Ui.Muted(Loc.Pick(
            "AVX电压保护带缩放系数：CPU 跑 AVX时会自动多加一点 “保险电压”，这个系数就是缩放这份额外电压的。建议默认。调小可以降低AVX负载电压和温度，但更容易在高负载下不稳。",
            "AVX voltage guardband scaling: the CPU adds a small safety voltage margin when running AVX workloads; this factor scales that extra voltage. Keeping the default is recommended. Lowering it reduces AVX voltage and temperature, but may cause instability under heavy load."), 11.5));
        ActionFooter(avxBody, "读取", async () => await RefreshAvx(), "应用", () => ApplyAvx(false), () => ApplyAvx(true));
        root.Children.Add(avxCard);

        // TVB flags
        var tvbCard = ActionCard("TVB / eTVB / RSR 开关", out var tvbBody);
        tvbBody.Children.Add(Ui.ToggleRow(_r2cOff, 160)); tvbBody.Children.Add(Ui.ToggleRow(_tvb, 160)); tvbBody.Children.Add(Ui.ToggleRow(_etvbOff, 160));
        ActionFooter(tvbBody, "读取", async () => await RefreshTvbFlags(), "应用", () => ApplyTvbFlags(false), () => ApplyTvbFlags(true));
        root.Children.Add(tvbCard);

        // GT ratios
        var ratioCard = ActionCard("GT / GT Unslice / Ring 最大倍频", out var ratioBody);
        ratioBody.Children.Add(DetailRow("GT (iGPU) 最大倍频", _gtRatio));
        ratioBody.Children.Add(DetailRow("GT Unslice 最大倍频", _gtUnsliceRatio));
        ratioBody.Children.Add(DetailRow("Ring / Uncore 最大倍频", _ringRatio));
        ratioBody.Children.Add(_ratioCaps);
        ActionFooter(ratioBody, "读取", async () => await RefreshRatios(), "应用", () => ApplyRatios(false), () => ApplyRatios(true));
        root.Children.Add(ratioCard);

        // VccIN（以下卡片在首屏之外，滚动到附近时才实例化控件模板，避免进入页面时一次性布局 50+ 个数字输入框卡 0.4 秒）
        root.Children.Add(DeferCard(BuildVccCard(), 150));

        // TVB table：卡片本身很轻（默认只显示标题栏，表格行和输入框在展开后才构建），因此不延迟创建，保证标题可见、可手动展开。
        _tvbTableCard = BuildTvbTableCard();
        root.Children.Add(_tvbTableCard);

        // Per-core P/E
        root.Children.Add(DeferCard(BuildPCoreCard(), 480));
        root.Children.Add(DeferCard(BuildECoreCard(), 320));

        // Memory：SPD / XMP 的 IOCTL 仅 iocbios2 通道提供，其它通道整卡隐藏
        _memCardHost = DeferCard(BuildMemoryCard(), 300, RealizeMemoryCard);
        root.Children.Add(_memCardHost);

        _pageNote = Ui.Muted("", 11.5);
        root.Children.Add(_pageNote);

        _scroll = Ui.ScrollPage(root);
        Content = _scroll;
        _scroll.ViewChanged += (_, _) => RealizeDeferred();
        _scroll.SizeChanged += (_, _) => RealizeDeferred();
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RealizeDeferred);

        _pRatio.ValueChanged += (_, _) => MarkPSel();
        _pOvr.ValueChanged += (_, _) => { if (!_busy && NumVal(_pOvr) != 0) _pMode.SelectedIndex = 1; MarkPSel(); };
        _pOffset.ValueChanged += (_, _) => MarkPSel();
        _pMode.SelectionChanged += (_, _) => MarkPSel();
        _eRatio.ValueChanged += (_, _) => { if (!_busy) OnERatioChanged(); };
        _eOvr.ValueChanged += (_, _) => { if (!_busy && NumVal(_eOvr) != 0) _eMode.SelectedIndex = 1; OnEVoltageChanged(); };
        _eOffset.ValueChanged += (_, _) => { if (!_busy) OnEVoltageChanged(); };
        _eMode.SelectionChanged += (_, _) => { if (!_busy) OnEVoltageChanged(); };
        // 输入过程中即时刷新顶部核按钮数值与“待生效”高亮（只读草稿值，不提交、不改写文本框）
        _pRatio.TextEdited += (_, _) => OnPRatioDraft();
        _pOvr.TextEdited += (_, _) => OnPVoltageDraft();
        _pOffset.TextEdited += (_, _) => OnPVoltageDraft();
        _eRatio.TextEdited += (_, _) => OnERatioDraft();
        _eOvr.TextEdited += (_, _) => OnEVoltageDraft();
        _eOffset.TextEdited += (_, _) => OnEVoltageDraft();
        // TVB 显隐只由硬件回读结果决定：点击“应用”并回读 0x18 后才刷新，勾选/取消勾选本身不立即隐藏
        _backendForRefresh = State.Backend;
        ApplyTvbLayout();
    }

    private sealed class DeferredCard
    {
        public FrameworkElement Host = null!;
        public Action Realize = null!;
        public bool Done;
    }

    private FrameworkElement DeferCard(FrameworkElement card, double estimatedHeight, Action? onRealized = null)
    {
        var host = new Grid { MinHeight = estimatedHeight };
        card.Visibility = Visibility.Collapsed;
        host.Children.Add(card);
        var d = new DeferredCard { Host = host };
        d.Realize = () =>
        {
            if (d.Done) return;
            d.Done = true;
            _deferredDone++;
            host.MinHeight = 0;
            card.Visibility = Visibility.Visible;
            try { onRealized?.Invoke(); } catch (Exception ex) { AppLog.Write("deferred card error: " + ex.Message); }
        };
        _deferred.Add(d);
        return host;
    }

    private void RealizeDeferred()
    {
        if (_realizingDeferred || _deferred.Count == 0 || !_scroll.IsLoaded) return;
        _realizingDeferred = true;
        bool realizedAny = false;
        try
        {
            double vh = _scroll.ViewportHeight;
            if (vh <= 0) return;
            foreach (var d in _deferred)
            {
                if (d.Done || d.Host.Visibility != Visibility.Visible) continue;
                var pt = d.Host.TransformToVisual(_scroll).TransformPoint(new Point(0, 0));
                if (pt.Y < vh + 140 && pt.Y + Math.Max(1, d.Host.ActualHeight) > -120)
                {
                    // 每帧最多实例化一张卡片，让出 UI 线程做布局与渲染，避免快速滚动时多张重型卡片同帧卡顿。
                    d.Realize();
                    realizedAny = true;
                    break;
                }
            }
        }
        catch { }
        finally { _realizingDeferred = false; }
        if (realizedAny && !_realizeQueued)
        {
            _realizeQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _realizeQueued = false;
                RealizeDeferred();
            });
        }
    }

    /// <summary>离屏自检用：强制实例化所有延迟卡片并返回数量，用于验证滚动延迟加载不会丢控件。</summary>
    public string SelfTestRealizeAll()
    {
        foreach (var d in _deferred) if (!d.Done) d.Realize();
        return $"realized={_deferredDone}/{_deferred.Count} tvbExpanded={_tvbTableExpanded} tvbRows={_tvbRows.Count} tvbBuilt={_tvbBuilt} pBtns={_pButtons.Count} eBtns={_eButtons.Count} pCpus={_pCpus.Count} eCpus={_eCpus.Count} clusters={_clusters.Count} memory={_memoryRealized}";
    }

    /// <summary>离屏自检用：等待分块构建结束后读取最终状态。</summary>
    public string SelfTestStats() =>
        $"realized={_deferredDone}/{_deferred.Count} tvbExpanded={_tvbTableExpanded} tvbRows={_tvbRows.Count} tvbBuilt={_tvbBuilt} pBtns={_pButtons.Count} eBtns={_eButtons.Count} pCpus={_pCpus.Count} eCpus={_eCpus.Count} clusters={_clusters.Count} memory={_memoryRealized}";

    /// <summary>离屏自检用：模拟点击“展开”，验证 TVB 表按物理 P 核数动态生成行（8P16E → 8 行），并返回簇数量。</summary>
    public string SelfTestTvbExpand()
    {
        if (!_tvbTableExpanded) ToggleTvbTable();
        BuildTvbRows();
        return $"tvbExpanded={_tvbTableExpanded} tvbRows={_tvbRows.Count} tvbRowCount={TvbRowCount()} tvbBuilt={_tvbBuilt} pCpus={_pCpus.Count} eCpus={_eCpus.Count} clusters={_clusters.Count} clusterColors={EClusterBase.Length}";
    }

    /// <summary>离屏自检用：返回 TVB 卡片标题栏在滚动内容中的 Y 偏移，用于把展开后的 TVB 表滚到视口内截图。</summary>
    public double SelfTestTvbOffset()
    {
        try { return _tvbToggle?.TransformToVisual(_scroll).TransformPoint(new Point(0, 0)).Y ?? -1; }
        catch { return -1; }
    }

    /// <summary>
    /// 离屏自检用：模拟 8P16E（8 个物理 P 核 + 16 个 E 核）拓扑下的动态渲染数量，
    /// 与页面实际建行/建按钮逻辑共用 SplitClusters 与 TvbRowCount 同一套公式：
    /// TVB 8 行、P 核 8 个按钮、E 核 16 个按钮分成 4 簇（每簇 4 核）、4 种簇颜色各不相同。
    /// </summary>
    public static string SelfTest8P16EScenario()
    {
        var p = Enumerable.Range(0, 8).ToList();
        var e = Enumerable.Range(8, 16).ToList();
        var clusters = SplitClusters(e);
        bool fourDistinct = clusters.Count == 4 &&
            Enumerable.Range(0, 4).Select(i => EClusterBase[i % EClusterBase.Length]).Distinct().Count() == 4;
        int tvbRows = Math.Max(1, Math.Min(32, p.Count));
        return $"sim=8P16E tvbRows={tvbRows} pBtns={p.Count} eBtns={e.Count} clusters={clusters.Count} clusterSizes=[{string.Join(",", clusters.Select(c => c.Count))}] fourDistinctColors={fourDistinct}";
    }

    /// <summary>离屏自检用：验证分核倍频按簇配色及“拟议 != 生效”高亮（含 E 核整簇联动），测试后恢复原状态。</summary>
    public string SelfTestCoreColors()
    {
        if (_pButtons.Count == 0 && _eButtons.Count == 0) return "coreColors=n/a";
        static string Hex(Brush? b) => b is SolidColorBrush s ? $"#{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : "null";
        string Fmt(Button b) => $"bg={Hex(b.Background)},bd={Hex(b.BorderBrush)},bw={b.BorderThickness.Left:0}";
        var parts = new List<string> { $"pCpus=[{string.Join(",", _pCpus)}] eCpus=[{string.Join(",", _eCpus)}]" };
        if (_tvbRows.Count > 0) parts.Add($"tvbSum={_tvbRows.Sum(r => r.Sum(x => NumVal(x)))}");
        if (_pButtons.Count > 0)
        {
            PaintPButtons();
            parts.Add($"p0={Fmt(_pButtons[0])}");
            if (_pButtons.Count > 4) parts.Add($"p4={Fmt(_pButtons[4])}");
            parts.Add("pTexts=[" + string.Join("|", _pButtons.Select(CoreButtonTitle)) + "]");
            int idx = _selP;
            bool had = _pProposed.TryGetValue(idx, out int old);
            int baseVal = had && old > 0 ? old : Math.Max(8, _pActive.GetValueOrDefault(idx, 8));
            _pProposed[idx] = baseVal + 1;
            PaintPButtons();
            parts.Add($"p{idx}Mod={Fmt(_pButtons[idx])}");
            if (had) _pProposed[idx] = old; else _pProposed.Remove(idx);
            PaintPButtons();
        }
        if (_eButtons.Count > 0)
        {
            PaintEButtons();
            parts.Add($"e0={Fmt(_eButtons[0])}");
            if (_eButtons.Count > 4) parts.Add($"e4={Fmt(_eButtons[4])}");
            int idx = 0;
            bool had = _eProposed.TryGetValue(idx, out int old);
            int baseVal = had && old > 0 ? old : Math.Max(8, _eActive.GetValueOrDefault(idx, 8));
            _eProposed[idx] = baseVal + 1;
            PaintEButtons();
            parts.Add($"e0Mod={Fmt(_eButtons[0])}");
            if (_eButtons.Count > 1) parts.Add($"e1SameClusterMod={Fmt(_eButtons[1])}");
            if (_eButtons.Count > 4) parts.Add($"e4OtherCluster={Fmt(_eButtons[4])}");
            if (had) _eProposed[idx] = old; else _eProposed.Remove(idx);
            PaintEButtons();
        }
        return string.Join(" ", parts);
    }

    private void RealizeMemoryCard()
    {
        // SPD / XMP 默认不读取：只标记卡片已进入可交互状态，保持“SPD: --”，
        // 用户点击左下角“读取 SPD”后才访问 0x89FFE4C0。
        _memoryRealized = true;
    }

    private FrameworkElement BuildVccCard()
    {
        var vccCard = ActionCard("VccIN 电压覆写", out var vccBody);
        vccBody.Children.Add(DetailRow("VccIN", _vccin));
        vccBody.Children.Add(Ui.Muted("500..2000 mV；部分新平台不支持。", 11.5));
        ActionFooter(vccBody, "读取", async () => await RefreshVccin(), "应用", () => ApplyVccin(false), () => ApplyVccin(true));
        return vccCard;
    }

    private FrameworkElement BuildTvbTableCard()
    {
        // 默认折叠：只显示标题栏与“展开”按钮；不展开就不创建表格行，更不读取 0x24。
        var body = Ui.V(6);
        var titleRow = new Grid { ColumnSpacing = 10 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tvbTableTitle = Ui.T("", 14, "TextPrimaryBrush", wrap: true, semi: true);
        var title = _tvbTableTitle;
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        titleRow.Children.Add(title);
        _tvbToggle = Ui.SubtleBtn("展开", (_, _) => ToggleTvbTable());
        _tvbToggle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_tvbToggle, 1);
        titleRow.Children.Add(_tvbToggle);
        body.Children.Add(titleRow);

        _tvbTableBody.Visibility = Visibility.Collapsed;
        _tvbTableBody.Children.Add(Ui.Muted("TVB 表默认折叠且不读取；点击右上角“展开”后才会生成行，再点击左下角“读取TVB”加载当前值。", 11.5));
        var header = TvbRowGrid();
        string[] tvbHeaders = { "", "温度1", "倍频偏移1", "温度2", "倍频偏移2" };
        for (int c = 0; c < tvbHeaders.Length; c++)
        {
            var h = Ui.T(tvbHeaders[c], 12.5, "TextSecondaryBrush", wrap: false);
            if (c == 0) _tvbRowHeader0 = h;
            h.HorizontalAlignment = HorizontalAlignment.Center;
            h.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(h, c);
            header.Children.Add(h);
        }
        _tvbTableBody.Children.Add(header);
        _tvbTableBody.Children.Add(_tvbPanel);
        var tvbBtns = Ui.H(8);
        tvbBtns.Margin = new Thickness(0, 4, 0, 0);
        tvbBtns.Children.Add(Ui.Btn("读取TVB", (_, _) => _ = RefreshTvbTable(), false));
        tvbBtns.Children.Add(Ui.Btn("全部归零", (_, _) => ZeroTvbTable(), false));
        tvbBtns.Children.Add(Ui.Btn("应用TVB", (_, _) => ApplyTvbTable(false), true));
        tvbBtns.Children.Add(Ui.Btn("应用并保存", (_, _) => ApplyTvbTable(true), true));
        _tvbTableBody.Children.Add(tvbBtns);
        body.Children.Add(_tvbTableBody);
        return Ui.CardEl(body);
    }

    /// <summary>展开/收起 TVB 温度表：首次展开时才按当前物理 P 核数逐块构建表格行（默认折叠、默认不读取）。</summary>
    private void ToggleTvbTable()
    {
        _tvbTableExpanded = !_tvbTableExpanded;
        _tvbTableBody.Visibility = _tvbTableExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_tvbToggle is not null) _tvbToggle.Content = Loc.Tr(_tvbTableExpanded ? "收起" : "展开");
        if (_tvbTableExpanded) BuildTvbRowsChunked();
    }

    private FrameworkElement BuildPCoreCard()
    {
        var pCard = Ui.Card("性能核分核倍频", out var pBody);
        _pWrap.SizeChanged += (_, _) => PaintPButtons(); // 窗口缩放时按按钮实际宽度决定是否显示 ★
        pBody.Children.Add(_pWrap);
        BuildCoreButtonRows(_pWrap, _pButtons, _pCpus.Count, "P", SelectP);
        pBody.Children.Add(_pTitle);
        pBody.Children.Add(DetailRow("倍频", _pRatio));
        pBody.Children.Add(DetailRow("电压模式", _pMode));
        pBody.Children.Add(DetailRow("电压覆写", _pOvr));
        pBody.Children.Add(DetailRow("电压偏移", _pOffset));
        // Core Parking（XTU10 IPF CoreParkAction，排在同选核 TVB 之前）；非 IPF 或不支持时整行隐藏
        _pParkingRow = DetailRow("Core Parking", _pParking);
        _pParkingRow.Visibility = Visibility.Collapsed;
        pBody.Children.Add(_pParkingRow);
        // TVB 关闭时整段隐藏（含“应用 TVB 行”按钮），与温度倍频表同步
        _pTvbSection = Ui.V(0);
        _pTvbSection.Children.Add(Ui.T("Intel TVB 温度速度加速", 12.5, "TextSecondaryBrush"));
        _pTvbSection.Children.Add(DetailRow("温度 1", _pTemp));
        _pTvbSection.Children.Add(DetailRow("倍频偏移 1", _pTRatio));
        _pTvbSection.Children.Add(DetailRow("温度 2", _pTemp2));
        _pTvbSection.Children.Add(DetailRow("倍频偏移 2", _pTRatio2));
        WireTempSync(_pTemp, _pTemp2);
        pBody.Children.Add(_pTvbSection);
        var pBtns = Ui.H(8);
        pBtns.Children.Add(Ui.Btn("读取全部 P 核", async (_, _) => await RefreshAllP(), false));
        pBtns.Children.Add(Ui.Btn("应用选中 P 核", (_, _) => ApplySelectedP(), true));
        pBtns.Children.Add(Ui.Btn("应用并保存所有 P 核", (_, _) => ApplyAllP(), true));
        pBody.Children.Add(pBtns);
        PaintPButtons();
        SelectP(_selP);
        ApplyTvbVisibility();
        return pCard;
    }

    private FrameworkElement BuildECoreCard()
    {
        var eCard = Ui.Card("能效核分核倍频", out var eBody);
        eBody.Children.Add(_eWrap);
        BuildCoreButtonRows(_eWrap, _eButtons, _eCpus.Count, "E", SelectE);
        if (_eCpus.Count == 0) eBody.Children.Add(Ui.Muted("当前 CPU 没有 E 核。", 12));
        eBody.Children.Add(_eTitle);
        eBody.Children.Add(DetailRow("倍频", _eRatio));
        eBody.Children.Add(DetailRow("电压模式", _eMode));
        eBody.Children.Add(DetailRow("电压覆写", _eOvr));
        eBody.Children.Add(DetailRow("电压偏移", _eOffset));
        var eBtns = Ui.H(8);
        eBtns.Children.Add(Ui.Btn("读取全部 E 核", async (_, _) => await RefreshAllE(), false));
        eBtns.Children.Add(Ui.Btn("应用选中 E 核", (_, _) => ApplySelectedE(), true));
        eBtns.Children.Add(Ui.Btn("应用并保存所有 E 核", (_, _) => ApplyAllE(), true));
        eBody.Children.Add(eBtns);
        PaintEButtons();
        SelectE(_selE);
        return eCard;
    }

    private FrameworkElement BuildMemoryCard()
    {
        var memCard = ActionCard("内存 SPD / DDR5 XMP / 实时时序", out var memBody);
        var memTop = new WrapPanel { HorizontalSpacing = 10, VerticalSpacing = 8 };
        memTop.Children.Add(Ui.T("槽位", 12.5, "TextSecondaryBrush", wrap: false));
        if (_memSlot.Items.Count == 0)
            for (int i = 0; i < 8; i++) _memSlot.Items.Add(new ComboBoxItem { Content = i.ToString(), Tag = i });
        memSlot_Select(0);
        memTop.Children.Add(_memSlot);
        memTop.Children.Add(Ui.T("XMP Profile", 12.5, "TextSecondaryBrush", wrap: false));
        if (_memProfile.Items.Count == 0)
            for (int i = 0; i < 4; i++) _memProfile.Items.Add(new ComboBoxItem { Content = (i + 1).ToString(), Tag = i });
        _memProfile.SelectedIndex = 0;
        memTop.Children.Add(_memProfile);
        memBody.Children.Add(memTop);
        memBody.Children.Add(_spdInfo);
        memBody.Children.Add(Ui.Muted("XMP profile 64 字节（十六进制，空格分隔；写入时会重算 CRC16）", 11.5));
        memBody.Children.Add(_xmpHex);
        memBody.Children.Add(Ui.T("警告：XMP 写入是 SPD NVRAM 持久化修改，错误时序可能导致无法开机/需清 CMOS。", 12, "BadBrush"));
        ActionFooter(memBody, "读取 SPD", async () => await RefreshMemory(), "写入 XMP（危险）", ApplyXmp);
        return memCard;
    }

    private static NumericBox Num(double min, double max, double value, double step = 1, int decimals = 0, string unit = "")
    {
        // 与全站一致：NumericBox（标准 TextBox 占满控件 + 右侧 22 DIP 窄微调条），固定小数位由 digits 参数控制，
        // 3 位保护带（1.000x）完整显示为 1.000。
        return Ui.Num(value, min, max, step, decimals, 98, unit);
    }

    private static ComboBox ModeCombo()
    {
        // 与 NumericBox / ComboNum 同宽 118，下拉弹层宽度随之对齐
        var cb = new ComboBox { Width = 118, MinWidth = 118 };
        cb.Items.Add(Loc.Pick("自适应", "Adaptive"));
        cb.Items.Add(Loc.Pick("覆写", "Override"));
        cb.SelectedIndex = 0;
        return cb;
    }

    /// <summary>
    /// 原生 ComboBox 纯下拉模式：仅设 MaxDropDownHeight 约 7 项，不干预 Popup / Offset / 动画，
    /// 保留 WinUI 3 原生 SplitOpenThemeAnimation（展开时选中项直接替换显示框位置）；
    /// 选项文本只存纯数字，单位通过模板注入独立右侧淡灰标签（与 NumericBox 一致）。
    /// </summary>
    private sealed class ComboNum : ComboBox
    {
        private readonly double _min, _max, _step;
        private readonly int _dec;
        private readonly string _unit;
        private double _value;
        private bool _syncing;

        /// <summary>仅在用户手动选择时触发（程序设置 Value 不触发），用于温度1/温度2 同步。</summary>
        public event Action<double>? UserValueChanged;

        public ComboNum(double min, double max, double value, double step = 1, int decimals = 0, string unit = "")
        {
            _min = min; _max = max; _step = step > 0 ? step : 1; _dec = decimals; _unit = unit;
            Width = 118; MinWidth = 118; // 与 Ui.Num(..., 98) → NumericBox 实际宽 118 一致
            FontFamily = Ui.AppFont;
            FontWeight = FontWeights.SemiBold;
            FontSize = 14;
            IsEditable = false;
            MaxDropDownHeight = 280; // 约 7 项
            VerticalAlignment = VerticalAlignment.Center;
            for (double v = _min; v <= _max + 1e-6; v += _step)
                Items.Add(Format(Math.Round(v, _dec))); // 只存纯数字，单位独立显示
            _value = ClampValue(value);
            _syncing = true;
            try { SelectedItem = Format(_value); }
            finally { _syncing = false; }
            SelectionChanged += (_, _) =>
            {
                if (_syncing) return;
                if (SelectedItem is string s && TryParse(s, out double v))
                {
                    double old = _value;
                    _value = ClampValue(v);
                    if (Math.Abs(_value - old) > 1e-9) UserValueChanged?.Invoke(_value);
                }
            };
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (string.IsNullOrEmpty(_unit)) return;
            try
            {
                if (VisualTreeHelper.GetChildrenCount(this) > 0 &&
                    VisualTreeHelper.GetChild(this, 0) is Grid root)
                {
                    foreach (var child in root.Children)
                        if (child is TextBlock tb && (string)tb.Tag == "ComboNumUnit") return;
                    var unitLabel = new TextBlock
                    {
                        Tag = "ComboNumUnit",
                        Text = _unit,
                        FontFamily = Ui.AppFont,
                        FontSize = 12,
                        Foreground = Ui.B("TextTertiaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 38, 0),
                        IsHitTestVisible = false,
                    };
                    // LayoutRoot 的 Row0 是 Header、Row1 是内容、Row2 是 Description；
                    // 必须与 ContentPresenter 同在 Row1/Column0，否则单位会跑到控件上方。
                    Grid.SetRow(unitLabel, 1);
                    Grid.SetColumn(unitLabel, 0);
                    root.Children.Add(unitLabel);
                }
            }
            catch { }
        }

        public double Value
        {
            get { return _value; }
            set
            {
                _syncing = true;
                try
                {
                    _value = ClampValue(value);
                    string txt = Format(_value);
                    SelectedItem = Items.Contains(txt) ? txt : null;
                }
                finally { _syncing = false; }
            }
        }

        private string Format(double v) => v.ToString("F" + _dec, CultureInfo.InvariantCulture);
        private double ClampValue(double v)
        {
            v = Math.Clamp(v, _min, _max);
            v = _min + Math.Round((v - _min) / _step) * _step;
            return Math.Clamp(Math.Round(v, _dec), _min, _max);
        }
        private bool TryParse(string? s, out double v)
        {
            s = (s ?? "").Trim();
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v);
        }
    }

    private static ComboNum Combo(double min, double max, double value, double step = 1, int decimals = 0, string unit = "")
        => new(min, max, value, step, decimals, unit);

    /// <summary>
    /// 与 XTU 录屏一致：约束 温度1 ≤ 温度2，谁被手动改动就以谁为准把另一个拉齐。
    /// 改温度1 后若 温度1 > 温度2 → 温度2 同步为 温度1；改温度2 后若 温度2 < 温度1 → 温度1 同步为 温度2。
    /// 仅用户手动操作触发，硬件读取回填不强制改写。
    /// </summary>
    private static void WireTempSync(ComboNum t1, ComboNum t2)
    {
        t1.UserValueChanged += _ =>
        {
            double v1 = NumVal(t1), v2 = NumVal(t2);
            if (v1 > v2) t2.Value = v1;
        };
        t2.UserValueChanged += _ =>
        {
            double v1 = NumVal(t1), v2 = NumVal(t2);
            if (v2 < v1) t1.Value = v2;
        };
    }

    private static double NumVal(FrameworkElement n) => n switch
    {
        ComboNum c => c.Value,
        NumericBox b => double.IsNaN(b.Value) ? 0 : b.Value,
        _ => 0,
    };

    private static void NumSet(FrameworkElement n, double v)
    {
        if (n is ComboNum c) c.Value = v;
        else if (n is NumericBox b) b.Value = Math.Clamp(v, b.Minimum, b.Maximum);
    }

    private static FrameworkElement DetailRow(string label, FrameworkElement control)
    {
        var g = new Grid { ColumnSpacing = 12, MinHeight = 34 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var t = Ui.T(label, 12.5, "TextSecondaryBrush", wrap: false);
        t.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(t, 0); g.Children.Add(t);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1); g.Children.Add(control);
        return g;
    }

    /// <summary>按 TVB 总开关、XTU10 Settable 能力与 Core Parking 支持情况刷新相关输入区显隐。</summary>
    private void ApplyTvbVisibility()
    {
        bool on = _tvb.IsOn == true && (!IsXtu10Tvb || _xtu10TvbWritable);
        Visibility v = on ? Visibility.Visible : Visibility.Collapsed;
        if (_pTvbSection is not null) _pTvbSection.Visibility = v;
        if (_tvbTableCard is not null) _tvbTableCard.Visibility = v;
        if (_pParkingRow is not null)
            _pParkingRow.Visibility = IsXtu10Tvb && _parkingSupported ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>按当前通道刷新 TVB 表标题/表头/行标签与页尾说明（XTU7=iocbios2 整字；XTU10=IPF 分组 + Tile 寻址）。</summary>
    private void ApplyTvbLayout()
    {
        bool x10 = IsXtu10Tvb;
        if (_tvbTableTitle is not null)
            _tvbTableTitle.Text = Loc.Tr("TVB 活跃核数温度倍频表");
        if (_tvbRowHeader0 is not null)
            _tvbRowHeader0.Text = Loc.Tr("活跃核");
        for (int i = 0; i < _tvbRows.Count && i < _tvbPanel.Children.Count; i++)
        {
            if (_tvbPanel.Children[i] is Grid g && g.Children.Count > 0 && g.Children[0] is TextBlock lab)
                lab.Text = Loc.Pick($"{i + 1} 活跃核", $"{i + 1} active cores");
        }
        if (_pageNote is not null)
            _pageNote.Text = Loc.Pick(
                "这些功能通过 OC Mailbox 访问，与原厂调校程序共用同一套硬件设置。\n" +
                "TVB 开关：显示“启用”即表示 TVB 已开启。\n" +
                (x10 ? "Core Parking 与 TVB 独立；停泊为运行时状态，重启是否保留取决于系统策略。\n" : "") +
                "温度 0..100℃，倍频偏移 0..-20×；0=禁用，>100℃ 按禁用处理。修改后请做稳定性测试。",
                "These features use OC Mailbox and share the same hardware settings as the vendor tuning utility.\n" +
                "TVB switch: shown as enabled means TVB is active.\n" +
                (x10 ? "Core Parking is independent of TVB; parking is a runtime state and may not persist after reboot.\n" : "") +
                "Temperature 0..100 °C, ratio offset 0..-20x; 0 = disabled, >100 °C is treated as disabled. Run stability tests after changes.");
    }

    private static string FormatMv(int mv) => mv > 0 ? $"+{mv} mV" : $"{mv} mV";

    private static string DisplayVolt(Dictionary<int, int> proposed, Dictionary<int, int> active, int i)
    {
        if (proposed.TryGetValue(i, out int p)) return FormatMv(p);
        if (active.TryGetValue(i, out int a)) return FormatMv(a);
        return "-- mV";
    }

    private static void SetPending(NumericBox box, int input, int active) => box.Pending = input != active;

    /// <summary>按当前选中核刷新 P/E 输入框待生效高亮；全程只读 DraftValue/CommittedValue，绝不触发提交。</summary>
    private void RefreshPendingHighlights()
    {
        if (_pCpus.Count > 0)
        {
            int i = _selP;
            SetPending(_pRatio, (int)(_pRatio.DraftValue ?? _pRatio.CommittedValue), _pActive.GetValueOrDefault(i));
            SetPending(_pOvr, (int)(_pOvr.DraftValue ?? _pOvr.CommittedValue), _pOvrActive.GetValueOrDefault(i));
            SetPending(_pOffset, (int)(_pOffset.DraftValue ?? _pOffset.CommittedValue), _pVoltActive.GetValueOrDefault(i));
        }
        if (_eCpus.Count > 0)
        {
            int i = _selE;
            SetPending(_eRatio, (int)(_eRatio.DraftValue ?? _eRatio.CommittedValue), _eActive.GetValueOrDefault(i));
            SetPending(_eOvr, (int)(_eOvr.DraftValue ?? _eOvr.CommittedValue), _eOvrActive.GetValueOrDefault(i));
            SetPending(_eOffset, (int)(_eOffset.DraftValue ?? _eOffset.CommittedValue), _eVoltActive.GetValueOrDefault(i));
        }
    }

    private const int CorePerRow = 8;
    private const double CoreButtonSpacing = 6;
    private const double CoreStarMinWidth = 80; // 按钮实在装不下时才去掉 ★

    /// <summary>每行最多 8 个，8 列 Star 等宽动态铺满卡片，随窗口缩放自动适配。</summary>
    private static void BuildCoreButtonRows(StackPanel host, List<Button> buttons, int count, string prefix,
        Action<int> onSelect)
    {
        for (int start = 0; start < count; start += CorePerRow)
        {
            int n = Math.Min(CorePerRow, count - start);
            var row = new Grid { ColumnSpacing = CoreButtonSpacing };
            // 始终 8 列等宽：末行不足时按钮宽度也与满行一致。
            for (int c = 0; c < CorePerRow; c++)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < n; c++)
            {
                int idx = start + c;
                var b = new Button
                {
                    Padding = new Thickness(6, 6, 6, 6),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = $"{prefix}{idx} --x",
                };
                b.Click += (_, _) => onSelect(idx);
                buttons.Add(b);
                Grid.SetColumn(b, c);
                row.Children.Add(b);
            }
            host.Children.Add(row);
        }
    }

    private static Border ActionCard(string title, out StackPanel body)
        => Ui.Card(title, out body);

    /// <summary>操作按钮放卡片左下角：读取为标准白色按钮，应用与应用并保存跟随主题色（AccentButtonStyle）。</summary>
    private static void ActionFooter(StackPanel body, string readText, Action onRead, string applyText, Action onApply,
        Action? onApplySave = null)
    {
        var row = Ui.H(8);
        row.Margin = new Thickness(0, 4, 0, 0);
        row.Children.Add(Ui.Btn(readText, (_, _) => onRead(), false));
        row.Children.Add(Ui.Btn(applyText, (_, _) => onApply(), true));
        if (onApplySave is not null)
            row.Children.Add(Ui.Btn("应用并保存", (_, _) => onApplySave(), true));
        body.Children.Add(row);
    }

    private static List<List<int>> SplitClusters(List<int> eCpus)
    {
        var list = new List<List<int>>();
        for (int i = 0; i < eCpus.Count; i += 4)
            list.Add(eCpus.GetRange(i, Math.Min(4, eCpus.Count - i)));
        return list;
    }

    private MsrBackendBase? B => State.Backend;
    private bool IsOcmb => B is not null && B.IsOcmb;
    /// <summary>XTU10 每 CCP/Tile TVB 布局对应 U200 的 IPF 通道；XTU7 四字节整字对应 iocbios2 通道。</summary>
    private bool IsXtu10Tvb => B?.Kind == ChannelKind.Ipf;

    private void SetStatus(string text, bool ok = true)
    {
        Ui.SetStatus(_status, Loc.Tr(text), ok);
    }

    private const string OcmbSection = "OCMB";

    /// <summary>与 PowerPage/VoltagePage 一致：写配置节 + 开启自动应用 + 立即落盘。</summary>
    private void SaveOcmbConfig(Action<CoVolt.Core.Config.IniFile> write)
    {
        var cfg = State.Config;
        write(cfg);
        State.EnableAutoApply();
        cfg.Save();
    }

    private (bool Ok, uint Word, byte Cc) Mb(byte cmd, byte p1 = 0, byte p2 = 0, uint data = 0)
    {
        if (B is null) return (false, 0, 0xFF);
        var r = MsrAccess.OcMailbox(B, cmd, p1, p2, data);
        return (r.Ok, r.OutData, r.Status);
    }

    private (bool Ok, uint Word, byte Cc) MbCore(int cpu, byte cmd, byte p1 = 0, byte p2 = 0, uint data = 0)
    {
        if (B is null) return (false, 0, 0xFF);
        var r = MsrAccess.OcMailboxOnCore(B, cpu, cmd, p1, p2, data);
        return (r.Ok, r.OutData, r.Status);
    }

    private (bool Ok, string Error) Rmw(byte rd, byte wr, byte p1, byte p2, int offset, int length, int value)
    {
        var (ok, old, cc) = Mb(rd, p1, p2, 0);
        if (!ok || cc != 0) return (false, "读取失败");
        uint mask = length >= 32 ? 0xFFFFFFFFu : (((1u << length) - 1u) << offset);
        uint w = (old & ~mask) | (((uint)value << offset) & mask);
        var wrRes = Mb(wr, p1, p2, w);
        if (!wrRes.Ok || wrRes.Cc != 0) return (false, "写入失败");
        // 与 Python 版 _rmw 一致：写入后回读校验，避免静默失败误报成功（TVB 表 / 单核 TVB 尤其关键）
        var (okBack, back, ccBack) = Mb(rd, p1, p2, 0);
        if (!okBack || ccBack != 0 || (back & mask) != (w & mask)) return (false, "回读校验失败");
        return (true, "");
    }

    // ---------------- 自动读取 ----------------

    private bool _refreshing;
    private MsrBackendBase? _backendForRefresh;
    /// <summary>所有硬件读写放到后台线程，并暂停采样轮询，避免和 OC Mailbox 争抢 State.Gate/通道。</summary>
    private Task<T> RunHw<T>(Func<T> fn) => Task.Run(() =>
    {
        State.EnterUserMailboxBusy();
        try { return fn(); }
        finally { State.ExitUserMailboxBusy(); }
    });

    public override async void OnShow()
    {
        _notOcmb.Visibility = IsOcmb ? Visibility.Collapsed : Visibility.Visible;
        _memCardHost.Visibility = B is Iocbios2Backend ? Visibility.Visible : Visibility.Collapsed;
        _backendForRefresh = State.Backend;
        ApplyTvbLayout();
        await RefreshAllAsync();
    }

    public override async void OnBackendChanged()
    {
        _notOcmb.Visibility = IsOcmb ? Visibility.Collapsed : Visibility.Visible;
        _memCardHost.Visibility = B is Iocbios2Backend ? Visibility.Visible : Visibility.Collapsed;
        // MachineReady 等事件也会广播 OnBackendChanged；同一通道实例不重复整页刷新。
        if (ReferenceEquals(State.Backend, _backendForRefresh)) { ApplyTvbLayout(); return; }
        _backendForRefresh = State.Backend;
        _pCoreTiles = Array.Empty<int>();
        _tvbActiveWords = Array.Empty<uint?>();
        _pCoreTvbWords = Array.Empty<uint?>();
        // 通道切换后 TVB 表行数/标签/寻址都可能变化，重建行避免残留旧通道布局。
        _tvbRows.Clear();
        _tvbPanel.Children.Clear();
        _tvbBuilt = false;
        ApplyTvbLayout();
        if (_tvbTableExpanded) BuildTvbRowsChunked();
        await RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        if (_refreshing) return;
        if (!IsOcmb) { SetStatus("当前通道不支持 OC Mailbox", false); return; }
        _refreshing = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SetStatus("正在后台读取 OC Mailbox…", true);
        State.EnterUserMailboxBusy();
        try
        {
            // 先让导航和页面首帧完成；所有硬件 IOCTL 放到工作线程，避免进入页面卡 1 秒。
            await Task.Yield();
            async Task TimeStep(string name, Func<Task> step)
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                await step();
                AppLog.Write($"ocmb refresh {name} ms={t.ElapsedMilliseconds}");
            }
            await TimeStep("avx", RefreshAvx);
            await TimeStep("tvbFlags", RefreshTvbFlags);
            await TimeStep("ratios", RefreshRatios);
            await TimeStep("vccin", RefreshVccin);
            // TVB 温度表与内存 SPD 都默认不自动读取：TVB 表保持折叠/0 值，SPD 保持“SPD: --”，
            // 用户手动展开/点击卡片左下角“读取”后再访问 0x24 / 0x89FFE4C0，避免进入页面卡顿。
            await TimeStep("perCore", RefreshPerCoreAsync);
            SetStatus("OC Mailbox 已读取", true);
            AppLog.Write($"ocmb background refresh done ms={sw.ElapsedMilliseconds}");
        }
        catch (Exception ex)
        {
            AppLog.Write("ocmb background refresh error: " + ex);
            SetStatus("OC Mailbox 读取失败：" + ex.Message, false);
        }
        finally
        {
            State.ExitUserMailboxBusy();
            _refreshing = false;
        }
    }

    // ---------------- AVX / TVB / GT / VccIN ----------------

    private async Task RefreshAvx()
    {
        var result = await RunHw(() => { lock (State.Gate) { return (Avx: Mb(0x1A), Scale: Mb(0x20)); } });
        var (ok, word, cc) = result.Avx;
        if (ok && cc == 0)
        {
            NumSet(_avx2, (word >> 5) & 0x1F);
            NumSet(_avx512, (word >> 10) & 0x1F);
            NumSet(_tmul, (word >> 15) & 0x1F);
        }
        var (ok2, scale, _) = result.Scale;
        if (ok2 && result.Scale.Cc == 0)
        {
            NumSet(_scale2, (scale & 0xFF) / 128.0);
            NumSet(_scale512, ((scale >> 8) & 0xFF) / 128.0);
        }
        SetStatus("AVX 读取完成", ok && cc == 0);
    }

    private async void ApplyAvx(bool save)
    {
        uint w = ((uint)NumVal(_avx2) & 0x1F) << 5 | ((uint)NumVal(_avx512) & 0x1F) << 10 | ((uint)NumVal(_tmul) & 0x1F) << 15;
        w &= 0xFFFFFFE0u;
        int s2 = Math.Clamp((int)Math.Round(NumVal(_scale2) * 128), 0, 255);
        int s512 = Math.Clamp((int)Math.Round(NumVal(_scale512) * 128), 0, 255);
        uint scale = (uint)(s2 & 0xFF) | ((uint)(s512 & 0xFF) << 8);
        SetStatus("正在应用 AVX…", true);
        var res = await RunHw(() =>
        {
            lock (State.Gate)
            {
                var (ok, _, cc) = Mb(0x1B, 0, 0, w);
                if (ok && cc == 0)
                {
                    var (ok2, back, cc2) = Mb(0x1A);
                    if (!ok2 || (back & 0xFFFFFFE0) != w) { ok = false; cc = cc2; }
                }
                var (ok2w, _, cc2w) = Mb(0x21, 0, 0, scale);
                if (ok) { ok = ok2w; cc = cc2w; }
                return (Ok: ok, Cc: cc);
            }
        });
        if (save && res.Ok)
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "avx2", (int)NumVal(_avx2), defer: true);
                cfg.Set(OcmbSection, "avx512", (int)NumVal(_avx512), defer: true);
                cfg.Set(OcmbSection, "tmul", (int)NumVal(_tmul), defer: true);
                cfg.Set(OcmbSection, "scale2", s2, defer: true);
                cfg.Set(OcmbSection, "scale512", s512, defer: true);
            });
        SetStatus($"AVX 应用{(res.Ok ? "成功" : "失败")}{(save && res.Ok ? "（已保存）" : "")}", res.Ok);
        await RefreshAvx();
    }

    private async Task RefreshTvbFlags()
    {
        var (ok, word, cc) = await RunHw(() => { lock (State.Gate) return Mb(0x18); });
        // XTU10 Settable：锁定/未开放 TVB 写入的 SKU 自动隐藏 TVB 表与分核 TVB 输入
        bool writable = !IsXtu10Tvb || B is not IpfBackend ipf || ipf.IsTvbWritable();
        _xtu10TvbWritable = writable;
        if (ok && cc == 0)
        {
            _r2cOff.IsOn = ((word >> 1) & 1) != 0;
            _tvb.IsOn = ((word >> 2) & 1) == 0;
            _etvbOff.IsOn = ((word >> 4) & 1) != 0;
        }
        ApplyTvbVisibility();
        SetStatus("TVB 开关读取完成", ok && cc == 0);
    }

    private async void ApplyTvbFlags(bool save)
    {
        bool r2c = _r2cOff.IsOn == true;
        bool tvbOn = _tvb.IsOn == true;
        bool etvb = _etvbOff.IsOn == true;
        SetStatus("正在应用 TVB 开关…", true);
        var res = await RunHw(() =>
        {
            lock (State.Gate)
            {
                var (ok, old, cc) = Mb(0x18);
                if (!ok || cc != 0) return (Ok: false, Cc: cc, ReadFailed: true);
                uint word = old;
                void Set(int bit, bool v) => word = (word & ~(1u << bit)) | (v ? (1u << bit) : 0u);
                Set(1, r2c);
                Set(2, !tvbOn);
                Set(4, etvb);
                var (wok, _, wcc) = Mb(0x19, 0, 0, word);
                return (Ok: wok && wcc == 0, Cc: wcc, ReadFailed: false);
            }
        });
        if (res.ReadFailed) { SetStatus("TVB 开关读取失败", false); return; }
        if (res.Ok)
        {
            // 应用成功后重新回读 0x18，按硬件真实状态决定 TVB 输入区与温度表是否显示
            await RefreshTvbFlags();
        }
        if (save && res.Ok)
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "r2c_off", r2c ? 1 : 0, defer: true);
                cfg.Set(OcmbSection, "tvb_on", tvbOn ? 1 : 0, defer: true);
                cfg.Set(OcmbSection, "etvb_off", etvb ? 1 : 0, defer: true);
            });
        SetStatus($"TVB 开关应用{(res.Ok ? "成功" : "失败")}{(save && res.Ok ? "（已保存）" : "")}", res.Ok);
    }

    private async Task RefreshRatios()
    {
        var data = await RunHw(() =>
        {
            var result = new List<(int P1, bool Supported, bool ReadOk, uint Word)>();
            lock (State.Gate)
            {
                foreach (int p1 in new[] { 1, 2, 3 })
                {
                    var (ok, cap, cc) = Mb(0x01, (byte)p1);
                    bool supported = ok && cc == 0 && ((cap >> 8) & 1) != 0;
                    uint word = 0; bool wok = false;
                    if (supported) { var r = Mb(0x10, (byte)p1); word = r.Word; wok = r.Ok; }
                    result.Add((p1, supported, wok, word));
                }
            }
            return result;
        });
        var caps = new List<string>();
        foreach (var (p1, supported, readOk, word) in data)
        {
            var box = p1 == 1 ? _gtRatio : p1 == 2 ? _ringRatio : _gtUnsliceRatio;
            box.IsEnabled = supported;
            caps.Add($"{(p1 == 1 ? "GT" : p1 == 2 ? "Ring" : "GT Unslice")}：{Loc.Tr(supported ? "支持" : "不支持")}");
            if (supported && readOk) NumSet(box, word & 0xFF);
        }
        _ratioCaps.Text = Loc.Tr("支持状态 ") + string.Join(" / ", caps.Select(Loc.Tr));
        SetStatus("GT / Ring 倍频读取完成", true);
    }

    private async void ApplyRatios(bool save)
    {
        var items = new List<(string Key, byte P1, bool Enabled, int Value)>
        {
            ("gt", 1, _gtRatio.IsEnabled, (int)NumVal(_gtRatio)),
            ("ring", 2, _ringRatio.IsEnabled, (int)NumVal(_ringRatio)),
            ("gtunslice", 3, _gtUnsliceRatio.IsEnabled, (int)NumVal(_gtUnsliceRatio)),
        };
        if (!items.Any(i => i.Enabled)) { SetStatus("没有可写的倍频（当前平台不支持）", false); return; }
        SetStatus("正在应用 GT / Ring 倍频…", true);
        var results = await RunHw(() =>
        {
            var list = new List<(string Key, bool Ok, string Err)>();
            lock (State.Gate)
            {
                foreach (var (key, p1, enabled, value) in items)
                {
                    if (!enabled) continue;
                    var (ok, err) = Rmw(0x10, 0x11, p1, 0, 0, 8, Math.Clamp(value, 0, 85));
                    list.Add((key, ok, err));
                }
            }
            return list;
        });
        bool allOk = results.All(r => r.Ok);
        if (save && allOk)
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "gt", (int)NumVal(_gtRatio), defer: true);
                cfg.Set(OcmbSection, "gt_unslice", (int)NumVal(_gtUnsliceRatio), defer: true);
                cfg.Set(OcmbSection, "ring", (int)NumVal(_ringRatio), defer: true);
            });
        SetStatus("倍频应用 " + string.Join(" / ", results.Select(r => $"{r.Key}:{(r.Ok ? "OK" : Loc.Tr(r.Err))}"))
            + (save && allOk ? "（已保存）" : ""), allOk);
        await RefreshRatios();
    }

    private async Task RefreshVccin()
    {
        var (ok, word, cc) = await RunHw(() => { lock (State.Gate) return Mb(0x12); });
        if (ok && cc == 0) NumSet(_vccin, Math.Round((word & 0xFFF) * 1000.0 / 1024.0));
        SetStatus("VccIN 读取完成", ok && cc == 0);
    }

    private async void ApplyVccin(bool save)
    {
        int mv = (int)Math.Clamp(NumVal(_vccin), 500, 2000);
        uint raw = (uint)Math.Clamp((int)Math.Round(mv * 1024.0 / 1000.0), 0, 0xFFF);
        SetStatus("正在应用 VccIN…", true);
        var (ok, err) = await RunHw(() => { lock (State.Gate) return Rmw(0x12, 0x13, 0, 0, 0, 12, (int)raw); });
        if (save && ok)
            SaveOcmbConfig(cfg => cfg.Set(OcmbSection, "vccin", mv, defer: true));
        SetStatus(ok ? $"VccIN 应用成功{(save ? "（已保存）" : "")}" : $"VccIN 应用失败：{err}", ok);
        await RefreshVccin();
    }

    // ---------------- TVB 温度表 ----------------

    private int TvbRowCount()
    {
        // XTU10（ArrowLake S/HX）MaxTurboRatioBuckets 固定 8，p2=活跃核数档位索引 0..7。
        if (IsXtu10Tvb) return 8;
        // XTU7：TVB 行数 = 物理 P 核数（不是开启超线程后的逻辑线程数）。
        // 例：8P16E → 8 行；8P8E（14650HX）→ 8 行；不再误用 Sampler.PCount（逻辑线程数）。
        int pc = _pCpus.Count;
        if (pc <= 0) pc = State.Sampler?.PPhysicalCores ?? 0;
        if (pc <= 0) pc = 8;
        return Math.Max(1, Math.Min(32, pc));
    }

    /// <summary>同步补齐全部 TVB 行（“应用”按钮与自检使用）。</summary>
    private void BuildTvbRows()
    {
        if (_tvbBuilt) return;
        int count = TvbRowCount();
        for (int i = _tvbRows.Count; i < count; i++) AddTvbRow(i);
        _tvbBuilt = true;
    }

    /// <summary>滚动到 TVB 表时按 2 行一小块低优先级构建，避免一次创建 64 个 NumericBox 卡住滚动。</summary>
    private void BuildTvbRowsChunked()
    {
        if (_tvbBuilt || !_tvbTableExpanded) return;
        int count = TvbRowCount();
        int end = Math.Min(count, _tvbRows.Count + 2);
        for (int i = _tvbRows.Count; i < end; i++) AddTvbRow(i);
        if (_tvbRows.Count >= count) { _tvbBuilt = true; return; }
        if (_tvbBuildQueued) return;
        _tvbBuildQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _tvbBuildQueued = false;
            BuildTvbRowsChunked();
        });
    }

    /// <summary>
    /// XTU7 整字字节序与 XTU 显示列顺序不同：
    /// 寄存器 byte0=倍频偏移1(幅值)、byte1=温度1、byte2=温度2、byte3=倍频偏移2(幅值)；
    /// 界面按 XTU 列顺序显示 [温度1, 倍频偏移1(负), 温度2, 倍频偏移2(负)]。
    /// </summary>
    private static int[] DecodeTvbWord(uint v) => new[]
    {
        (int)((v >> 8) & 0xFF),
        -((int)((v >> 0) & 0xFF)),
        (int)((v >> 16) & 0xFF),
        -((int)((v >> 24) & 0xFF)),
    };

    /// <summary>按 XTU7 寄存器字节序编码回 0x24/0x25：byte0=偏移1幅值、byte1=温度1、byte2=温度2、byte3=偏移2幅值。</summary>
    private static uint EncodeTvbWord(int t1, int o1, int t2, int o2) =>
        ((uint)Math.Clamp(Math.Abs(o1), 0, 20))
        | ((uint)Math.Clamp(t1, 0, 100) << 8)
        | ((uint)Math.Clamp(t2, 0, 100) << 16)
        | ((uint)Math.Clamp(Math.Abs(o2), 0, 20) << 24);

    // XTU10（IPF / U200）：每组 32 位字仅低 16 位有效，byte0=温度、byte1=倍频偏移幅值。
    private static (int Temp, int Ratio) DecodeTvbGroup(uint v) =>
        ((int)(v & 0xFF), -((int)((v >> 8) & 0xFF)));

    private static uint EncodeTvbGroup(int temp, int ratio) =>
        ((uint)Math.Clamp(temp, 0, 100)) | ((uint)Math.Clamp(Math.Abs(ratio), 0, 20) << 8);

    /// <summary>把 XTU10 两组字合成与 XTU7 同形的 4 值字，供界面回填/温度联动共用。</summary>
    private static uint CombineTvbGroups(uint group1, uint group2)
    {
        var (t1, o1) = DecodeTvbGroup(group1);
        var (t2, o2) = DecodeTvbGroup(group2);
        return EncodeTvbWord(t1, o1, t2, o2);
    }

    /// <summary>TVB 表表头与每行共用的列定义：首列 44 DIP（核数）+ 4 列 118 DIP（与 ComboNum/NumericBox 等宽），列距 8。</summary>
    private static Grid TvbRowGrid()
    {
        var g = new Grid { ColumnSpacing = 8, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Left };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        for (int c = 0; c < 4; c++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        return g;
    }

    private void AddTvbRow(int i)
    {
        var row = new FrameworkElement[4];
        var wp = TvbRowGrid();
        var lab = Ui.T(Loc.Pick($"{i + 1} 活跃核", $"{i + 1} active cores"), 12.5, "TextSecondaryBrush", wrap: false);
        lab.VerticalAlignment = VerticalAlignment.Center;
        lab.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(lab, 0);
        wp.Children.Add(lab);
        ComboNum? t1c = null, t2c = null;
        for (int c = 0; c < 4; c++)
        {
            var cb = c is 1 or 3
                ? Combo(-20, 0, 0, unit: "×")
                : Combo(0, 100, 0, unit: "°C");
            row[c] = cb;
            if (c == 0) t1c = cb;
            if (c == 2) t2c = cb;
            Grid.SetColumn(cb, c + 1);
            wp.Children.Add(cb);
        }
        if (t1c is not null && t2c is not null) WireTempSync(t1c, t2c);
        _tvbPanel.Children.Add(wp);
        _tvbRows.Add(row);
        if (i < _tvbActiveWords.Length && _tvbActiveWords[i] is uint v)
        {
            var vals = DecodeTvbWord(v);
            for (int c = 0; c < 4; c++) NumSet(row[c], vals[c]);
        }
    }

    private async Task RefreshTvbTable()
    {
        int count = TvbRowCount();
        bool xtu10 = IsXtu10Tvb;
        var values = await RunHw(() =>
        {
            var all = new int[count][];
            var words = new uint?[count];
            for (int i = 0; i < count; i++)
            {
                uint? w = null;
                lock (State.Gate)
                {
                    if (xtu10)
                    {
                        // XTU10 包级：第 1 组 p1=1、第 2 组 p1=17，p2=活跃核数档位索引 i
                        var (ok1, g1, cc1) = Mb(0x24, 1, (byte)i);
                        var (ok2, g2, cc2) = Mb(0x24, 17, (byte)i);
                        if (ok1 && cc1 == 0 && ok2 && cc2 == 0)
                            w = CombineTvbGroups(g1, g2);
                    }
                    else
                    {
                        var (ok, word, cc) = Mb(0x24, (byte)(i + 1), 0);
                        if (ok && cc == 0) w = word;
                    }
                }
                words[i] = w;
                all[i] = w is uint v ? DecodeTvbWord(v) : new int[4];
            }
            return (Rows: all, Words: words);
        });
        ApplyTvbWords(values.Words, values.Rows);
        SetStatus("TVB 温度表读取完成", true);
    }

    /// <summary>把包级 0x24 读回的字（XTU7 整字 / XTU10 两组合成同形字）同步到 TVB 表已生成的行（分块未建完的行由 AddTvbRow 回填）。</summary>
    private void ApplyTvbWords(uint?[] words, int[][]? rows = null)
    {
        _tvbActiveWords = words;
        for (int i = 0; i < _tvbRows.Count && i < words.Length; i++)
        {
            int[] vals = rows is not null && i < rows.Length ? rows[i]
                : (words[i] is uint v ? DecodeTvbWord(v) : new int[4]);
            for (int c = 0; c < 4; c++) NumSet(_tvbRows[i][c], vals[c]);
        }
    }

    /// <summary>把选中 P 核的 TVB（XTU7 按核 p1=0 / XTU10 按 Tile p1=0/16）回填到分核卡片字段。</summary>
    private void ApplySelectedPTvbWord()
    {
        if (_selP < 0 || _selP >= _pCoreTvbWords.Length || _pCoreTvbWords[_selP] is not uint tw) return;
        var vals = DecodeTvbWord(tw);
        NumSet(_pTemp, vals[0]);
        NumSet(_pTRatio, vals[1]);
        NumSet(_pTemp2, vals[2]);
        NumSet(_pTRatio2, vals[3]);
    }

    /// <summary>
    /// XTU7：一次写入完整 TVB 32 位字（整包非亲和命令，靠 p1/p2 寻址，与 XTU 共用 Global\Access_Intel_OC_Mailbox 互斥锁）；
    /// 活跃核数表 p1=1..N,p2=0；每核表 p1=0,p2=核索引。目标值与当前一致则跳过（同值冗余写返回 cc=8）。需在 State.Gate 内调用。
    /// </summary>
    private (bool Ok, string Error) WriteTvbWord(byte p1, byte p2, int t1, int o1, int t2, int o2)
    {
        var (okR, old, ccR) = Mb(0x24, p1, p2, 0);
        if (!okR || ccR != 0) return (false, "读取失败");
        uint want = EncodeTvbWord(t1, o1, t2, o2);
        if (want == old) return (true, "");
        var (okW, _, ccW) = Mb(0x25, p1, p2, want);
        if (!okW || ccW != 0) return (false, "写入失败");
        var (okB, back, ccB) = Mb(0x24, p1, p2, 0);
        if (!okB || ccB != 0 || back != want) return (false, "回读校验失败");
        return (true, "");
    }

    /// <summary>XTU10：写入一个 (p1,p2) 的 TVB 组（低 16 位 [Temp,Ratio]，高 16 位保留原值），同值跳过。需在 State.Gate 内调用。</summary>
    private (bool Ok, string Error) WriteTvbGroup(byte p1, byte p2, int temp, int ratio)
    {
        var (okR, old, ccR) = Mb(0x24, p1, p2, 0);
        if (!okR || ccR != 0) return (false, "读取失败");
        uint want = (old & 0xFFFF0000u) | EncodeTvbGroup(temp, ratio);
        if ((old & 0xFFFFu) == (want & 0xFFFFu)) return (true, "");
        var (okW, _, ccW) = Mb(0x25, p1, p2, want);
        if (!okW || ccW != 0) return (false, "写入失败");
        var (okB, back, ccB) = Mb(0x24, p1, p2, 0);
        if (!okB || ccB != 0 || (back & 0xFFFFu) != (want & 0xFFFFu)) return (false, "回读校验失败");
        return (true, "");
    }

    /// <summary>把 TVB 表 4 列全部清零（仅改界面草稿，点“应用TVB”才写硬件）。</summary>
    private void ZeroTvbTable()
    {
        BuildTvbRows();
        foreach (var row in _tvbRows)
            foreach (var cell in row) NumSet(cell, 0);
        SetStatus("TVB 表已全部归零，点“应用TVB”写入", true);
    }

    private async void ApplyTvbTable(bool save)
    {
        BuildTvbRows(); // 若分块构建尚未完成，先同步补齐，避免只应用前几行
        int[][] rows = _tvbRows.Select(r => r.Select(x => (int)NumVal(x)).ToArray()).ToArray();
        bool xtu10 = IsXtu10Tvb;
        SetStatus("正在应用 TVB 温度表…", true);
        var errors = await RunHw(() =>
        {
            var list = new List<string>();
            lock (State.Gate)
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    bool ok;
                    string err;
                    if (xtu10)
                    {
                        // XTU10 包级：第 1 组 p1=1、第 2 组 p1=17，p2=档位索引 i
                        var (ok1, err1) = WriteTvbGroup(1, (byte)i, rows[i][0], rows[i][1]);
                        var (ok2, err2) = WriteTvbGroup(17, (byte)i, rows[i][2], rows[i][3]);
                        ok = ok1 && ok2;
                        err = ok1 ? err2 : err1;
                    }
                    else
                    {
                        (ok, err) = WriteTvbWord((byte)(i + 1), 0, rows[i][0], rows[i][1], rows[i][2], rows[i][3]);
                    }
                    if (!ok) list.Add($"第 {i + 1} 项：{err}");
                }
            }
            return list;
        });
        if (errors.Count == 0 && save)
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "tvb_rows", rows.Length, defer: true);
                for (int i = 0; i < rows.Length; i++)
                    cfg.Set(OcmbSection, $"tvb_{i}", $"{rows[i][0]},{rows[i][1]},{rows[i][2]},{rows[i][3]}", defer: true);
            });
        if (errors.Count > 0) SetStatus("TVB 表部分失败：" + string.Join(" / ", errors.Take(3)), false);
        else SetStatus($"TVB 温度表应用成功{(save ? "（已保存）" : "")}", true);
        await RefreshTvbTable();
    }

    // ---------------- 分核 P / E ----------------

    private void SelectP(int idx)
    {
        if (_pCpus.Count == 0) return;
        _selP = Math.Clamp(idx, 0, _pCpus.Count - 1);
        _busy = true;
        _pTitle.Text = $"性能核 {_selP}";
        NumSet(_pRatio, _pProposed.TryGetValue(_selP, out int r) ? r : (_pActive.TryGetValue(_selP, out var ap) ? ap : 8));
        NumSet(_pOffset, _pVoltProposed.TryGetValue(_selP, out int vp) ? vp : (_pVoltActive.TryGetValue(_selP, out int vo) ? vo : 0));
        NumSet(_pOvr, _pOvrProposed.TryGetValue(_selP, out int op) ? op : (_pOvrActive.TryGetValue(_selP, out int ov) ? ov : 0));
        _pMode.SelectedIndex = _pModeProposed.TryGetValue(_selP, out int mp) ? mp : (_pModeActive.TryGetValue(_selP, out int md) ? md : 0);
        ApplySelectedPTvbWord();
        if (_parkingSupported && _pParkingStatus.TryGetValue(_selP, out uint ps))
            _pParking.SelectedIndex = ps == IpfBackend.CoreParked ? 1 : ps == IpfBackend.CoreUnParked ? 0 : -1;
        else _pParking.SelectedIndex = -1;
        _busy = false;
        PaintPButtons();
        RefreshPendingHighlights();
    }

    private void SelectE(int idx)
    {
        if (_eCpus.Count == 0) return;
        _selE = Math.Clamp(idx, 0, _eCpus.Count - 1);
        _busy = true;
        _eTitle.Text = $"能效核 {_selE}";
        NumSet(_eRatio, _eProposed.TryGetValue(_selE, out int r) ? r : (_eActive.TryGetValue(_selE, out int ar) ? ar : 8));
        NumSet(_eOffset, _eVoltProposed.TryGetValue(_selE, out int vp) ? vp : (_eVoltActive.TryGetValue(_selE, out int vo) ? vo : 0));
        NumSet(_eOvr, _eOvrProposed.TryGetValue(_selE, out int op) ? op : (_eOvrActive.TryGetValue(_selE, out int ov) ? ov : 0));
        _eMode.SelectedIndex = _eModeProposed.TryGetValue(_selE, out int mp) ? mp : (_eModeActive.TryGetValue(_selE, out int md) ? md : 0);
        _busy = false;
        PaintEButtons();
        RefreshPendingHighlights();
    }

    /// <summary>P 核倍频草稿变化：立即同步顶部核按钮的数值与待生效高亮，但不写入硬件（点“应用”才生效）。</summary>
    private void OnPRatioDraft()
    {
        if (_busy || _pCpus.Count == 0) return;
        if (_pRatio.DraftValue is double d)
            _pProposed[_selP] = Math.Clamp((int)Math.Round(d), 8, 85);
        PaintPButtons();
        RefreshPendingHighlights();
    }

    /// <summary>E 核倍频草稿变化：立即同步顶部核按钮（含簇内拟议联动），但不写入硬件。</summary>
    private void OnERatioDraft()
    {
        if (_busy || _eCpus.Count == 0) return;
        if (_eRatio.DraftValue is double d)
        {
            int val = Math.Clamp((int)Math.Round(d), 8, 85);
            _eProps[_selE] = val;
            _eProposed[_selE] = val;
            int ci = ClusterOfOrdinal(_clusters, _selE);
            var (start, count) = ClusterOrdinalRange(_clusters, ci);
            var props = new List<int>();
            for (int k = start; k < start + count; k++) if (_eProps.TryGetValue(k, out int pv)) props.Add(pv);
            if (props.Count > 0)
            {
                int min = props.Min();
                for (int k = start; k < start + count; k++) _eProposed[k] = min;
            }
        }
        PaintEButtons();
        RefreshPendingHighlights();
    }

    /// <summary>P 核电压偏移/覆写草稿变化：与倍频一样即时更新顶部核按钮数值与待生效高亮，点“应用”才写硬件。</summary>
    private void OnPVoltageDraft()
    {
        if (_busy || _pCpus.Count == 0) return;
        if (_pOffset.DraftValue is double off) _pVoltProposed[_selP] = (int)Math.Round(off);
        if (_pOvr.DraftValue is double ovr) _pOvrProposed[_selP] = (int)Math.Round(ovr);
        PaintPButtons();
        RefreshPendingHighlights();
    }

    /// <summary>E 核电压偏移同样按簇一致：把整簇的拟议电压/覆写/模式一起更新，顶部按钮整簇联动高亮。</summary>
    private void ApplyEClusterVoltage(int off, int ovr, int mode)
    {
        if (_eCpus.Count == 0) return;
        int ci = ClusterOfOrdinal(_clusters, _selE);
        var (start, count) = ClusterOrdinalRange(_clusters, ci);
        for (int k = start; k < start + count; k++)
        {
            _eVoltProposed[k] = off;
            _eOvrProposed[k] = ovr;
            _eModeProposed[k] = mode;
        }
    }

    /// <summary>E 核电压偏移/覆写草稿变化：与倍频一样按簇等化，即时更新整簇按钮数值与待生效高亮。</summary>
    private void OnEVoltageDraft()
    {
        if (_busy || _eCpus.Count == 0) return;
        int off = (int)(_eOffset.DraftValue ?? _eOffset.CommittedValue);
        int ovr = (int)(_eOvr.DraftValue ?? _eOvr.CommittedValue);
        int mode = _eMode.SelectedIndex < 0 ? 0 : _eMode.SelectedIndex;
        ApplyEClusterVoltage(off, ovr, mode);
        PaintEButtons();
        RefreshPendingHighlights();
    }

    private void MarkPSel()
    {
        if (_busy || _pCpus.Count == 0) return;
        _pProposed[_selP] = (int)NumVal(_pRatio);
        _pVoltProposed[_selP] = (int)NumVal(_pOffset);
        _pOvrProposed[_selP] = (int)NumVal(_pOvr);
        _pModeProposed[_selP] = _pMode.SelectedIndex < 0 ? 0 : _pMode.SelectedIndex;
        PaintPButtons();
        RefreshPendingHighlights();
    }

    private void OnERatioChanged()
    {
        if (_busy || _eCpus.Count == 0) return;
        int val = (int)NumVal(_eRatio);
        _eProps[_selE] = val;
        _eProposed[_selE] = val;
        int ci = ClusterOfOrdinal(_clusters, _selE);
        var (start, count) = ClusterOrdinalRange(_clusters, ci);
        var props = new List<int>();
        for (int k = start; k < start + count; k++) if (_eProps.TryGetValue(k, out int pv)) props.Add(pv);
        if (props.Count > 0)
        {
            int min = props.Min();
            for (int k = start; k < start + count; k++) _eProposed[k] = min;
        }
        SelectE(_selE);
        PaintEButtons();
        RefreshPendingHighlights();
    }

    /// <summary>E 核电压偏移/覆写/模式改动：与倍频一样按簇一致，整簇更新拟议值并高亮。</summary>
    private void OnEVoltageChanged()
    {
        if (_busy || _eCpus.Count == 0) return;
        ApplyEClusterVoltage((int)NumVal(_eOffset), (int)NumVal(_eOvr), _eMode.SelectedIndex < 0 ? 0 : _eMode.SelectedIndex);
        PaintEButtons();
        RefreshPendingHighlights();
    }

    /// <summary>P 核“拟议 != 生效”（倍频/电压偏移/Override/Mode 任一项）即高亮，照搬 Python 版 _is_modified。</summary>
    private bool IsPModified(int i)
    {
        int ar = _pActive.GetValueOrDefault(i, 0), av = _pVoltActive.GetValueOrDefault(i, 0);
        int ao = _pOvrActive.GetValueOrDefault(i, 0), am = _pModeActive.GetValueOrDefault(i, 0);
        return _pProposed.GetValueOrDefault(i, ar) != ar
            || _pVoltProposed.GetValueOrDefault(i, av) != av
            || _pOvrProposed.GetValueOrDefault(i, ao) != ao
            || _pModeProposed.GetValueOrDefault(i, am) != am;
    }

    private bool IsECoreModified(int i)
    {
        int ar = _eActive.GetValueOrDefault(i, 0), av = _eVoltActive.GetValueOrDefault(i, 0);
        int ao = _eOvrActive.GetValueOrDefault(i, 0), am = _eModeActive.GetValueOrDefault(i, 0);
        return _eProposed.GetValueOrDefault(i, ar) != ar
            || _eVoltProposed.GetValueOrDefault(i, av) != av
            || _eOvrProposed.GetValueOrDefault(i, ao) != ao
            || _eModeProposed.GetValueOrDefault(i, am) != am;
    }

    /// <summary>E 核：簇内任一核有改动则整簇高亮（原厂簇联动语义）。</summary>
    private bool IsEModified(int i)
    {
        int ci = ClusterOfOrdinal(_clusters, i);
        var (start, count) = ClusterOrdinalRange(_clusters, ci);
        if (count > 0)
        {
            for (int k = start; k < start + count; k++) if (IsECoreModified(k)) return true;
            return false;
        }
        return IsECoreModified(i);
    }

    private static int DisplayRatio(Dictionary<int, int> proposed, Dictionary<int, int> active, int i)
    {
        if (proposed.TryGetValue(i, out int p) && p > 0) return p;
        if (active.TryGetValue(i, out int a) && a > 0) return a;
        return 8;
    }

    /// <summary>按核序号（0-based 按钮索引）找簇；注意 _clusters 里存的是物理 CPU 编号，不能直接用 Contains(序号)。</summary>
    private static int ClusterOfOrdinal(List<List<int>> clusters, int ordinal)
    {
        int start = 0;
        for (int c = 0; c < clusters.Count; c++)
        {
            int n = clusters[c].Count;
            if (ordinal >= start && ordinal < start + n) return c;
            start += n;
        }
        return 0;
    }

    /// <summary>簇在核序号（按钮索引）空间的起始下标与核数。</summary>
    private static (int Start, int Count) ClusterOrdinalRange(List<List<int>> clusters, int cluster)
    {
        if (clusters.Count == 0) return (0, 0);
        cluster = Math.Clamp(cluster, 0, clusters.Count - 1);
        int start = 0;
        for (int c = 0; c < cluster; c++) start += clusters[c].Count;
        return (start, clusters[cluster].Count);
    }

    private static Windows.UI.Color CoreColor(uint rgb) =>
        Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static uint RgbOf(Windows.UI.Color c) => ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    private static uint ReadableFg(uint bg) => ThemeService.IsLightColor(CoreColor(bg)) ? 0x000000u : 0xFFFFFFu;

    private static uint Lighten(uint rgb, double amount)
    {
        uint Mix(int shift)
        {
            int c = (int)((rgb >> shift) & 0xFF);
            return (uint)Math.Min(255, (int)Math.Round(c + (255 - c) * amount));
        }
        return (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
    }

    /// <summary>把原厂配色刷到核按钮上；每个按钮单独覆盖 PointerOver/Pressed 资源，避免默认主题色盖掉原厂色。</summary>
    private static void StyleCoreButton(Button b, uint bg, uint fg, uint borderRgb, int borderPx)
    {
        var bgBrush = new SolidColorBrush(CoreColor(bg));
        var fgBrush = new SolidColorBrush(CoreColor(fg));
        var borderBrush = new SolidColorBrush(CoreColor(borderRgb));
        b.Background = bgBrush;
        b.Foreground = fgBrush;
        if (b.Content is StackPanel sp)
            foreach (var child in sp.Children)
                if (child is TextBlock tb) tb.Foreground = fgBrush;
        b.BorderBrush = borderBrush;
        b.BorderThickness = new Thickness(borderPx);
        b.CornerRadius = new CornerRadius(4);
        b.FontWeight = FontWeights.Bold;
        var hover = new SolidColorBrush(CoreColor(Lighten(bg, 0.22)));
        var pressed = new SolidColorBrush(CoreColor(Lighten(bg, 0.10)));
        b.Resources["ButtonBackgroundPointerOver"] = hover;
        b.Resources["ButtonBackgroundPressed"] = pressed;
        b.Resources["ButtonBackgroundDisabled"] = bgBrush;
        b.Resources["ButtonForegroundPointerOver"] = fgBrush;
        b.Resources["ButtonForegroundPressed"] = fgBrush;
        b.Resources["ButtonForegroundDisabled"] = fgBrush;
        b.Resources["ButtonBorderBrushPointerOver"] = borderBrush;
        b.Resources["ButtonBorderBrushPressed"] = borderBrush;
        b.Resources["ButtonBorderBrushDisabled"] = borderBrush;
    }

    /// <summary>按 0x1C bits[15:8] 的出厂 Fused Ratio 降序标记前 2 个优选 P 核（★），逻辑与 Python 版 _favored_indices 一致。</summary>
    private HashSet<int> FavoredIndices()
    {
        var valid = new List<(int Index, int Fused)>();
        for (int i = 0; i < _pCpus.Count; i++)
            if (_pFused.TryGetValue(i, out int fused) && fused != 0) valid.Add((i, fused));
        if (FavoredCoreCount <= 0 || valid.Count < 2 || valid.Select(v => v.Fused).Distinct().Count() < 2)
            return new HashSet<int>();
        return valid.OrderByDescending(v => v.Fused).Take(FavoredCoreCount).Select(v => v.Index).ToHashSet();
    }

    /// <summary>每个分核按钮两行：第一行倍频，第二行直接显示该核电压偏移数值（如 -110 mV / +50 mV）。</summary>
    private static StackPanel CoreButtonContent(string title, string volt)
    {
        var sp = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = title, FontFamily = Ui.AppFont, FontSize = 14,
            FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
        });
        sp.Children.Add(new TextBlock
        {
            Text = volt, FontFamily = Ui.AppFont, FontSize = 11,
            FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.82,
        });
        return sp;
    }

    private static string CoreButtonTitle(Button b)
    {
        if (b.Content is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is TextBlock tb)
            return tb.Text ?? "";
        return b.Content?.ToString() ?? "";
    }

    private void PaintPButtons()
    {
        // P 核跟随主题色：常态=主题色、选中=主题色加深、改动=主题色提亮（选中更亮），文字按亮度自动黑/白。
        var accent = ThemeService.RawAccent;
        uint pNormal = RgbOf(accent);
        uint pSel = RgbOf(ThemeService.Darken(accent, 0.28));
        uint pMod = RgbOf(ThemeService.Lighten(accent, 0.42));
        uint pModSel = RgbOf(ThemeService.Lighten(accent, 0.68));
        var favored = FavoredIndices();
        for (int i = 0; i < _pButtons.Count; i++)
        {
            bool sel = i == _selP, mod = IsPModified(i);
            int r = DisplayRatio(_pProposed, _pActive, i);
            string volt = DisplayVolt(_pVoltProposed, _pVoltActive, i);
            // 窄按钮（宽度不足以容纳星号）时去掉 ★，避免文字与星号挤在一起
            bool showStar = favored.Contains(i) && _pButtons[i].ActualWidth >= CoreStarMinWidth;
            _pButtons[i].Content = CoreButtonContent($"P{i} {r}x" + (showStar ? " ★" : ""), volt);
            if (mod && sel) StyleCoreButton(_pButtons[i], pModSel, ReadableFg(pModSel), pModSel, 1);
            else if (mod) StyleCoreButton(_pButtons[i], pMod, ReadableFg(pMod), pMod, 1);
            else if (sel) StyleCoreButton(_pButtons[i], pSel, ReadableFg(pSel), pSel, 1);
            else StyleCoreButton(_pButtons[i], pNormal, ReadableFg(pNormal), pNormal, 1);
        }
    }

    private void PaintEButtons()
    {
        for (int i = 0; i < _eButtons.Count; i++)
        {
            bool sel = i == _selE, mod = IsEModified(i);
            int r = DisplayRatio(_eProposed, _eActive, i);
            string volt = DisplayVolt(_eVoltProposed, _eVoltActive, i);
            int cl = ClusterOfOrdinal(_clusters, i);
            uint baseColor = EClusterBase[cl % EClusterBase.Length];
            uint selColor = EClusterSel[cl % EClusterSel.Length];
            uint modColor = Lighten(baseColor, 0.42);
            uint modSelColor = Lighten(baseColor, 0.68);
            _eButtons[i].Content = CoreButtonContent($"E{i} {r}x", volt);
            // 与 P 核同一高亮策略：由本簇底色提亮，文字按亮度自动黑/白，无描边；改动仍整簇联动。
            if (mod && sel) StyleCoreButton(_eButtons[i], modSelColor, ReadableFg(modSelColor), modSelColor, 0);
            else if (mod) StyleCoreButton(_eButtons[i], modColor, ReadableFg(modColor), modColor, 0);
            else if (sel) StyleCoreButton(_eButtons[i], selColor, ReadableFg(selColor), selColor, 0);
            else StyleCoreButton(_eButtons[i], baseColor, ReadableFg(baseColor), baseColor, 0);
        }
    }

    private async Task RefreshAllP()
    {
        if (!IsOcmb) return;
        await RefreshPerCoreAsync();
        SetStatus("已读取全部 P 核倍频与 TVB", true);
    }

    private async Task RefreshAllE()
    {
        if (!IsOcmb) return;
        if (_eCpus.Count == 0) { SetStatus("当前 CPU 没有 E 核", false); return; }
        await RefreshPerCoreAsync();
        SetStatus("已读取全部 E 核倍频", true);
    }

    private sealed record CoreRead(int Ratio, int Fused, int Offset, int Override, int Mode);

    /// <summary>
    /// 单核快照：与 Python 版 _core_effective_ratio 逐行一致——
    /// 同时读 0x10 与 0x1C，eff = r10 or r1c；两者都非零时取较小值
    /// （E 核 0x10 常返回 package/P 核倍频，真实 E 核倍频在 0x1C，必须取小才不会全显示成 P 核值）。
    /// P 核另从 0x1C bits[15:8] 取 Fused Ratio。
    /// </summary>
    private CoreRead ReadCoreSnapshot(int cpu, bool pCore)
    {
        var (ok10, w10, cc10) = MbCore(cpu, 0x10);
        var (ok1c, w1c, cc1c) = MbCore(cpu, 0x1C);
        bool v10 = ok10 && cc10 == 0;
        bool v1c = ok1c && cc1c == 0;
        int r10 = v10 ? (int)(w10 & 0xFF) : 0;
        int r1c = v1c ? (int)(w1c & 0xFF) : 0;
        int ratio = r10 != 0 ? r10 : r1c;
        if (r1c != 0 && r1c < ratio) ratio = r1c;
        int fused = pCore && v1c ? (int)((w1c >> 8) & 0xFF) : 0;
        uint word = v10 ? w10 : 0;
        return new CoreRead(ratio, fused,
            v10 ? MsrAccess.DecodeOffsetMv(word) : 0,
            v10 ? MsrAccess.DecodeTargetMv(word) : 0,
            v10 ? (int)((word >> 20) & 1) : 0);
    }

    private async Task RefreshPerCoreAsync()
    {
        if (!IsOcmb) return;
        int[] pCpus = _pCpus.ToArray(), eCpus = _eCpus.ToArray();
        bool xtu10 = IsXtu10Tvb;
        var data = await RunHw(() =>
        {
            var p = new CoreRead[pCpus.Length];
            var e = new CoreRead[eCpus.Length];
            var pTvb = new uint?[pCpus.Length];
            var pTiles = new int[pCpus.Length];
            uint[] parkingHgs = Array.Empty<uint>();
            uint[]? parkingStatus = null;
            if (xtu10)
            {
                for (int i = 0; i < pCpus.Length; i++)
                    pTiles[i] = Cpuid.TileOfLogicalCore(pCpus[i]) ?? -1;
                // XTU10 Core Parking 按 hgs_index 寻址（CPUID 0x06/0 EDX[31:16]）
                var hgsList = new List<int>();
                foreach (int cpu in pCpus.Concat(eCpus))
                {
                    int? h = Cpuid.HgsIndexOfLogicalCore(cpu);
                    if (h is null) { hgsList.Clear(); break; }
                    hgsList.Add(h.Value);
                }
                if (hgsList.Count == pCpus.Length + eCpus.Length && B is IpfBackend ipf)
                {
                    parkingHgs = hgsList.Select(x => (uint)x).ToArray();
                    parkingStatus = ipf.ReadCoreParkingStatus(parkingHgs);
                }
            }
            // 逐核持锁：把原来整批持锁拆成很短的小段，采样线程最多等一两个 mailbox 命令，
            // 不会再因为整批分核读取把轮询和其他页面一起卡住。
            for (int i = 0; i < p.Length; i++)
            {
                int cpu = pCpus[i];
                lock (State.Gate)
                {
                    p[i] = ReadCoreSnapshot(cpu, true);
                    if (xtu10)
                    {
                        // XTU10 每 CCP/Tile TVB：p2=Tile，第 1 组 p1=0、第 2 组 p1=16
                        if (pTiles[i] >= 0 && pTiles[i] < 16)
                        {
                            byte tile = (byte)pTiles[i];
                            var (ok1, g1, cc1) = Mb(0x24, 0, tile);
                            var (ok2, g2, cc2) = Mb(0x24, 16, tile);
                            if (ok1 && cc1 == 0 && ok2 && cc2 == 0)
                                pTvb[i] = CombineTvbGroups(g1, g2);
                        }
                    }
                    else
                    {
                        // XTU7 每核 TVB：0x24 p1=0, p2=每核数组索引 i（非亲和化命令，与 XTU ProcessorCoreTVB*[i] 一致）
                        var (okTvb, wordTvb, ccTvb) = Mb(0x24, 0, (byte)i, 0);
                        if (okTvb && ccTvb == 0) pTvb[i] = wordTvb;
                    }
                }
            }
            for (int i = 0; i < e.Length; i++)
            {
                int cpu = eCpus[i];
                lock (State.Gate) e[i] = ReadCoreSnapshot(cpu, false);
            }
            return (P: p, E: e, PTvb: pTvb, PTiles: pTiles, PHgs: parkingHgs, Parking: parkingStatus);
        });
        _busy = true;
        for (int i = 0; i < data.P.Length; i++)
        {
            var r = data.P[i];
            _pActive[i] = r.Ratio; _pProposed[i] = Math.Max(8, r.Ratio); _pFused[i] = r.Fused;
            _pVoltActive[i] = r.Offset; _pOvrActive[i] = r.Override; _pModeActive[i] = r.Mode;
            _pVoltProposed[i] = r.Offset; _pOvrProposed[i] = r.Override; _pModeProposed[i] = r.Mode;
        }
        for (int i = 0; i < data.E.Length; i++)
        {
            var r = data.E[i];
            _eActive[i] = r.Ratio; _eProposed[i] = Math.Max(8, r.Ratio); _eProps.Remove(i);
            _eVoltActive[i] = r.Offset; _eOvrActive[i] = r.Override; _eModeActive[i] = r.Mode;
            _eVoltProposed[i] = r.Offset; _eOvrProposed[i] = r.Override; _eModeProposed[i] = r.Mode;
        }
        State.PerCoreVoltageCache[0] = data.P.Select(r => r.Offset).ToList();
        State.PerCoreVoltageCache[5] = data.E.Select(r => r.Offset).ToList();
        _busy = false;
        if (xtu10)
        {
            _pCoreTiles = data.PTiles;
            _parkingSupported = data.Parking is not null;
            _pParkingStatus.Clear();
            _pCoreHgs.Clear();
            if (data.Parking is not null)
            {
                for (int i = 0; i < data.P.Length && i < data.Parking.Length; i++)
                {
                    _pParkingStatus[i] = data.Parking[i];
                    if (i < data.PHgs.Length) _pCoreHgs[i] = data.PHgs[i];
                }
            }
        }
        else
        {
            _parkingSupported = false;
            _pParkingStatus.Clear();
            _pCoreHgs.Clear();
        }
        ApplyTvbVisibility();
        if (data.PTvb.Any(w => w.HasValue)) _pCoreTvbWords = data.PTvb;
        SelectP(Math.Min(_selP, Math.Max(0, _pCpus.Count - 1)));
        SelectE(Math.Min(_selE, Math.Max(0, _eCpus.Count - 1)));
        RefreshPendingHighlights();
    }

    private (bool Ok, string Error) WritePcore(int cpu, int ratio)
    {
        var r10 = MbCore(cpu, 0x10);
        if (!r10.Ok || r10.Cc != 0) return (false, "读取失败");
        var w1d = MbCore(cpu, 0x1D, 0, 0, (uint)ratio);
        if (!w1d.Ok || w1d.Cc != 0) return (false, "写入失败");
        int? prev183 = MsrAccess.ReadField183(B!);
        if (prev183 is null) return (false, "字段183读取失败");
        if (prev183 != 1 && !MsrAccess.WriteField183(B!, 1)) return (false, "字段183置位失败");
        try
        {
            uint newData = (r10.Word & ~0xFFu) | ((uint)ratio & 0xFFu);
            var w = MbCore(cpu, 0x11, 0, 0, newData);
            if (!w.Ok || w.Cc != 0) return (false, "写入失败");
        }
        finally { if (prev183 != 1) MsrAccess.WriteField183(B!, prev183.Value); }
        var (avxOk, avxErr) = MsrAccess.RewriteAvxWindow(B!);
        return avxOk ? (true, "") : (false, avxErr ?? "AVX 窗口回写失败");
    }

    private (bool Ok, string Error) WriteEcore(int cpu, int ratio)
    {
        var r1c = MbCore(cpu, 0x1C);
        if (!r1c.Ok || r1c.Cc != 0) return (false, "读取失败");
        var w = MbCore(cpu, 0x1D, 0, 0, (uint)ratio);
        return w.Ok && w.Cc == 0 ? (true, "") : (false, "写入失败");
    }

    /// <summary>写单个 P 核的 TVB 温度1/偏移1/温度2/偏移2，需在 State.Gate 内调用：XTU7 按 p1=0,p2=核索引整字，XTU10 按 Tile 分组。</summary>
    private (bool Ok, string Error) WriteSelectedPTvb(int idx, int t1, int o1, int t2, int o2)
    {
        if (idx < 0 || idx >= _pCpus.Count) return (false, "无此 P 核");
        if (IsXtu10Tvb)
        {
            // XTU10 每 CCP/Tile TVB：p2=Tile，第 1 组 p1=0、第 2 组 p1=16
            if (idx >= _pCoreTiles.Length || _pCoreTiles[idx] < 0 || _pCoreTiles[idx] >= 16)
                return (false, "无法获取该核 Tile/CCP 索引");
            byte tile = (byte)_pCoreTiles[idx];
            var (ok1, err1) = WriteTvbGroup(0, tile, t1, o1);
            var (ok2, err2) = WriteTvbGroup(16, tile, t2, o2);
            return ok1 && ok2 ? (true, "") : (false, ok1 ? err2 : err1);
        }
        // XTU7 每核 TVB：0x24/0x25 p1=0, p2=每核数组索引 idx，整字读写并回读校验
        return WriteTvbWord(0, (byte)idx, t1, o1, t2, o2);
    }

    /// <summary>写一个 P 核的倍频/电压/TVB，需在 State.Gate 内调用；IPF 通道跳过不支持的逐核倍频/电压。</summary>
    private (bool Ok, string Error, List<string> Notes) WriteOneP(int idx, int cpu, int ratio, int volt, int ovr, int mode,
        bool applyTvb, int t1, int o1, int t2, int o2)
    {
        bool ok = true;
        string err = "";
        var notes = new List<string>();
        if (!IsXtu10Tvb)
        {
            (ok, err) = WritePcore(cpu, ratio);
            if (ok && volt != _pVoltActive.GetValueOrDefault(idx))
            {
                var r = MsrAccess.WriteCoreVoltageOffset(B!, cpu, volt);
                if (r.Ok) notes.Add($"降压 {volt}mV 已生效");
                else { ok = false; err = $"分核降压失败：{r.Error}"; }
            }
            if (ok && ovr != _pOvrActive.GetValueOrDefault(idx))
            {
                var r = MsrAccess.WriteCoreVoltageField(B!, cpu, VoltTargetMask, MsrAccess.EncodeTargetMv(ovr) << 8);
                if (r.Ok) notes.Add($"Override {ovr}mV 已生效");
                else { ok = false; err = "Override 写入失败"; }
            }
            if (ok && mode != _pModeActive.GetValueOrDefault(idx))
            {
                var r = MsrAccess.WriteCoreVoltageField(B!, cpu, VoltModeMask, (uint)mode << 20);
                if (!r.Ok) { ok = false; err = "Voltage Mode 写入失败"; }
            }
        }
        if (ok && applyTvb)
        {
            var (tvbOk, tvbErr) = WriteSelectedPTvb(idx, t1, o1, t2, o2);
            if (tvbOk) notes.Add("TVB 已应用");
            else { ok = false; err = tvbErr; }
        }
        return (ok, err, notes);
    }

    /// <summary>应用并保存所有 P 核的当前拟议倍频、电压与 TVB（不改 Core Parking）。</summary>
    private async void ApplyAllP()
    {
        if (!IsOcmb || _pCpus.Count == 0) return;
        bool applyTvb = _pTvbSection?.Visibility == Visibility.Visible;
        int t1 = (int)NumVal(_pTemp), o1 = (int)NumVal(_pTRatio);
        int t2 = (int)NumVal(_pTemp2), o2 = (int)NumVal(_pTRatio2);
        var items = new List<(int Idx, int Cpu, int Ratio, int Volt, int Ovr, int Mode)>();
        for (int i = 0; i < _pCpus.Count; i++)
        {
            items.Add((i, _pCpus[i],
                Math.Clamp(_pProposed.TryGetValue(i, out int r) ? r : (int)NumVal(_pRatio), 8, 85),
                _pVoltProposed.TryGetValue(i, out int v) ? v : (int)NumVal(_pOffset),
                _pOvrProposed.TryGetValue(i, out int o) ? o : (int)NumVal(_pOvr),
                _pModeProposed.TryGetValue(i, out int m) ? m : (_pMode.SelectedIndex < 0 ? 0 : _pMode.SelectedIndex)));
        }
        SetStatus($"正在应用并保存所有 P 核（{items.Count} 核）…", true);
        var errors = await RunHw(() =>
        {
            var list = new List<string>();
            lock (State.Gate)
            {
                foreach (var it in items)
                {
                    var (ok, err, _) = WriteOneP(it.Idx, it.Cpu, it.Ratio, it.Volt, it.Ovr, it.Mode, applyTvb, t1, o1, t2, o2);
                    if (!ok) list.Add($"P{it.Idx}:{err}");
                }
                if (list.Count == 0 && !IsXtu10Tvb)
                {
                    var (avxOk, avxErr) = MsrAccess.RewriteAvxWindow(B!);
                    if (!avxOk) list.Add(avxErr ?? "AVX 窗口回写失败");
                }
            }
            return list;
        });
        if (errors.Count == 0)
        {
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "p_count", items.Count, defer: true);
                foreach (var it in items)
                {
                    cfg.Set(OcmbSection, $"p_ratio_{it.Idx}", it.Ratio, defer: true);
                    cfg.Set(OcmbSection, $"p_offset_{it.Idx}", it.Volt, defer: true);
                    cfg.Set(OcmbSection, $"p_ovr_{it.Idx}", it.Ovr, defer: true);
                    cfg.Set(OcmbSection, $"p_mode_{it.Idx}", it.Mode, defer: true);
                    if (applyTvb) cfg.Set(OcmbSection, $"p_tvb_{it.Idx}", $"{t1},{o1},{t2},{o2}", defer: true);
                }
            });
            await RefreshPerCoreAsync();
            SetStatus($"已应用并保存所有 P 核（{items.Count} 核）", true);
        }
        else SetStatus("所有 P 核应用失败：" + string.Join(" / ", errors.Take(3)), false);
    }

    private async void ApplySelectedP()
    {
        if (!IsOcmb || _pCpus.Count == 0) return;
        int idx = _selP, cpu = _pCpus[idx];
        int ratio = Math.Clamp((int)NumVal(_pRatio), 8, 85);
        int volt = (int)NumVal(_pOffset);
        int ovr = (int)NumVal(_pOvr);
        int mode = _pMode.SelectedIndex < 0 ? 0 : _pMode.SelectedIndex;
        bool applyTvb = _pTvbSection?.Visibility == Visibility.Visible;
        int t1 = (int)NumVal(_pTemp), o1 = (int)NumVal(_pTRatio);
        int t2 = (int)NumVal(_pTemp2), o2 = (int)NumVal(_pTRatio2);
        SetStatus($"正在应用 P-Core {idx}…", true);
        var result = await RunHw(() =>
        {
            lock (State.Gate)
            {
                var (ok, err, notes) = WriteOneP(idx, cpu, ratio, volt, ovr, mode, applyTvb, t1, o1, t2, o2);
                // XTU10 Core Parking：独立 CoreParkAction，按 hgs_index 停泊/解除停泊选中 P 核
                if (ok && IsXtu10Tvb && _parkingSupported && _pParking.SelectedIndex >= 0
                    && B is IpfBackend ipf && _pCoreHgs.TryGetValue(idx, out uint hgs))
                {
                    bool wantPark = _pParking.SelectedIndex == 1;
                    uint cur = _pParkingStatus.GetValueOrDefault(idx, IpfBackend.CoreParkUnknown);
                    if (cur == IpfBackend.CoreParkUnknown || (cur == IpfBackend.CoreParked) != wantPark)
                    {
                        var (pkOk, pkErr) = ipf.SetCoreParking(new[] { hgs }, wantPark);
                        if (pkOk) notes.Add(wantPark ? "Core Parking 已停泊" : "Core Parking 已解除");
                        else { ok = false; err = "Core Parking 失败：" + pkErr; }
                    }
                }
                return (Ok: ok, Error: err, Notes: notes);
            }
        });
        if (result.Ok)
        {
            await RefreshPerCoreAsync();
            string done = IsXtu10Tvb
                ? $"P-Core {idx} TVB / Core Parking 应用成功，已自动回读"
                : $"P-Core {idx} 应用成功，已自动读取全部 P 核与 TVB";
            SetStatus(done + (result.Notes.Count > 0 ? "；" + string.Join("；", result.Notes) : ""), true);
        }
        else SetStatus($"P-Core {idx} 应用失败：{result.Error}", false);
    }

    private async void ApplySelectedE()
    {
        if (!IsOcmb || _eCpus.Count == 0) { SetStatus("当前 CPU 没有 E 核", false); return; }
        int idx = _selE, cpu = _eCpus[idx];
        int ratio = Math.Clamp(_eProposed.GetValueOrDefault(idx, (int)NumVal(_eRatio)), 8, 85);
        // E 核倍频与电压偏移都是整簇一致：应用时对整个簇的所有核写入倍频与电压，而不是只写选中核
        int ci = ClusterOfOrdinal(_clusters, idx);
        var (start, count) = ClusterOrdinalRange(_clusters, ci);
        var targets = count > 0
            ? Enumerable.Range(start, count).Select(k => (k, _eCpus[k])).ToList()
            : new List<(int Index, int Cpu)> { (idx, cpu) };
        int volt = (int)NumVal(_eOffset), ovr = (int)NumVal(_eOvr), mode = _eMode.SelectedIndex < 0 ? 0 : _eMode.SelectedIndex;
        SetStatus($"正在应用 E-Core {idx}（整簇 {targets.Count} 核）…", true);
        var result = await RunHw(() =>
        {
            lock (State.Gate)
            {
                var errors = new List<string>();
                foreach (var (i, c) in targets)
                {
                    var (ok, err) = WriteEcore(c, ratio);
                    if (!ok) { errors.Add($"E{i}:{err}"); continue; }
                    if (volt != _eVoltActive.GetValueOrDefault(i))
                    {
                        var r = MsrAccess.WriteCoreVoltageOffset(B!, c, volt);
                        if (!r.Ok) errors.Add($"E{i} 降压失败：{r.Error}");
                    }
                    if (ovr != _eOvrActive.GetValueOrDefault(i))
                    {
                        var r = MsrAccess.WriteCoreVoltageField(B!, c, VoltTargetMask, MsrAccess.EncodeTargetMv(ovr) << 8);
                        if (!r.Ok) errors.Add($"E{i} Override 写入失败");
                    }
                    if (mode != _eModeActive.GetValueOrDefault(i))
                    {
                        var r = MsrAccess.WriteCoreVoltageField(B!, c, VoltModeMask, (uint)mode << 20);
                        if (!r.Ok) errors.Add($"E{i} Voltage Mode 写入失败");
                    }
                }
                if (errors.Count == 0)
                {
                    var (avxOk, avxErr) = MsrAccess.RewriteAvxWindow(B!);
                    if (!avxOk) errors.Add(avxErr ?? "AVX 窗口回写失败");
                }
                return (Ok: errors.Count == 0, Error: errors.Count > 0 ? errors[0] : "", Count: targets.Count);
            }
        });
        if (result.Ok)
        {
            await RefreshPerCoreAsync();
            SetStatus($"E-Core {idx} 应用成功（{result.Count} 核），已自动读取全部 E 核", true);
        }
        else SetStatus($"E-Core {idx} 应用失败：{result.Error}", false);
    }

    /// <summary>应用并保存所有 E 核的当前拟议倍频与电压（按簇一致，不改 Core Parking）。</summary>
    private async void ApplyAllE()
    {
        if (!IsOcmb || _eCpus.Count == 0) { SetStatus("当前 CPU 没有 E 核", false); return; }
        var items = new List<(int Idx, int Cpu, int Ratio, int Volt, int Ovr, int Mode)>();
        for (int i = 0; i < _eCpus.Count; i++)
        {
            items.Add((i, _eCpus[i],
                Math.Clamp(_eProposed.TryGetValue(i, out int r) ? r : (int)NumVal(_eRatio), 8, 85),
                _eVoltProposed.TryGetValue(i, out int v) ? v : (int)NumVal(_eOffset),
                _eOvrProposed.TryGetValue(i, out int o) ? o : (int)NumVal(_eOvr),
                _eModeProposed.TryGetValue(i, out int m) ? m : (_eMode.SelectedIndex < 0 ? 0 : _eMode.SelectedIndex)));
        }
        foreach (var cluster in _clusters)
            if (cluster.Count > 0)
            {
                var lead = items[cluster[0]];
                foreach (int k in cluster)
                    items[k] = (k, items[k].Cpu, lead.Ratio, lead.Volt, lead.Ovr, lead.Mode);
            }
        SetStatus($"正在应用并保存所有 E 核（{items.Count} 核）…", true);
        var errors = await RunHw(() =>
        {
            var list = new List<string>();
            lock (State.Gate)
            {
                if (!IsXtu10Tvb)
                {
                    foreach (var it in items)
                    {
                        var (ok, err) = WriteEcore(it.Cpu, it.Ratio);
                        if (!ok) { list.Add($"E{it.Idx}:{err}"); continue; }
                        if (it.Volt != _eVoltActive.GetValueOrDefault(it.Idx))
                        {
                            var r = MsrAccess.WriteCoreVoltageOffset(B!, it.Cpu, it.Volt);
                            if (!r.Ok) list.Add($"E{it.Idx} 降压失败：{r.Error}");
                        }
                        if (it.Ovr != _eOvrActive.GetValueOrDefault(it.Idx))
                        {
                            var r = MsrAccess.WriteCoreVoltageField(B!, it.Cpu, VoltTargetMask, MsrAccess.EncodeTargetMv(it.Ovr) << 8);
                            if (!r.Ok) list.Add($"E{it.Idx} Override 写入失败");
                        }
                        if (it.Mode != _eModeActive.GetValueOrDefault(it.Idx))
                        {
                            var r = MsrAccess.WriteCoreVoltageField(B!, it.Cpu, VoltModeMask, (uint)it.Mode << 20);
                            if (!r.Ok) list.Add($"E{it.Idx} Voltage Mode 写入失败");
                        }
                    }
                    if (list.Count == 0)
                    {
                        var (avxOk, avxErr) = MsrAccess.RewriteAvxWindow(B!);
                        if (!avxOk) list.Add(avxErr ?? "AVX 窗口回写失败");
                    }
                }
            }
            return list;
        });
        if (errors.Count == 0)
        {
            SaveOcmbConfig(cfg =>
            {
                cfg.Set(OcmbSection, "e_count", items.Count, defer: true);
                foreach (var it in items)
                {
                    cfg.Set(OcmbSection, $"e_ratio_{it.Idx}", it.Ratio, defer: true);
                    cfg.Set(OcmbSection, $"e_offset_{it.Idx}", it.Volt, defer: true);
                    cfg.Set(OcmbSection, $"e_ovr_{it.Idx}", it.Ovr, defer: true);
                    cfg.Set(OcmbSection, $"e_mode_{it.Idx}", it.Mode, defer: true);
                }
            });
            await RefreshPerCoreAsync();
            SetStatus($"已应用并保存所有 E 核（{items.Count} 核）", true);
        }
        else SetStatus("所有 E 核应用失败：" + string.Join(" / ", errors.Take(3)), false);
    }

    // ---------------- 内存 SPD / XMP ----------------

    private void memSlot_Select(int index) => _memSlot.SelectedIndex = index;

    private static ushort XmpCrc16(IReadOnlyList<byte> data)
    {
        int num = 0;
        for (int i = 0; i < Math.Min(62, data.Count); i++)
        {
            num ^= data[i] << 8;
            for (int b = 0; b < 8; b++)
                num = (num & 0x8000) != 0 ? ((num << 1) ^ 0x1021) & 0xFFFF : (num << 1) & 0xFFFF;
        }
        return (ushort)(num & 0xFFFF);
    }

    private async Task RefreshMemory()
    {
        var b = B;
        if (b is null || !b.IsOcmb || b is not Iocbios2Backend xb)
        {
            _spdInfo.Text = Loc.Tr("当前通道不支持 SPD/XMP 读取");
            _xmpHex.Text = "";
            return;
        }
        try
        {
            int slot = _memSlot.SelectedIndex >= 0 ? _memSlot.SelectedIndex : 0;
            int profile = _memProfile.SelectedIndex >= 0 ? _memProfile.SelectedIndex : 0;
            var read = await RunHw(() =>
            {
                // SPD IOCTL 不占用 MSR 0x150 通道，不放在 State.Gate 里，避免阻塞采样线程；
                // 只有内存时序 0x1E 命令逐条持锁。
                var res = xb.ReadSpd(slot);
                var rt = new List<string>();
                for (int p1 = 0; p1 < 8; p1++)
                {
                    (bool Ok, uint Word, byte Cc) r;
                    lock (State.Gate) r = Mb(0x1E, (byte)p1);
                    if (r.Ok && r.Cc == 0) rt.Add("可编辑");
                    else if (r.Ok && r.Cc == 10) rt.Add("不支持");
                }
                return (Spd: res?.Spd, Valid: res?.Valid, Rt: rt);
            });
            byte[]? spd = read.Spd;
            byte[]? valid = read.Valid;
            if (spd is null || valid is null)
            {
                _spdInfo.Text = Loc.Pick($"槽位 {slot}：未读到 SPD", $"Slot {slot}: no SPD found");
                _xmpHex.Text = "";
                return;
            }
            int count = valid.Count(x => x != 0);
            byte flags = spd.Length > 643 ? spd[643] : (byte)0;
            int start = 704 + profile * 64;
            byte[] data = spd.Length >= start + 64 ? spd[start..(start + 64)] : Array.Empty<byte>();
            string profiles = string.Join(",", Enumerable.Range(0, 4).Where(i => (flags & (1 << i)) != 0).Select(i => (i + 1).ToString()));
            string rtText = read.Rt.Count > 0 ? $"{read.Rt.Count(x => x == "可编辑")}/{read.Rt.Count}" : "--";
            _spdInfo.Text = Loc.Pick(
                $"SPD 有效字节={count}  XMP profiles: {(profiles.Length > 0 ? profiles : "无")}  实时时序: {rtText} 组可编辑",
                $"SPD valid bytes={count}  XMP profiles: {(profiles.Length > 0 ? profiles : "none")}  Real-time timings: {rtText} editable");
            _xmpHex.Text = string.Join(" ", data.Select(x => x.ToString("X2")));
        }
        catch (Exception ex) { _spdInfo.Text = ex.Message; }
    }

    private async void ApplyXmp()
    {
        if (B is not Iocbios2Backend xb) { SetStatus("当前通道不支持 XMP 写入", false); return; }
        var parts = _xmpHex.Text.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bytes = new List<byte>();
        try
        {
            foreach (var p in parts) bytes.Add(Convert.ToByte(p, 16));
        }
        catch { SetStatus("XMP 十六进制格式错误", false); return; }
        if (bytes.Count != 64) { SetStatus($"XMP 必须正好 64 字节（当前 {bytes.Count}）", false); return; }
        ushort crc = XmpCrc16(bytes);
        bytes[62] = (byte)(crc & 0xFF);
        bytes[63] = (byte)(crc >> 8);
        int slot = _memSlot.SelectedIndex >= 0 ? _memSlot.SelectedIndex : 0;
        int profile = _memProfile.SelectedIndex >= 0 ? _memProfile.SelectedIndex : 0;
        byte[] payload = bytes.ToArray();
        SetStatus($"正在写入 XMP（slot={slot}, profile={profile + 1}）…", true);
        bool ok = await RunHw(() => { lock (State.Gate) return xb.WriteXmp(slot, profile, payload); });
        SetStatus($"XMP 写入{(ok ? "成功" : "失败")}（槽位 {slot}，配置 {profile + 1}）", ok);
        if (ok) await RefreshMemory();
    }
}