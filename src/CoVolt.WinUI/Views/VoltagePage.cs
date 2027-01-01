using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Views;

/// <summary>电压偏移页：FIVR 6 个电源域（plane0..5）偏移设定、回读校验与保存。</summary>
public sealed class VoltagePage : PageBase
{
    // 六个 FIVR 域名称与 IccMax 部分的中英文一一对应（domain 2 中文沿用 Ring，英文对应 Cache）
    private static readonly (string Zh, string En)[] DomainNames =
    {
        ("核心", "Core"), ("核显", "GT"), ("Ring", "Cache"),
        ("系统代理", "SA"), ("非片", "Unslice"), ("E缓", "E-Cache"),
    };

    private static string DomainName(int i) => Loc.Pick(DomainNames[i].Zh, DomainNames[i].En);

    private static readonly string[] Notes =
    {
        "P 核电压，主要降压/加压对象（不稳先回调它）",
        "核显电压，独显机型一般可不动",
        "缓存/环形总线，通常与核心相同",
        "系统代理 SA，含内存控制器",
        "GT Unslice（核显非切片），一般保持 0",
        "E 核电压，混合架构可单独调",
    };

    private readonly UIElement[][] _rows = new UIElement[6][];
    private readonly FrameworkElement[] _tableRows = new FrameworkElement[6];
    private readonly TextBlock[] _current = new TextBlock[6];
    private readonly int?[] _fivrCurrent = new int?[6]; // 真实 FIVR 域当前值（不受“分核降压”显示文案影响）
    private readonly TextBlock[] _target = new TextBlock[6];
    private readonly NumericBox[] _boxes = new NumericBox[6];
    private Button _btnApply = null!, _btnSave = null!, _btnZero = null!, _btnSyncPe = null!;
    private readonly TextBlock _status = Ui.Muted("");
    private readonly TextBlock _path = Ui.Muted("", 11.5);
    private readonly TextBlock _noFivr = Ui.Muted("本代 CPU 没有 FIVR 电压偏移（4 代 Haswell 起才支持）。可用的设置只有功耗墙、倍频、状态开关等。");
    private readonly Border _fivrCard;
    private readonly Border _gpuCard;
    private readonly TextBlock[] _tableCurrent = new TextBlock[6];
    private bool _perCoreAck;
    private string _uvSnapshot = "";
    private bool _perCoreShownP, _perCoreShownE;
    private readonly Border _tableCard;
    private readonly Dictionary<string, TextBlock> _extraRows = new();
    private readonly DispatcherTimer _tableTimer = new();

    public VoltagePage() : this(App.State!) { }

