using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.Core.Sampling;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace CoVolt.WinUI.Views;

/// <summary>概览页：Hero + Win11 设置风格摘要卡片（处理器含实时指标 / 内存 / 图形卡）+ 功耗限制 / 电压偏移 / 设备信息 / 运行环境。</summary>
public sealed class OverviewPage : PageBase
{
    private readonly Image _heroLogo = new() { Height = 46, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _heroLogoBacking = new()
    {
        CornerRadius = new CornerRadius(0), Padding = new Thickness(0),
        Margin = new Thickness(0, 0, 16, 0),
    };
    private readonly TextBlock _heroTitle = Ui.T("Co-Volt 调校面板", 20, semi: true, wrap: false);
    private readonly TextBlock _heroSub = Ui.Muted("正在读取设备信息…", 13);

    private TextBlock _vLoad = null!, _vP = null!, _vE = null!, _vMax = null!, _vTemp = null!, _vPkg = null!;
    private FrameworkElement _cellE = null!;
    private TextBlock _vPl1 = null!, _vPl2 = null!, _vPl4 = null!, _vTau = null!, _vLimit = null!, _vLock = null!;
    private TextBlock _vMPl1 = null!, _vMPl2 = null!, _vMTau = null!, _vMStatus = null!;
    private Border _uvCard = null!;
    private TextBlock _vUv0 = null!, _vUv1 = null!, _vUv2 = null!, _vUv3 = null!, _vUv4 = null!, _vUv5 = null!;
    private TextBlock _vVid = null!;
    private FrameworkElement _rowUvE = null!;
    private TextBlock _dModel = null!, _dCpu = null!, _dBoard = null!, _dBios = null!, _dMc = null!, _dMem = null!;
    private TextBlock _hwAce = null!;
    private TextBlock _sumCpu = null!, _sumCpuSub = null!, _sumRam = null!, _sumRamSub = null!;
    private readonly Image _cpuBadge = new()
    {
        Width = 72, Height = 72,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
        // 在上半区（标题/型号/副标题 + 分割线之间）垂直居中，同时保持右端与分割线右对齐
        Margin = new Thickness(0, -4, 0, 0),
        Visibility = Visibility.Collapsed,
    };
    private TextBlock _sumGpu = null!, _sumGpuSub = null!;
    private Sample? _lastSample;
    private string? _badgeRel;

    public OverviewPage() : this(App.State!) { }

    public OverviewPage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        BuildUi(root);
        Content = Ui.ScrollPage(root);
    }

