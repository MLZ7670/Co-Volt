using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Views;

/// <summary>V/F 曲线页：P 核 / Ring / E 核各 V/F 点的偏移读取与写入（OC Mailbox 0x10/0x11）。</summary>
public sealed class VfPage : PageBase
{
    private sealed class PointRow
    {
        public int Index;
        public int Ratio;
        public TextBlock Current = null!, Result = null!;
        public NumericBox Target = null!;
    }

    private readonly ComboBox _domain = Ui.Combo(new[]
    {
        ("P 核 (domain 0)", 0), ("Ring 缓存 (domain 2)", 2), ("E 核 (domain 5)", 5),
    }, 0);
    private readonly StackPanel _rowsPanel = Ui.V(3);
    private Button _btnApply = null!, _btnSave = null!;
    private readonly TextBlock _status = Ui.Muted("");
    private readonly TextBlock _path = Ui.Muted("", 11.5);
    private readonly TextBlock _note = Ui.Muted("按当前数据通道的 V/F 偏移命令读取 / 写入每个 V/F 点（mV）。步进 1 mV，建议逐点小幅调整并测试稳定性。");
    private readonly TextBlock _unsupported = Ui.Muted("当前 CPU / 通道不支持 V/F Point 电压偏移（仅支持 FIVR 的平台可用），相关功能已隐藏。");
    private readonly Border _card;
    private readonly List<PointRow> _rows = new();

    public VfPage() : this(App.State!) { }

