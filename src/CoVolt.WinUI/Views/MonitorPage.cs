using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.Core.Sampling;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Views;

/// <summary>CPU 监测页：表格模式（传感器 当前 / 最低 / 最高 + 限流原因统计表）。</summary>
public sealed class MonitorPage : PageBase
{
    private sealed class SensorRow
    {
        public TextBlock Current = null!, Min = null!, Max = null!;
    }

    private sealed class LimitRow
    {
        public string Key = "", Reason = "";
        public int Bit;
        public TextBlock Count = null!, Last = null!, Active = null!;
    }

    private readonly Dictionary<string, SensorRow> _rows = new();
    private readonly Dictionary<string, (double Min, double Max)> _stats = new();
    private readonly List<(string Key, int Cpu)> _clockRows = new();
    private readonly List<LimitRow> _limitRows = new();
    private readonly StackPanel _sensorPanel = Ui.V(1);
    private readonly StackPanel _clockPanel = Ui.V(1);
    private readonly StackPanel _limitPanel = Ui.V(2);
    private readonly TextBlock _limitNote = Ui.Muted("", 12);
    private readonly TextBlock _bclkHint = Ui.Muted(
        "不开启InpOutX64驱动时，显示的是外频的推测值，如需真实数值请打开InpOutX64驱动刷新重新读取", 11.5);
    private readonly TextBlock _status = Ui.Muted("", 12);
    private readonly TextBlock _sensorsNote = Ui.Muted("当前平台不支持 Intel MSR 传感器（APERF/MPERF、0x198、0x19C 等）；下表中无法读取的项目显示“--”。", 12);
    private TextBlock? _clockWait;
    private int _ticks;
    private string _limitKey = "";
    private bool _clockBuilt;

    private const double ColCurrent = 132;
    private const double ColMin = 104;
    private const double ColMax = 104;

    public MonitorPage() : this(App.State!) { }