    private void BuildUi(StackPanel root)
    {
        // ===== Hero =====
        var heroGrid = new Grid { ColumnSpacing = 0 };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _heroLogoBacking.Child = _heroLogo;
        heroGrid.Children.Add(_heroLogoBacking);
        var heroText = Ui.V(2);
        heroText.Children.Add(_heroTitle);
        heroText.Children.Add(_heroSub);
        Grid.SetColumn(heroText, 1);
        heroGrid.Children.Add(heroText);
        root.Children.Add(Ui.CardEl(heroGrid, new Thickness(20, 16, 20, 16)));

        // ===== Win11 设置风格摘要卡片：处理器（含 CPU 实时指标） / 内存 / 图形卡 =====
        var summary = new AdaptiveTileGrid(246, 3, Ui.CardGap);
        summary.Add(BuildProcessorCard());
        summary.Add(SummaryCard(RamIcon(), "内存", out _sumRam, out _sumRamSub));
        summary.Add(SummaryCard(GpuIcon(), "图形卡", out _sumGpu, out _sumGpuSub));
        summary.Margin = new Thickness(0, 0, 0, Ui.CardGap);
        root.Children.Add(summary);


        // ===== 第二行两卡：功耗限制 / 电压偏移（与处理器卡片同款标题 + 三列指标网格样式） =====
        var cards = new Grid { ColumnSpacing = Ui.CardGap, Margin = new Thickness(0, 0, 0, Ui.CardGap) };
        var plCard = ProcessorStyleCard("功耗限制", "\uE9D2", out var plBody);
        var plMetrics = new AdaptiveTileGrid(82, 3, 8);
        plMetrics.Add(MetricCell("MSR PL1", out _vPl1));
        plMetrics.Add(MetricCell("MSR PL2", out _vPl2));
        plMetrics.Add(MetricCell("MSR PL4", out _vPl4));
        plMetrics.Add(MetricCell("MSR Tau", out _vTau));
        plMetrics.Add(MetricCell(Loc.Pick("限制原因", "Limit reason"), out _vLimit));
        plMetrics.Add(MetricCell(Loc.Pick("锁定状态", "Lock"), out _vLock));
        plMetrics.Add(MetricCell("MMIO PL1", out _vMPl1));
        plMetrics.Add(MetricCell("MMIO PL2", out _vMPl2));
        plMetrics.Add(MetricCell("MMIO Tau", out _vMTau));
        plBody.Children.Add(plMetrics);
        _vMStatus = Ui.Muted("", 11.5);
        _vMStatus.Margin = new Thickness(0, 8, 0, 0);
        plBody.Children.Add(_vMStatus);
        plBody.Children.Add(Ui.Muted("注：大多数平台是 MSR 与 MMIO 两者取其低值运行。", 11.5));

        _uvCard = ProcessorStyleCard(Loc.Pick("电压偏移", "Voltage Offset"), "\uE945", out var uvBody);
        var uvMetrics = new AdaptiveTileGrid(82, 3, 8);
        uvMetrics.Add(MetricCell(Loc.Pick("核心", "Core"), out _vUv0));
        uvMetrics.Add(MetricCell(Loc.Pick("核显", "GT"), out _vUv1));
        uvMetrics.Add(MetricCell("Ring", out _vUv2));
        uvMetrics.Add(MetricCell(Loc.Pick("系统代理", "SA"), out _vUv3));
        uvMetrics.Add(MetricCell(Loc.Pick("非片", "Unslice"), out _vUv4));
        _rowUvE = MetricCell(Loc.Pick("E缓", "E-Cache"), out _vUv5);
        uvMetrics.Add(_rowUvE);
        uvMetrics.Add(MetricCell(Loc.Pick("核心 VID", "Core VID"), out _vVid));
        uvBody.Children.Add(uvMetrics);

        cards.Children.Add(plCard);
        cards.Children.Add(_uvCard);
        Ui.ResponsiveColumns(cards, 760,
            (plCard, 0, 1, 0, 1), (_uvCard, 1, 1, 0, 1));
        root.Children.Add(cards);


        // ===== 设备信息 =====
        var devCard = Ui.Card("设备信息", out var devBody, glyph: "\uE946");
        var devGrid = new Grid { ColumnSpacing = 18, RowSpacing = 4 };
        var cells = new List<(UIElement, int, int, int, int)>();
        void DevCell(string name, out TextBlock val, int row, int col)
        {
            var g = Ui.ValueRow(name, out val, 52);
            cells.Add((g, col, 1, row, 1));
            Grid.SetRow(g, row); Grid.SetColumn(g, col);
            devGrid.Children.Add(g);
        }
        DevCell("型号", out _dModel, 0, 0);
        DevCell("CPU", out _dCpu, 0, 1);
        DevCell("主板", out _dBoard, 0, 2);
        DevCell("BIOS", out _dBios, 1, 0);
        DevCell("微码", out _dMc, 1, 1);
        DevCell("内存", out _dMem, 1, 2);
        // 与下方「运行环境」卡片一样，底部不额外留出 ValueRow 行高造成的空白，使上下边距对称
        devGrid.Margin = new Thickness(0, 0, 0, -6);
        devBody.Children.Add(devGrid);
        Ui.ResponsiveColumns(devGrid, 680, cells.ToArray());
        root.Children.Add(devCard);


        // ===== 运行环境 =====
        var hwCard = Ui.Card("运行环境", out var hwBody, glyph: "\uE7BA");
        _hwAce = Ui.T("第三方安全模块: --", 13);
        hwBody.Children.Add(_hwAce);
        root.Children.Add(hwCard);
    }