    public VoltagePage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("电压偏移"));

        var header = Ui.H(8);
        var noWrap = new StackPanel();
        noWrap.Children.Add(_noFivr);

        _fivrCard = Ui.Card("FIVR 电压偏移（支持降压 / 加压）", out var body);

        // 表头与 6 行同属一个 Grid：列宽 Auto/Auto/Auto/Star 按内容自适应，统一 ColumnSpacing，
        // 四列之间空白完全一致，且表头与内容严格对齐。
        var planeGrid = new Grid { ColumnSpacing = 16, RowSpacing = 4 };
        planeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        planeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        planeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        planeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i <= 6; i++) planeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] headers = { "电压域", "当前", "目标", "说明" };
        for (int i = 0; i < 4; i++)
        {
            var h = Ui.T(headers[i], 12, "TextTertiaryBrush", wrap: false);
            h.Margin = new Thickness(0, 0, 0, 2);
            Grid.SetColumn(h, i); Grid.SetRow(h, 0); planeGrid.Children.Add(h);
        }

        for (int i = 0; i < 6; i++)
        {
            int plane = i;
            int r = i + 1;
            var name = Ui.T(DomainName(i), 13, wrap: false);
            Grid.SetRow(name, r); Grid.SetColumn(name, 0); planeGrid.Children.Add(name);
            var cur = Ui.T("-- mV", 13, "TextSecondaryBrush", wrap: false, semi: true);
            Grid.SetRow(cur, r); Grid.SetColumn(cur, 1); planeGrid.Children.Add(cur);
            var box = Ui.Num(State.Config.GetInt("UV", $"plane{i}", 0), -1000, 1000, 1, 0, 116, "mV");
            if (i is 0 or 5) box.ValueChanged += (_, _) => _perCoreAck = false;
            Grid.SetRow(box, r); Grid.SetColumn(box, 2); planeGrid.Children.Add(box);
            var note = Ui.Muted(Notes[i], 12);
            note.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(note, r); Grid.SetColumn(note, 3); planeGrid.Children.Add(note);
            _current[i] = cur; _boxes[i] = box; _rows[i] = new UIElement[] { name, cur, box, note };
        }
        body.Children.Add(planeGrid);

        var btnWrap = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        btnWrap.Children.Add(Ui.Btn("刷新当前值", (_, _) => { RefreshCurrent(syncTargets: true, detectPerCore: true); SetStatus("已读取当前电压偏移（SA 使用 domain 3）"); }));
        _btnSyncPe = Ui.Btn("同步 P/E 核心偏移", (_, _) =>
        {
            _boxes[5].Value = Ui.NumValue(_boxes[0]);
            _perCoreAck = false;
            SetStatus("已将「核心」值同步到「E缓」，点击「应用偏移」后生效", true);
        });
        btnWrap.Children.Add(_btnSyncPe);
        _btnZero = Ui.Btn("全部归零", async (_, _) => { ZeroAll(); await ApplyAsync(save: false); });
        btnWrap.Children.Add(_btnZero);
        _btnApply = Ui.Btn("应用偏移", async (_, _) => await ApplyAsync(save: false), primary: true);
        btnWrap.Children.Add(_btnApply);
        _btnSave = Ui.Btn("应用并保存", async (_, _) => await ApplyAsync(save: true), primary: true);
        btnWrap.Children.Add(_btnSave);
        body.Children.Add(btnWrap);
        body.Children.Add(_status);
        body.Children.Add(Ui.Muted("XTU 的 Core Voltage Offset 同时作用于 P 核与 E 核；若需与 XTU 显示一致，请让「核心」与「E缓」保持同值（可点「同步 P/E 核心偏移」）。", 11.5));
        body.Children.Add(Ui.Muted("正值为加压，负值为降压，范围 ±1000 mV（±1 V）。写入后会立即回读校验；若回读不一致会自动恢复原值。注意：电压偏移可能造成处理器不稳定，步进为 1 mV，建议逐点小幅调整并自行测试稳定性。", 11.5));

        root.Children.Add(noWrap);
        root.Children.Add(_fivrCard);

        // FIVR 当前一览卡：与 Python 版相同，包含 6 域 + PL4 / VID / Ring / Memory / EPP
        _tableCard = Ui.Card("FIVR 电压一览（偏移 / 模式 / PL4 / 缓存倍频 / EPP）", out var tableBody);
        var tGrid = new Grid { ColumnSpacing = 10, RowSpacing = 3 };
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < 6; i++)
        {
            tGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = Ui.T(DomainName(i), 13, "TextSecondaryBrush", wrap: false);
            Grid.SetRow(n, i); Grid.SetColumn(n, 0); tGrid.Children.Add(n);
            var v = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
            v.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(v, i); Grid.SetColumn(v, 1); tGrid.Children.Add(v);
            _tableCurrent[i] = v; _tableRows[i] = n; // 域标签，与值一起按拓扑显隐
        }
        string[] extraNames = { "PL4", "核心电压 (VID)", "缓存倍频 (Ring)", "Memory DDR", "Speed Shift EPP" };
        for (int i = 0; i < extraNames.Length; i++)
        {
            int row = 6 + i;
            tGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = Ui.T(extraNames[i], 13, "TextSecondaryBrush", wrap: false);
            Grid.SetRow(n, row); Grid.SetColumn(n, 0); tGrid.Children.Add(n);
            var v = Ui.T("--", 13, "TextPrimaryBrush", wrap: false, semi: true);
            Grid.SetRow(v, row); Grid.SetColumn(v, 1); tGrid.Children.Add(v);
            _extraRows[extraNames[i]] = v;
        }
        tableBody.Children.Add(tGrid);
        root.Children.Add(_tableCard);

        Content = Ui.ScrollPage(root);
    }

    public override void OnShow()
    {
        LoadAndRefresh();
        _tableTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(State.Config.GetInt("UI", "interval_ms", 1000), 500, 5000));
        _tableTimer.Tick -= TableTimerTick;
        _tableTimer.Tick += TableTimerTick;
        _tableTimer.Start();
    }
    public override void OnHide() => _tableTimer.Stop();
    public override void OnBackendChanged() => LoadAndRefresh();
    public override void OnConfigReloaded() => LoadAndRefresh();
    private void TableTimerTick(object? sender, object e) => RefreshCurrent(syncTargets: false);

    private void LoadAndRefresh()
    {
        // 通道只读（如 PawnIO 拒绝 MSR 写入）时禁用全部写入按钮与电压输入框
        bool writable = !State.SettingsReadOnly && State.Support("write_vf");
        _btnApply.IsEnabled = writable;
        _btnSave.IsEnabled = writable;
        _btnZero.IsEnabled = writable;
        _btnSyncPe.IsEnabled = writable;
        foreach (var box in _boxes) box.IsEnabled = writable;
        for (int i = 0; i < 6; i++)
        {
            double v = Math.Clamp(State.Config.GetInt("UV", $"plane{i}", 0), -1000, 1000);
            if (Math.Abs(Ui.NumValue(_boxes[i]) - v) > 0.01) _boxes[i].Value = v;
        }
        // 打开页面 / 切换通道 / 重载配置时，一律以硬件当前生效值回填目标输入框（与 XTU 同口径）；
        // 配置值仅作为硬件读不到时的兜底，避免配置残留与硬件实际值显示不一致。
        RefreshCurrent(syncTargets: true, detectPerCore: true);
    }

    /// <summary>与 Python set_fivr_supported / set_domains 一致：通道探测优先，按核显与 E 核拓扑隐藏对应域。</summary>
    private void ApplyDomainVisibility()
    {
        bool fivr = State.FivrVisible;
        _noFivr.Visibility = fivr ? Visibility.Collapsed : Visibility.Visible;
        _fivrCard.Visibility = fivr ? Visibility.Visible : Visibility.Collapsed;
        _tableCard.Visibility = fivr ? Visibility.Visible : Visibility.Collapsed;
        bool hasGt = State.HasIgpu, hasE = State.HasEcores;
        for (int i = 0; i < 6; i++)
        {
            bool vis = i is 1 or 4 ? hasGt : i == 5 ? hasE : true;
            var v = vis ? Visibility.Visible : Visibility.Collapsed;
            foreach (var el in _rows[i]) el.Visibility = v;
            _tableRows[i].Visibility = v;
            _tableCurrent[i].Visibility = v;
        }
        _btnSyncPe.Visibility = hasE ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshCurrent(bool syncTargets, bool detectPerCore = false)
    {
        var b = State.Backend;
        bool fivr = State.FivrVisible;
        ApplyDomainVisibility();
        _path.Text = b is null ? "" : ChannelCommands.DescribeVoltage(b);
        if (b is null)
        {
            for (int i = 0; i < 6; i++) { _current[i].Text = "-- mV"; _tableCurrent[i].Text = "--"; _fivrCurrent[i] = null; }
            foreach (var row in _extraRows.Values) row.Text = "--";
            return;
        }
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            for (int i = 0; i < 6; i++)
            {
                FivrDomainInfo? info = fivr ? ChannelCommands.ReadFivrInfo(State.Backend, i) : null;
                int? cur = info?.OffsetMv;
                _fivrCurrent[i] = cur;
                bool showPerCore = (i == 0 && _perCoreShownP) || (i == 5 && _perCoreShownE);
                if (!showPerCore) SetCurrentText(i, cur);
                string mode = info is null ? "--" : info.Value.VoltMode switch
                {
                    0 => Loc.Pick("自适应", "Adaptive"),
                    1 => Loc.Pick("覆写", "Override"),
                    2 => Loc.Pick("自适应+插值", "Adaptive+Interpolation"),
                    3 => Loc.Pick("覆写+插值", "Override+Interpolation"),
                    _ => "--",
                };
                string offText = cur is null ? "--" : cur > 0 ? $"+{cur} mV" : $"{cur} mV";
                string ratioText = info is not null && info.Value.MaxRatio > 0 ? $" · max {info.Value.MaxRatio}x" : "";
                _tableCurrent[i].Text = info is null ? "--" : $"{mode} · {offText}{ratioText}";
                _tableCurrent[i].Foreground = Ui.B(cur > 0 ? "WarnBrush" : cur < 0 ? "AccentTextBrush" : "TextPrimaryBrush");
                _tableCurrent[i].HorizontalAlignment = HorizontalAlignment.Left;
                if (syncTargets && cur is not null)
                {
                    double v = Math.Clamp(cur.Value, -1000, 1000);
                    _boxes[i].Value = v;
                }
            }
            var pl4 = MsrAccess.ReadPl4(State.Backend);
            _extraRows["PL4"].Text = pl4.Supported ? $"{pl4.Watts:F2} W" : "--";
            _extraRows["核心电压 (VID)"].Text = $"{MsrAccess.ReadVoltage(State.Backend):F3} V";
            int? ringCurrent = MsrAccess.ReadUncoreRatio(State.Backend);
            var ring = ChannelCommands.ReadRing(State.Backend);
            _extraRows["缓存倍频 (Ring)"].Text = $"{(ringCurrent is > 0 ? ringCurrent + "x" : "--")} / max {(ring is not null ? ring.Value.Max + "x" : "--")}";
            int.TryParse(State.Machine["mem_speed"], out int memMhz);
            _extraRows["Memory DDR"].Text = memMhz > 0 ? $"{memMhz} MHz" : "--";
            var hwp = State.HasHwp ? MsrAccess.ReadHwp(State.Backend) : null;
            _extraRows["Speed Shift EPP"].Text = hwp is null ? "--" : hwp.Value.Epp.ToString();

            // 与 Python 版一致：分核降压启用时，核心/E缓“当前”列显示“分核降压”，
            // 目标框显示当前最激进的分核偏移；快照变化时重置覆盖确认状态。
            if (detectPerCore && fivr)
            {
                var p = PerCoreState(0);
                (bool Enabled, int Rep, string Snapshot) e = State.HasEcores ? PerCoreState(5) : (false, 0, "");
                string snap = (p.Enabled ? "P:" + p.Snapshot : "") + (e.Enabled ? "|E:" + e.Snapshot : "");
                if (snap != _uvSnapshot) { _uvSnapshot = snap; _perCoreAck = false; }
                // 分核状态由有变无时立刻恢复真实域数值文本，避免“分核降压”标注残留导致误弹警告
                if (_perCoreShownP && !p.Enabled) SetCurrentText(0, _fivrCurrent[0]);
                if (_perCoreShownE && !e.Enabled) SetCurrentText(5, _fivrCurrent[5]);
                _perCoreShownP = p.Enabled;
                _perCoreShownE = e.Enabled;
                if (p.Enabled)
                {
                    _current[0].Text = Loc.Pick("分核降压", "Per-core UV");
                    _current[0].Foreground = Ui.B("WarnBrush");
                    _current[0].FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    _boxes[0].Value = Math.Clamp(p.Rep, -1000, 1000);
                }
                if (e.Enabled)
                {
                    _current[5].Text = Loc.Pick("分核降压", "Per-core UV");
                    _current[5].Foreground = Ui.B("WarnBrush");
                    _current[5].FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    _boxes[5].Value = Math.Clamp(e.Rep, -1000, 1000);
                }
            }
        }
    }

    private void SetCurrentText(int i, int? cur)
    {
        _current[i].Text = cur is null ? "-- mV" : cur > 0 ? $"+{cur} mV" : $"{cur} mV";
        _current[i].Foreground = Ui.B(cur > 0 ? "WarnBrush" : cur < 0 ? "AccentTextBrush" : "TextPrimaryBrush");
        _current[i].FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
    }

    private async Task ApplyAsync(bool save)
    {
        if (State.Backend is null) { SetStatus("驱动未连接", false); return; }
        if (!State.FivrVisible) { SetStatus("当前平台/通道不支持 FIVR 电压偏移", false); return; }
        if (!_perCoreAck && State.Backend is not null)
        {
            var p = PerCoreState(0);
            (bool Enabled, int Rep, string Snapshot) e = State.HasEcores ? PerCoreState(5) : (false, 0, "");
            // 同时依据页面已显示的“分核降压”标注与实时/缓存判定，
            // 避免逐核实时重读偶发读空时漏弹覆盖警告（与 Python 版状态缓存回退等价）。
            bool pUv = p.Enabled || _perCoreShownP;
            bool eUv = State.HasEcores && (e.Enabled || _perCoreShownE);
            // 只要当前仍处于分核降压状态，整体应用（应用偏移 / 应用并保存 / 全部归零）
            // 都会通过 SyncPerCoreVoltage 把同一偏移写进所有逐核，覆盖原有的分核降压值。
            // 因此不能只在“目标值 ≠ 最激进分核值”时才弹：即使目标恰好等于最激进值
            // （或只改 Ring/E缓、或所有核值不完全一致），也必须先弹一次覆盖确认，默认“否”。
            if (pUv || eUv)
            {
                // 与 Python 版 _confirm_percore_override 一致：应用时弹一次，默认“否”
                bool ok = await Dialogs.ConfirmAsync(App.MainWin!,
                    Loc.Pick("分核降压冲突", "Per-core UV conflict"),
                    Loc.Pick("已启用分核降压，继续操作则将会覆盖分核降压值",
                             "Per-core undervolting is active; continuing will overwrite per-core offsets"),
                    Loc.Pick("是", "Yes"), Loc.Pick("否", "No"), defaultClose: true);
                if (!ok) { SetStatus(Loc.Pick("已取消应用：保留分核降压值", "Cancelled: per-core offsets kept"), false); return; }
                _perCoreAck = true;
            }
        }
        var targets = new int[6];
        for (int i = 0; i < 6; i++)
            targets[i] = (int)Math.Round(Math.Clamp(Ui.NumValue(_boxes[i]), -1000, 1000));
        // 应用不保存时：ApplyVoltageFromConfig 会临时写 UV 配置项，结束后由快照回滚，
        // 避免未保存的应用值被之后任意一次 Config.Save() 顺带落盘
        WithTransientConfig(save, () =>
        {
            string msg = State.ApplyVoltageFromConfig(silent: false, targets: targets);
            if (save)
            {
                State.EnableAutoApply();
                State.Config.Save();
                msg += "（已保存到配置）";
            }
            SetStatus(msg, !msg.Contains("失败"));
            // 应用后回读硬件生效值回填输入框
            RefreshCurrent(syncTargets: true, detectPerCore: true);
            App.MainWin?.SetStatus(msg);
        });
    }

    private (bool Enabled, int Rep, string Snapshot) PerCoreState(int plane)
    {
        var cpus = plane == 0 ? State.PCoreCpus() : State.ECoreCpus();
        if (cpus.Count == 0) return (false, 0, "");
        List<int?> vals = new();
        lock (State.Gate)
        {
            if (State.Backend is not null) vals = MsrAccess.ReadCoreVoltageOffsetsLive(State.Backend, cpus);
        }
        // 与 Python 版 _percore_uv_state_for 一致：逐核实时读取失败/读空时回退到 OC Mailbox 页缓存
        int valid = vals.Count(v => v.HasValue);
        if (valid < Math.Max(1, cpus.Count / 2) && State.PerCoreVoltageCache.TryGetValue(plane, out var cached))
            vals = cpus.Select((_, i) => i < cached.Count ? (int?)cached[i] : null).ToList();
        var nums = vals.Where(v => v.HasValue && v!.Value != 0).Select(v => v!.Value).ToList();
        if (nums.Count == 0) return (false, 0, "");
        // 分核降压的本质是「核与核之间偏移不同」，不取决于逐核整体与包级/域值是否相等。
        // 硬件偏移原始单位是 1/1024 V（≈0.9766 mV），以 1 mV 步进做统一降压时，
        // 逐核读回值可能因量化与写入传播整体偏离包级/域值数 mV，但核间一致，并非分核降压。
        // 因此只在核间极差 > 2 mV 时才判定为真正的分核降压。
        int spread = nums.Max() - nums.Min();
        if (spread <= 2) return (false, 0, "");
        string snapshot = string.Join(",", vals.Select(v => v?.ToString() ?? "-"));
        return (true, nums.Min(), snapshot);
    }

    private void ZeroAll()
    {
        // 全部归零会抹掉所有分核降压值，即使之前已确认过也要重新询问一次
        _perCoreAck = false;
        for (int i = 0; i < 6; i++) _boxes[i].Value = 0;
    }

    private void SetStatus(string text, bool? ok = null) => Ui.SetStatus(_status, text, ok);
}