    public MonitorPage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("CPU 监测"));
        _sensorsNote.Visibility = Visibility.Collapsed;
        root.Children.Add(_sensorsNote);

        // ===== 传感器表 =====
        var sensorCard = Ui.Card("CPU 传感器（当前 / 最低 / 最高）", out var sensorBody);
        var tools = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6, Margin = new Thickness(0, 0, 0, 4) };
        tools.Children.Add(Ui.Btn("清零最低/最高", (_, _) => ClearMinMax()));
        tools.Children.Add(Ui.Btn("刷新", (_, _) =>
        {
            bool ok = State.RefreshBclkNow();
            _bclkHint.Visibility = State.InpOut.IsOpen ? Visibility.Collapsed : Visibility.Visible;
            if (ok)
            {
                UpdateDynamic("bclk_cpu", State.BclkMhz, v => $"{v:F1} MHz");
                UpdateDynamic("bclk_soc", State.BclkMhz, v => $"{v:F1} MHz");
                Ui.SetStatus(_status, Loc.Pick("已重新读取外频并更新缓存", "BCLK re-read and cache updated"), true);
            }
            else Ui.SetStatus(_status, Loc.Tr("InpOutX64 未开启，当前显示的是外频推测值；请打开 InpOutX64 驱动后刷新重新读取"), false);
        }));
        sensorBody.Children.Add(tools);
        sensorBody.Children.Add(BuildSensorHeader());
        BuildSensors();
        sensorBody.Children.Add(_sensorPanel);
        sensorBody.Children.Add(_status);
        root.Children.Add(sensorCard);

        // ===== 限流原因统计表 =====
        var limActions = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 6 };
        limActions.Children.Add(Ui.Btn("限制原因窗口", async (_, _) => await Dialogs.ShowLimitReasonsAsync(App.MainWin!, State)));
        limActions.Children.Add(Ui.Btn("清零统计", (_, _) => { State.ResetLimitCounts(); UpdateLimits(); Ui.SetStatus(_status, "已清零限流原因统计", true); }));
        var limitCard = Ui.Card("限流原因统计（触发次数 / 最近触发）", out var limitBody, limActions);
        _limitNote.Visibility = Visibility.Collapsed;
        limitBody.Children.Add(_limitNote);
        limitBody.Children.Add(BuildLimitHeader());
        limitBody.Children.Add(_limitPanel);
        root.Children.Add(limitCard);

        Content = Ui.ScrollPage(root);
    }

    private static Grid BuildSensorHeader()
    {
        var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColCurrent) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColMin) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColMax) });
        string[] headers = { "传感器", "当前值", "最低", "最高" };
        for (int i = 0; i < headers.Length; i++)
        {
            var h = Ui.T(headers[i], 12, "TextTertiaryBrush", wrap: false);
            if (i > 0)
            {
                h.HorizontalAlignment = HorizontalAlignment.Right;
                h.TextAlignment = TextAlignment.Right;
            }
            Grid.SetColumn(h, i);
            g.Children.Add(h);
        }
        return g;
    }

    private static Grid BuildSensorRow(string label, out TextBlock current, out TextBlock min, out TextBlock max)
    {
        var g = new Grid { ColumnSpacing = 10, MinHeight = 25 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColCurrent) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColMin) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColMax) });

        var l = Ui.T(label, 13, "TextSecondaryBrush", wrap: false);
        Grid.SetColumn(l, 0);
        g.Children.Add(l);

        current = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
        current.HorizontalAlignment = HorizontalAlignment.Right;
        current.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(current, 1);
        g.Children.Add(current);

        min = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
        min.HorizontalAlignment = HorizontalAlignment.Right;
        min.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(min, 2);
        g.Children.Add(min);

        max = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
        max.HorizontalAlignment = HorizontalAlignment.Right;
        max.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(max, 3);
        g.Children.Add(max);
        return g;
    }

    private void AddGroupTitle(string title)
    {
        var head = Ui.T(title, 13.5, "TextPrimaryBrush", wrap: false, semi: true);
        head.Margin = new Thickness(0, 9, 0, 2);
        _sensorPanel.Children.Add(head);
    }

    private void AddGroup(string title, (string Key, string Label)[] items)
    {
        AddGroupTitle(title);
        foreach (var (key, label) in items)
            AddSensor(key, label, _sensorPanel);
    }

    private void BuildSensors()
    {
        AddGroup(Loc.Pick("电压偏移", "Voltages"), new[]
        {
            ("uv0", Loc.Pick("核心电压偏移", "Core Voltage Offset")),
            ("uv1", Loc.Pick("核显电压偏移", "GT Voltage Offset")),
            ("uv2", Loc.Pick("Ring 电压偏移", "Ring Voltage Offset")),
            ("uv3", Loc.Pick("系统代理电压偏移", "System Agent Voltage Offset")),
            ("uv4", Loc.Pick("非片电压偏移", "GT Unslice Voltage Offset")),
            ("uv5", Loc.Pick("E 缓电压偏移", "E-Cache Voltage Offset")),
            ("vid", Loc.Pick("核心电压 (VID)", "Core VID (Max)")),
        });
        AddGroup(Loc.Pick("温度", "Temperatures"), new[]
        {
            ("temp_pkg", Loc.Pick("封装温度", "Package")),
            ("temp_p", Loc.Pick("P 核最高温度", "P-Cores (Max)")),
            ("temp_e", Loc.Pick("E 核最高温度", "E-Cores (Max)")),
        });
        AddGroup(Loc.Pick("功耗", "Powers"), new[]
        {
            ("pwr_pkg", Loc.Pick("封装功耗", "Package")),
            ("pwr_ia", Loc.Pick("IA 核心功耗", "IA Cores")),
            ("pwr_gt", Loc.Pick("核显功耗", "GT")),
            ("pl1", "MSR PL1 (W)"), ("pl2", "MSR PL2 (W)"), ("pl4", "MSR PL4 (W)"),
            ("msr_tau", "MSR Tau (s)"), ("m_pl1", "MMIO PL1 (W)"), ("m_pl2", "MMIO PL2 (W)"),
            ("m_tau", "MMIO Tau (s)"),
        });
        AddGroup(Loc.Pick("电流上限（IccMax）", "Current Limits (IccMax)"), new[]
        {
            ("icc_core", Loc.Pick("IccMax 核心 (IA)", "IccMax Core (IA)")),
            ("icc_gt", Loc.Pick("IccMax 核显 (GT)", "IccMax GT")),
            ("icc_cache", Loc.Pick("IccMax P 缓存", "IccMax Cache")),
            ("icc_unslice", Loc.Pick("IccMax 非片", "IccMax Unslice")),
            ("icc_sa", Loc.Pick("IccMax 系统代理", "IccMax SA")),
            ("icc_ecache", Loc.Pick("IccMax E 核", "IccMax E-Core")),
        });
        AddGroupTitle(Loc.Pick("频率", "Clocks"));
        _clockWait = Ui.T(Loc.Pick("等待 CPU 采样数据…", "Waiting for CPU samples…"), 12.5, "TextTertiaryBrush");
        _clockWait.Margin = new Thickness(0, 2, 0, 2);
        _sensorPanel.Children.Add(_clockWait);
        _sensorPanel.Children.Add(_clockPanel);
    }

    private void AddSensor(string key, string label, StackPanel host)
    {
        var row = BuildSensorRow(label, out var cur, out var min, out var max);
        host.Children.Add(row);
        _rows[key] = new SensorRow { Current = cur, Min = min, Max = max };
    }

    public override void OnShow()
    {
        SyncLimitNote();
        UpdateStatic();
        UpdateLimitValues();
        _status.Text = "";
    }

    public override void OnBackendChanged()
    {
        SyncLimitNote();
        UpdateStatic();
        UpdateLimitValues();
    }

    public override void OnSample(Sample sample)
    {
        if (sample.Cores.Count == 0) return;
        EnsureClockRows(sample);
        _ticks++;
        if (_ticks % 10 == 1) UpdateStatic();

        double vid = sample.Cores.Where(c => c.VoltageV > 0).Select(c => c.VoltageV).DefaultIfEmpty(0).Max();
        if (vid > 0) UpdateDynamic("vid", vid, v => $"{v:F3} V");
        if (sample.PkgTempC > 0) UpdateDynamic("temp_pkg", sample.PkgTempC, v => $"{v:F0} °C");
        var pTemps = sample.Cores.Where(c => c.IsP && c.Temp > 0).Select(c => (double)c.Temp).ToList();
        var eTemps = sample.Cores.Where(c => !c.IsP && c.Temp > 0).Select(c => (double)c.Temp).ToList();
        if (pTemps.Count > 0) UpdateDynamic("temp_p", pTemps.Max(), v => $"{v:F0} °C");
        if (eTemps.Count > 0) UpdateDynamic("temp_e", eTemps.Max(), v => $"{v:F0} °C");
        if (sample.PkgPowerW > 0) UpdateDynamic("pwr_pkg", sample.PkgPowerW, v => $"{v:F2} W");
        if (sample.Pp0PowerW >= 0) UpdateDynamic("pwr_ia", sample.Pp0PowerW, v => $"{v:F2} W");
        if (sample.Pp1PowerW >= 0) UpdateDynamic("pwr_gt", sample.Pp1PowerW, v => $"{v:F2} W");
        foreach (var (key, cpu) in _clockRows)
        {
            var core = sample.Cores.FirstOrDefault(c => c.Cpu == cpu);
            if (core is not null && core.Mhz > 0 && core.Mhz < 6000)
                UpdateDynamic(key, core.Mhz, v => $"{v:F1} MHz");
        }
        if (sample.RingMhz > 0) UpdateDynamic("ring_mhz", sample.RingMhz, v => $"{v:F1} MHz");
        UpdateDynamic("bclk_cpu", sample.BclkMhz, v => $"{v:F1} MHz");
        UpdateDynamic("bclk_soc", sample.BclkMhz, v => $"{v:F1} MHz");
        _bclkHint.Visibility = State.InpOut.IsOpen ? Visibility.Collapsed : Visibility.Visible;
        UpdateLimits();
    }

    private void EnsureClockRows(Sample s)
    {
        if (_clockBuilt) return;
        _clockBuilt = true;
        if (_clockWait is not null) _clockWait.Visibility = Visibility.Collapsed;
        // 只列物理核心：按 RelationProcessorCore 的 SMT 代表逻辑核去重，
        // 同一物理核的两个超线程只保留代表核（8 个 P 核 = 8 行，而不是 16 行线程）。
        var smtRep = Topology.SmtRepresentatives();
        var physical = State.Sampler is not null
            ? new HashSet<int>(State.Sampler.PIndices.Concat(State.Sampler.EIndices))
            : null;
        int pNum = 0, eNum = 0;
        foreach (var core in s.Cores)
        {
            if (physical is not null && !physical.Contains(core.Cpu)) continue;
            if (smtRep.TryGetValue(core.Cpu, out int rep) && rep != core.Cpu) continue;
            string key = $"clk{core.Cpu}";
            AddSensor(key, core.IsP ? $"P 核 #{pNum++}" : $"E 核 #{eNum++}", _clockPanel);
            _clockRows.Add((key, core.Cpu));
        }
        AddSensor("ring_mhz", "缓存/Ring 频率", _clockPanel);
        AddSensor("bclk_cpu", Loc.Pick("CPU 外频", "CPU BCLK"), _clockPanel);
        AddSensor("bclk_soc", Loc.Pick("SOC 外频", "SOC BCLK"), _clockPanel);
        _bclkHint.Margin = new Thickness(0, 6, 0, 2);
        _clockPanel.Children.Add(_bclkHint);
    }

    private void UpdateDynamic(string key, double value, Func<double, string> fmt)
    {
        if (!_rows.TryGetValue(key, out var row)) return;
        if (!_stats.TryGetValue(key, out var stat)) stat = (value, value);
        else stat = (Math.Min(stat.Min, value), Math.Max(stat.Max, value));
        _stats[key] = stat;
        row.Current.Text = fmt(value);
        row.Min.Text = fmt(stat.Min);
        row.Max.Text = fmt(stat.Max);
    }

    private static void SetStatic(SensorRow row, string text)
    {
        row.Current.Text = text;
        row.Min.Text = text;
        row.Max.Text = text;
    }

    private void SetStatic(string key, string text)
    {
        if (_rows.TryGetValue(key, out var row)) SetStatic(row, text);
    }

    private void UpdateStatic()
    {
        var b = State.Backend;
        if (b is null) return;
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            for (int i = 0; i < 6; i++)
            {
                int? value = MsrAccess.ReadFivr(State.Backend, i);
                SetStatic($"uv{i}", value is null ? "--" : $"{value.Value / 1000.0:+0.000;-0.000;0.000} V");
            }
            var pl = MsrAccess.ReadPowerLimit(State.Backend);
            if (pl is not null)
            {
                SetStatic("pl1", $"{pl.Value.Pl1:F2} W");
                SetStatic("pl2", $"{pl.Value.Pl2:F2} W");
                SetStatic("msr_tau", $"{pl.Value.Tau1:F2} / {pl.Value.Tau2:F2}");
            }
            var pl4 = MsrAccess.ReadPl4(State.Backend);
            SetStatic("pl4", pl4.Supported ? $"{pl4.Watts:F2} W" : "--");
            if (State.InpOut.IsOpen)
            {
                var mpl = MsrAccess.ReadMmioPowerLimit(State.InpOut, State.Backend);
                if (mpl is not null)
                {
                    SetStatic("m_pl1", $"{mpl.Value.Pl1:F2} W");
                    SetStatic("m_pl2", $"{mpl.Value.Pl2:F2} W");
                    SetStatic("m_tau", $"{mpl.Value.Tau1:F2} / {mpl.Value.Tau2:F2}");
                }
                else
                {
                    SetStatic("m_pl1", "--"); SetStatic("m_pl2", "--"); SetStatic("m_tau", "--");
                }
            }
            else
            {
                SetStatic("m_pl1", "--"); SetStatic("m_pl2", "--"); SetStatic("m_tau", "--");
            }
            foreach (var (key, _label, dom) in MsrAccess.IccFields)
            {
                double? value = MsrAccess.ReadIccMax(State.Backend, dom);
                SetStatic($"icc_{key}", value is null ? "--" : $"{value.Value:F2} A");
            }
        }
    }

    private void SyncLimitNote()
    {
        // 与 Python pages_monitor.set_supported 一致：AMD 等平台显示不支持 Intel MSR 传感器说明，表格仍保留
        _sensorsNote.Visibility = State.IsAmd ? Visibility.Visible : Visibility.Collapsed;
        bool readable = State.Support("limit_readable");
        _limitNote.Visibility = readable ? Visibility.Collapsed : Visibility.Visible;
        if (!readable)
            _limitNote.Text = Loc.Pick(
                $"当前通道（{State.BackendName}）读不到限制原因寄存器（MSR 0x64F）：PawnIO 模式不支持此功能，下面的统计不会更新。需要查看限制原因请在设置里把 MSR 通道切到 Co-Volt WinRing0。",
                $"The current backend ({Loc.Tr(State.BackendName)}) cannot read the limit-reason register (MSR 0x64F): PawnIO mode does not support this, so the counters below will not update. Switch the MSR backend to Co-Volt WinRing0 in Settings to view limit reasons.");
    }

    private void ClearMinMax()
    {
        _stats.Clear();
        foreach (var row in _rows.Values)
        {
            row.Min.Text = "--";
            row.Max.Text = "--";
        }
        Ui.SetStatus(_status, "已清零最低/最高值，将从下一采样重新统计", true);
    }

    private List<(string Key, int Bit, string Label, string Reason)> DomainRows()
    {
        var (coreMsr, gfxMsr, ringMsr) = LimitReasons.LimitMsrs(State.Generation, State.Arch);
        var domains = new List<(string Key, string Label, LimitDomain Domain)>();
        if (coreMsr is not null) domains.Add(("core", "核心", LimitDomain.Core));
        if (ringMsr is not null) domains.Add(("ring", "缓存", LimitDomain.Ring));
        if (gfxMsr is not null && State.LimitGfxAvailable) domains.Add(("gfx", "核显", LimitDomain.Gfx));
        var rows = new List<(string Key, int Bit, string Label, string Reason)>();
        foreach (var (key, label, dom) in domains)
        {
            var table = LimitReasons.Table(dom, State.Generation, State.Arch);
            foreach (var bit in table.Keys.OrderBy(k => k))
                rows.Add((key, bit, label, table[bit]));
        }
        return rows;
    }

    private static Grid BuildLimitHeader()
    {
        var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        string[] headers = { "域", "原因", "次数", "最近触发", "状态" };
        for (int i = 0; i < headers.Length; i++)
        {
            var h = Ui.T(headers[i], 12, "TextTertiaryBrush", wrap: false);
            if (i is 2 or 3 or 4)
            {
                h.HorizontalAlignment = HorizontalAlignment.Right;
                h.TextAlignment = TextAlignment.Right;
            }
            Grid.SetColumn(h, i);
            g.Children.Add(h);
        }
        return g;
    }

    private void EnsureLimitRows()
    {
        var rows = DomainRows();
        string key = string.Join(",", rows.Select(r => $"{r.Key}:{r.Bit}"));
        if (key == _limitKey) return;
        _limitKey = key;
        _limitRows.Clear();
        _limitPanel.Children.Clear();

        foreach (var r in rows)
        {
            var g = new Grid { ColumnSpacing = 10, MinHeight = 26 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });

            var dom = Ui.T(r.Label, 12.5, "TextSecondaryBrush", wrap: false);
            Grid.SetColumn(dom, 0);
            g.Children.Add(dom);

            var reason = Ui.T(r.Reason, 13, "TextPrimaryBrush");
            Grid.SetColumn(reason, 1);
            g.Children.Add(reason);

            var count = Ui.T("0", 13, "TextPrimaryBrush", wrap: false, semi: true);
            count.HorizontalAlignment = HorizontalAlignment.Right;
            count.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(count, 2);
            g.Children.Add(count);

            var last = Ui.T("--", 12.5, "TextSecondaryBrush", wrap: false);
            last.HorizontalAlignment = HorizontalAlignment.Right;
            last.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(last, 3);
            g.Children.Add(last);

            var active = Ui.T("", 12.5, "BadBrush", wrap: false, semi: true);
            active.HorizontalAlignment = HorizontalAlignment.Right;
            active.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(active, 4);
            g.Children.Add(active);

            _limitPanel.Children.Add(g);
            _limitRows.Add(new LimitRow { Key = r.Key, Bit = r.Bit, Reason = r.Reason, Count = count, Last = last, Active = active });
        }
    }

    private void UpdateLimitValues()
    {
        EnsureLimitRows();
        foreach (var row in _limitRows)
        {
            int count = State.LimitCounts.TryGetValue(row.Key, out var counts) && counts.TryGetValue(row.Bit, out int c) ? c : 0;
            string last = State.LimitLast.TryGetValue(row.Key, out var lasts) && lasts.TryGetValue(row.Bit, out string? l) ? l : "--";
            ulong status = State.LimitStatus.TryGetValue(row.Key, out ulong v) ? v : 0;
            bool active = ((status >> row.Bit) & 1) != 0;
            row.Count.Text = count.ToString();
            row.Last.Text = last;
            row.Active.Text = active ? Loc.Tr("触发中") : "";
        }
    }

    private void UpdateLimits() => UpdateLimitValues();
}