    private Border BuildProcessorCard()
    {
        var sp = Ui.V(0);
        // 顶部左侧放标题/型号/副标题，右侧放 CPU 官方徽章（Auto 列，无徽章时不占位）
        var top = new Grid { ColumnSpacing = 8, MinHeight = 80 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = Ui.V(0);
        var head = Ui.H(8);
        head.Children.Add(new FontIcon
        {
            Glyph = "\uE9D9",
            FontSize = 14,
            Foreground = Ui.B("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        head.Children.Add(Ui.T("处理器", 12, "TextSecondaryBrush", wrap: false));
        left.Children.Add(head);

        _sumCpu = Ui.T("--", 20, "TextPrimaryBrush", semi: true);
        _sumCpu.LineHeight = 26;
        _sumCpu.Margin = new Thickness(0, 4, 0, 0);
        left.Children.Add(_sumCpu);

        _sumCpuSub = Ui.T("--", 12, "TextSecondaryBrush");
        _sumCpuSub.LineHeight = 17;
        _sumCpuSub.Margin = new Thickness(0, 2, 0, 0);
        left.Children.Add(_sumCpuSub);
        top.Children.Add(left);
        Grid.SetColumn(_cpuBadge, 1);
        top.Children.Add(_cpuBadge);
        sp.Children.Add(top);

        sp.Children.Add(new Border
        {
            Height = 1,
            Background = Ui.B("DividerBrush"),
            Margin = new Thickness(0, 2, 0, 8),
        });

        var metrics = new AdaptiveTileGrid(82, 3, 8);
        metrics.Add(MetricCell(Loc.Pick("最高频率", "Max freq"), out _vMax));
        metrics.Add(MetricCell(Loc.Pick("性能核平均", "P-core avg"), out _vP));
        _cellE = MetricCell(Loc.Pick("能效核平均", "E-core avg"), out _vE);
        metrics.Add(_cellE);
        metrics.Add(MetricCell(Loc.Pick("利用率", "Utilization"), out _vLoad));
        metrics.Add(MetricCell(Loc.Pick("封装温度", "Pkg temp"), out _vTemp));
        metrics.Add(MetricCell(Loc.Pick("封装功耗", "Pkg power"), out _vPkg));
        sp.Children.Add(metrics);

        var card = Ui.CardEl(sp, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0);
        card.MinHeight = 138;
        return card;
    }

    private static StackPanel MetricCell(string label, out TextBlock value)
    {
        var sp = new StackPanel { Spacing = 2 };
        sp.Children.Add(Ui.T(label, 11.5, "TextSecondaryBrush", wrap: false));
        value = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
        sp.Children.Add(value);
        return sp;
    }

    /// <summary>与处理器卡片一致的卡片样式：图标 + 次要色标题 + 分隔线 + 三列指标网格。</summary>
    private static Border ProcessorStyleCard(string title, string glyph, out StackPanel body)
    {
        var sp = Ui.V(0);
        var head = Ui.H(8);
        head.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Foreground = Ui.B("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        head.Children.Add(Ui.T(title, 12.5, "TextSecondaryBrush", wrap: false));
        sp.Children.Add(head);
        sp.Children.Add(new Border
        {
            Height = 1,
            Background = Ui.B("DividerBrush"),
            Margin = new Thickness(0, 10, 0, 8),
        });
        body = Ui.V(0);
        sp.Children.Add(body);
        var card = Ui.CardEl(sp, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0);
        card.MinHeight = 138;
        return card;
    }

    private static FrameworkElement SummaryIconHost(FrameworkElement icon)
    {
        var host = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(icon);
        return host;
    }

    // Win11 风格线条图标：内存条（DIMM 外形 + 三颗颗粒 + 底部金手指/缺口）与独立显卡（挡板 + 卡身 + 风扇）。
    private static FrameworkElement RamIcon()
    {
        return StrokeIcon(
            // 内存条外壳
            "M 2.6,4.2 H 13.4 A 1,1 0 0 1 14.4,5.2 V 10.0 A 1,1 0 0 1 13.4,11.0 H 2.6 A 1,1 0 0 1 1.6,10.0 V 5.2 A 1,1 0 0 1 2.6,4.2 Z",
            // 三颗内存颗粒
            "M 3.1,5.9 H 5.3 V 8.1 H 3.1 Z",
            "M 6.85,5.9 H 9.15 V 8.1 H 6.85 Z",
            "M 10.7,5.9 H 12.9 V 8.1 H 10.7 Z",
            // 底部金手指与中间缺口
            "M 2.9,11.0 V 13.0 M 4.3,11.0 V 13.0 M 5.7,11.0 V 13.0 M 7.1,11.0 V 13.0 M 8.9,11.0 V 13.0 M 10.3,11.0 V 13.0 M 11.7,11.0 V 13.0 M 13.1,11.0 V 13.0");
    }

    private static FrameworkElement GpuIcon()
    {
        return StrokeIcon(
            // 左侧 PCI 挡板（带上、下折边）
            "M 2.9,2.5 H 1.6 V 13.5 H 2.9",
            // 显卡主体
            "M 4.1,4.2 H 13.6 A 1,1 0 0 1 14.6,5.2 V 10.4 A 1,1 0 0 1 13.6,11.4 H 4.1 A 1,1 0 0 1 3.1,10.4 V 5.2 A 1,1 0 0 1 4.1,4.2 Z",
            // 风扇外圈与轴心
            "M 8.9,6.1 A 2,2 0 1 1 8.9,10.1 A 2,2 0 1 1 8.9,6.1 Z",
            "M 8.9,7.55 A .55,.55 0 1 1 8.9,8.65 A .55,.55 0 1 1 8.9,7.55 Z",
            // 底部 PCIe 金手指
            "M 4.9,11.4 V 12.7 M 6.7,11.4 V 12.7 M 8.5,11.4 V 12.7");
    }

    private static FrameworkElement StrokeIcon(params string[] paths)
    {
        var canvas = new Canvas { Width = 16, Height = 16 };
        foreach (string data in paths)
        {
            var shape = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load(
                $"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}'/>");
            shape.Stroke = Ui.B("TextSecondaryBrush");
            shape.StrokeThickness = 1.1;
            shape.StrokeLineJoin = PenLineJoin.Round;
            shape.StrokeStartLineCap = PenLineCap.Round;
            shape.StrokeEndLineCap = PenLineCap.Round;
            shape.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            canvas.Children.Add(shape);
        }
        return SummaryIconHost(canvas);
    }

    private static Border SummaryCard(FrameworkElement icon, string label, out TextBlock value, out TextBlock sub)
    {
        var sp = Ui.V(0);
        var head = Ui.H(8);
        head.Children.Add(icon);
        head.Children.Add(Ui.T(label, 12.5, "TextSecondaryBrush", wrap: false));
        sp.Children.Add(head);

        value = Ui.T("--", 20, "TextPrimaryBrush", semi: true);
        value.LineHeight = 26;
        value.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(value);

        sub = Ui.T("--", 12, "TextSecondaryBrush");
        sub.LineHeight = 17;
        sub.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(sub);

        var card = Ui.CardEl(sp, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0);
        card.MinHeight = 138;
        return card;
    }

    public override void OnShow() => RefreshAll();
    public override void OnBackendChanged() => RefreshAll();
    public override void OnConfigReloaded() => RefreshAll();
    public override void OnMachineReady() => RefreshAll();

    private void RefreshAll()
    {
        UpdateMachineInfo();
        UpdateAce();
        ApplyVisibility();
        RefreshHardware();
        if (_lastSample is not null) UpdateSample(_lastSample);
    }

    private void ApplyVisibility()
    {
        bool hasE = State.HasEcores;
        _cellE.Visibility = hasE ? Visibility.Visible : Visibility.Collapsed;
        _rowUvE.Visibility = hasE ? Visibility.Visible : Visibility.Collapsed;
        _uvCard.Visibility = State.FivrVisible ? Visibility.Visible : Visibility.Collapsed;
        State.UpdateGpuPresence();
    }

    private void UpdateMachineInfo()
    {
        var m = State.Machine;
        ImageSource? logo = null;
        if (!string.IsNullOrEmpty(State.BrandLogoRel)) logo = Ui.LoadImage(State.BrandLogoRel, 46);
        logo ??= Ui.LoadImage("CoVolt.png", 46);
        _heroLogo.Source = logo;
        _heroLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        _ = Ui.ApplyLogoBackingAsync(_heroLogoBacking, State.BrandLogoRel);
        _heroTitle.Text = State.HeroTitle;

        string cpu = State.CpuName;
        string arch = State.Arch == "amd" ? "AMD" : State.Generation >= 12
            ? Loc.Pick($"{State.Generation} 代 {State.ArchLabel}", $"{Loc.Ordinal(State.Generation)} Gen {State.ArchLabel}")
            : State.ArchLabel;
        var parts = new List<string>();
        // Hero 副标题保留原厂完整 CPU 名称；仅处理器摘要卡片显示纯型号
        string cpuDisplay = cpu;
        if (cpuDisplay.Length > 0) parts.Add(cpuDisplay);
        if (arch.Length > 0) parts.Add(arch);
        int cores = int.TryParse(m["cores"], out int c) ? c : 0;
        int threads = int.TryParse(m["threads"], out int t) ? t : 0;
        parts.Add($"{cores}C/{threads}T");
        _heroSub.Text = string.Join(" · ", parts);

        if (!m.All.Any() || m.All.All(kv => string.IsNullOrEmpty(kv.Value)))
        {
            _dModel.Text = "--"; _dBios.Text = "--"; _dMem.Text = "--";
        }
        else
        {
            _dModel.Text = State.FullModel.Length > 0 ? State.FullModel : "--";
            _dBios.Text = m["bios"].Length > 0 ? m["bios"] : "--";
            string mem = m["mem_total"];
            _dMem.Text = mem.Length > 0 ? $"{mem} GB" : "--";
        }
        _dCpu.Text = cpu.Length > 0 ? cpu : "--";
        _dBoard.Text = m["board_product"].Length > 0 ? m["board_product"] : (m["board"].Length > 0 ? m["board"] : "--");
        _dMc.Text = State.MicrocodeText;

        // Win11 设置风格摘要卡片
        string shortCpuName = Ui.CleanCpuName(cpu);
        _sumCpu.Text = shortCpuName.Length > 0 ? shortCpuName : "--";
        string? badgeRel = CpuBadgeResolver.Resolve(cpu);
        if (badgeRel != _badgeRel)
        {
            _badgeRel = badgeRel;
            _cpuBadge.Source = badgeRel is null ? null : Ui.LoadImage(badgeRel, 72);
        }
        _cpuBadge.Visibility = _cpuBadge.Source is null ? Visibility.Collapsed : Visibility.Visible;
        var cpuSub = new List<string>();
        if (cores > 0 || threads > 0)
            cpuSub.Add(Loc.Pick($"{cores} 核 / {threads} 线程", $"{cores} cores / {threads} threads"));
        if (arch.Length > 0) cpuSub.Add(arch);
        _sumCpuSub.Text = cpuSub.Count > 0 ? string.Join(" · ", cpuSub) : "--";

        string memTotal = m["mem_total"];
        _sumRam.Text = memTotal.Length > 0 ? $"{memTotal} GB" : "--";
        var sticks = m["mem_list"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (sticks.Length == 0)
            sticks = m["mem_text"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ramSub = new List<string>();
        string memSpeed = m["mem_speed"];
        if (memSpeed.Length > 0)
            ramSub.Add(Loc.Pick($"速度 {memSpeed} MT/秒", $"Speed {memSpeed} MT/s"));
        if (sticks.Length > 0)
            ramSub.Add(Loc.Pick($"{sticks.Length} 根", $"{sticks.Length} stick{(sticks.Length == 1 ? "" : "s")}"));
        _sumRamSub.Text = ramSub.Count > 0 ? string.Join(" · ", ramSub) : "--";

        var gpus = m["gpu"].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (gpus.Length == 0)
        {
            _sumGpu.Text = "--";
            _sumGpuSub.Text = "--";
        }
        else if (gpus.Length == 1)
        {
            _sumGpu.Text = gpus[0];
            _sumGpuSub.Text = Loc.Pick("图形处理器", "Graphics processor");
        }
        else
        {
            _sumGpu.Text = Loc.Pick($"{gpus.Length} 个 GPU", $"{gpus.Length} GPUs");
            _sumGpuSub.Text = string.Join(" + ", gpus);
        }
    }

    private void UpdateAce()
    {
        bool ace = State.AceRunning;
        try { ace = ace || CoVolt.Core.BackendFactory.IsAceRunning(); } catch { }
        _hwAce.Text = "第三方安全模块: " + (ace ? "运行中（内核驱动通道可能受影响）" : "未检测到");
        _hwAce.Foreground = Ui.B(ace ? "WarnBrush" : "TextPrimaryBrush");
    }

    private void RefreshHardware()
    {
        var b = State.Backend;
        if (b is null)
        {
            _vPl1.Text = _vPl2.Text = _vPl4.Text = _vTau.Text = _vLimit.Text = _vLock.Text = "--";
            _vMPl1.Text = _vMPl2.Text = _vMTau.Text = "--";
            _vMStatus.Text = "驱动未连接";
            _vUv0.Text = _vUv1.Text = _vUv2.Text = _vUv3.Text = _vUv4.Text = _vUv5.Text = _vVid.Text = "--";
            return;
        }
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            b = State.Backend;
            var pl = MsrAccess.ReadPowerLimit(b);
            if (pl is not null)
            {
                _vPl1.Text = $"{pl.Value.Pl1:F2} W";
                _vPl2.Text = $"{pl.Value.Pl2:F2} W";
                _vTau.Text = $"{pl.Value.Tau1:F2}/{pl.Value.Tau2:F2} s";
                _vLock.Text = pl.Value.Locked ? "已锁定（bit63）" : "未锁定";
                _vLock.Foreground = Ui.B(pl.Value.Locked ? "BadBrush" : "GoodBrush");
            }
            else _vPl1.Text = _vPl2.Text = _vTau.Text = _vLock.Text = "--";
            var pl4 = MsrAccess.ReadPl4(b);
            _vPl4.Text = pl4.Supported ? $"{pl4.Watts:F2} W" : "--";

            if (!State.InpOut.IsOpen)
            {
                _vMPl1.Text = _vMPl2.Text = _vMTau.Text = "--";
                _vMStatus.Text = "开启 InpOutX64 后可读取 MMIO";
            }
            else
            {
                var mpl = MsrAccess.ReadMmioPowerLimit(State.InpOut, b);
                if (mpl is not null)
                {
                    _vMPl1.Text = $"{mpl.Value.Pl1:F2} W";
                    _vMPl2.Text = $"{mpl.Value.Pl2:F2} W";
                    _vMTau.Text = $"{mpl.Value.Tau1:F2}/{mpl.Value.Tau2:F2} s";
                    _vMStatus.Text = mpl.Value.Locked ? "已锁定" : "";
                }
                else
                {
                    _vMPl1.Text = _vMPl2.Text = _vMTau.Text = "--";
                    _vMStatus.Text = "MMIO 读取失败（地址受保护或不支持）";
                }
            }

            if (State.FivrVisible)
            {
                SetOffsetLabel(_vUv0, MsrAccess.ReadFivr(b, 0));
                SetOffsetLabel(_vUv1, MsrAccess.ReadFivr(b, 1));
                SetOffsetLabel(_vUv2, MsrAccess.ReadFivr(b, 2));
                SetOffsetLabel(_vUv3, MsrAccess.ReadFivr(b, 3));
                SetOffsetLabel(_vUv4, MsrAccess.ReadFivr(b, 4));
                SetOffsetLabel(_vUv5, MsrAccess.ReadFivr(b, 5));
                _vVid.Text = $"{MsrAccess.ReadVoltage(b):F3} V";
            }
        }
    }

    private static void SetOffsetLabel(TextBlock label, int? value)
    {
        if (value is null) { label.Text = "--"; label.Foreground = Ui.B("TextPrimaryBrush"); return; }
        label.Text = value > 0 ? $"+{value} mV" : $"{value} mV";
        label.Foreground = Ui.B(value > 0 ? "WarnBrush" : value < 0 ? "AccentTextBrush" : "TextPrimaryBrush");
    }

    public override void OnSample(Sample sample)
    {
        _lastSample = sample;
        UpdateSample(sample);
    }

    private string LimitReasonText(ulong bits, int maxItems)
    {
        var names = LimitReasons.Names(bits, LimitDomain.Core, State.Generation, State.Arch)
            .Select(n => Loc.Tr(n)).ToList();
        if (names.Count == 0) return Loc.Pick("无", "None");
        if (names.Count > maxItems) return string.Join(" / ", names.Take(maxItems)) + Loc.Pick(" 等", " etc.");
        return string.Join(" / ", names);
    }

    private void UpdateSample(Sample sample)
    {
        double maxAll = 0.0, sumP = 0, sumE = 0, loadSum = 0;
        int nP = 0, nE = 0;
        foreach (var core in sample.Cores)
        {
            if (core.Mhz > maxAll) maxAll = core.Mhz;
            loadSum += core.Load;
            if (core.IsP) { sumP += core.Mhz; nP++; }
            else { sumE += core.Mhz; nE++; }
        }
        _vLoad.Text = $"{(sample.Cores.Count > 0 ? loadSum / sample.Cores.Count : 0):F1} %";
        _vP.Text = nP > 0 ? $"{sumP / nP:F0} MHz" : "--";
        _vE.Text = nE > 0 ? $"{sumE / nE:F0} MHz" : "--";
        _vMax.Text = maxAll > 0 ? $"{maxAll:F0} MHz" : "--";
        _vTemp.Text = sample.PkgTempC > 0 ? $"{sample.PkgTempC} °C" : "--";
        _vTemp.Foreground = Ui.B(sample.PkgTempC > 90 ? "BadBrush" : sample.PkgTempC >= 70 ? "WarnBrush" : "GoodBrush");
        _vPkg.Text = $"{sample.PkgPowerW:F1} W";
        // 核心 VID 随采样实时刷新（与电压偏移页当前值同源，取 PERF_STATUS 解码电压）
        if (State.FivrVisible && State.HasBackend)
            _vVid.Text = $"{sample.VoltageV:F3} V";

        ulong rawLimit = sample.LimitReasons;
        ulong statusLimit = LimitReasons.Status(rawLimit);
        ulong histLimit = LimitReasons.Log(rawLimit);
        string reason = LimitReasonText(statusLimit, 2);
        _vLimit.Text = reason;
        _vLimit.Foreground = Ui.B(statusLimit == 0 ? "GoodBrush" : "BadBrush");
        string tip = Loc.Pick(
            "正在触发: " + LimitReasonText(statusLimit, 99)
            + "\n触发过: " + LimitReasonText(histLimit, 99)
            + $"\n原始值: 0x{rawLimit:X}"
            + "\n（红色只在当前正在触发时显示，历史触发位可在“限制原因”窗口清除）",
            "Active: " + LimitReasonText(statusLimit, 99)
            + "\nLogged: " + LimitReasonText(histLimit, 99)
            + $"\nRaw: 0x{rawLimit:X}"
            + "\n(Red only reflects active status bits; logged bits can be cleared in the Limit Reasons dialog)");
        ToolTipService.SetToolTip(_vLimit, tip);
    }
}