    public VfPage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("V/F 曲线"));
        _note.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(_note);
        root.Children.Add(_unsupported);

        var card = Ui.Card("V/F 点偏移", out var body);
        _card = card;
        var top = new WrapPanel { HorizontalSpacing = 12, VerticalSpacing = 8 };
        top.Children.Add(Field("电压域", _domain));
        body.Children.Add(top);
        body.Children.Add(_status);

        var head = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 8, 0, 2) };
        AddCols(head);
        string[] hs = { "点", "倍频比", "当前偏移", "目标偏移 (mV)", "写入结果" };
        for (int i = 0; i < hs.Length; i++)
        {
            var t = Ui.T(hs[i], 12, "TextTertiaryBrush", wrap: false);
            Grid.SetColumn(t, i); head.Children.Add(t);
        }
        body.Children.Add(head);
        body.Children.Add(_rowsPanel);
        // 操作按钮移至表格下方并左对齐（按用户布局清单规整）。
        var btnRow = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        btnRow.Children.Add(Ui.Btn("读取 V/F 点", (_, _) => LoadDomain()));
        _btnApply = Ui.Btn("应用偏移", (_, _) => Apply(save: false), primary: true);
        btnRow.Children.Add(_btnApply);
        _btnSave = Ui.Btn("应用并保存", (_, _) => Apply(save: true), primary: true);
        btnRow.Children.Add(_btnSave);
        btnRow.Children.Add(Ui.Btn("目标全部归零", (_, _) => { foreach (var r in _rows) r.Target.Value = 0; }));
        body.Children.Add(btnRow);
        root.Children.Add(card);
        Content = Ui.ScrollPage(root);

        _domain.SelectionChanged += (_, _) => LoadDomain();
    }

    private static StackPanel Field(string label, UIElement control)
    {
        var sp = new StackPanel { Spacing = 3 };
        sp.Children.Add(Ui.Muted(label, 12));
        sp.Children.Add(control);
        return sp;
    }

    private static void AddCols(Grid g)
    {
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(166) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    }

    private int Domain() => Ui.ComboValue(_domain);

    public override void OnShow() { ApplyVisibility(); if (State.Support("vf")) LoadDomain(); }
    public override void OnBackendChanged() { ApplyVisibility(); if (State.Support("vf")) LoadDomain(); }
    public override void OnConfigReloaded() { ApplyVisibility(); if (State.Support("vf")) LoadDomain(); }
    public override void OnMachineReady() { ApplyVisibility(); }

    /// <summary>与 Python 版 pages_vf.apply_support / set_has_ecore 一致：不支持时隐藏整卡，无 E 核时移除 E 核域。</summary>
    private void ApplyVisibility()
    {
        bool ok = State.Support("vf");
        bool writable = !State.SettingsReadOnly && State.Support("write_vf");
        _btnApply.IsEnabled = writable;
        _btnSave.IsEnabled = writable;
        foreach (var r in _rows) r.Target.IsEnabled = writable;
        _card.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        _note.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        _unsupported.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        ComboBoxItem? eItem = null;
        for (int i = 0; i < _domain.Items.Count; i++)
            if (_domain.Items[i] is ComboBoxItem it && it.Tag is int v && v == 5) { eItem = it; break; }
        if (State.HasEcores && eItem is null)
            _domain.Items.Add(new ComboBoxItem { Content = Loc.Tr("E 核 (domain 5)"), Tag = 5 });
        else if (!State.HasEcores && eItem is not null)
        {
            if (Domain() == 5) _domain.SelectedIndex = 0;
            _domain.Items.Remove(eItem);
        }
    }

    private int Configured(int domain, int index)
    {
        if (State.Config.HasKey("VF", $"d{domain}_i{index}")) return State.Config.GetInt("VF", $"d{domain}_i{index}", 0);
        string packed = State.Config.Get("VF", $"domain{domain}", "");
        foreach (var token in packed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int sep = token.IndexOf(':');
            if (sep > 0 && int.TryParse(token[..sep], out int i) && i == index && int.TryParse(token[(sep + 1)..], out int mv))
                return mv;
        }
        return 0;
    }

    private void LoadDomain()
    {
        int domain = Domain();
        if (!State.HasEcores && domain == 5)
        {
            Ui.SetStatus(_status, "当前平台没有 E 核", false);
            return;
        }
        var b = State.Backend;
        _path.Text = b is null ? "" : ChannelCommands.DescribeVf(b);
        _rowsPanel.Children.Clear();
        _rows.Clear();
        if (b is null)
        {
            Ui.SetStatus(_status, "驱动未连接", false);
            return;
        }
        List<VfPoint> points;
        lock (State.Gate)
        {
            if (State.Backend is null) return;
            points = ChannelCommands.ReadVfPoints(State.Backend, domain);
        }
        if (points.Count == 0)
        {
            Ui.SetStatus(_status, "读取 V/F 点失败（平台不支持或 OC Mailbox 受限）", false);
            return;
        }
        foreach (var p in points.OrderBy(p => p.Index))
        {
            var g = new Grid { ColumnSpacing = 10, MinHeight = 36 };
            AddCols(g);
            var name = Ui.T($"#{p.Index}", 13, wrap: false);
            Grid.SetColumn(name, 0); g.Children.Add(name);
            var ratio = Ui.T($"{p.Ratio}x", 13, "TextSecondaryBrush", wrap: false);
            Grid.SetColumn(ratio, 1); g.Children.Add(ratio);
            var cur = Ui.T($"{p.OffsetMv} mV", 13, wrap: false);
            Grid.SetColumn(cur, 2); g.Children.Add(cur);
            var box = Ui.Num(Configured(domain, p.Index), -1000, 1000, 1, 0, 126, "mV");
            Grid.SetColumn(box, 3); g.Children.Add(box);
            var res = Ui.T("—", 12.5, "TextSecondaryBrush", wrap: false);
            Grid.SetColumn(res, 4); g.Children.Add(res);
            _rowsPanel.Children.Add(g);
            _rows.Add(new PointRow { Index = p.Index, Ratio = p.Ratio, Current = cur, Target = box, Result = res });
        }
        Ui.SetStatus(_status, $"已读取 {points.Count} 个 V/F 点", true);
    }

    private void Apply(bool save)
    {
        if (State.Backend is null) { Ui.SetStatus(_status, "驱动未连接", false); return; }
        int domain = Domain();
        // 应用不保存时：临时写入的 VF 配置项在结束时快照回滚，避免被之后任意一次 Config.Save() 顺带落盘
        WithTransientConfig(save, () =>
        {
            int ok = 0, fail = 0;
            lock (State.Gate)
            {
                if (State.Backend is null) return;
                foreach (var row in _rows)
                {
                    int mv = (int)Math.Round(Ui.NumValue(row.Target));
                    State.Config.Set("VF", $"d{domain}_i{row.Index}", mv, defer: true);
                    var got = ChannelCommands.WriteVfPoint(State.Backend, domain, row.Index, mv);
                    bool good = got is not null && Math.Abs(got.Value - mv) <= 1;
                    row.Result.Text = good ? $"回读 {got} mV" : "写入失败";
                    row.Result.Foreground = Ui.B(good ? "GoodBrush" : "BadBrush");
                    // 应用后回读硬件生效值回填输入框
                    if (got is not null) row.Target.Value = got.Value;
                    if (good) ok++; else fail++;
                }
            }
            if (save)
            {
                State.EnableAutoApply();
                State.Config.Save();
            }
            string msg = $"V/F 写入完成：成功 {ok}，失败 {fail}" + (save ? "（已保存）" : "");
            Ui.SetStatus(_status, msg, fail == 0);
            App.MainWin?.SetStatus(msg);
        });
    }
}