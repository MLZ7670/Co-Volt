using CoVolt.App.Services;
using CoVolt.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CoVolt.WinUI.Views;

/// <summary>设备信息页：品牌 Hero + 硬件与系统信息列表 + 重新采集。</summary>
public sealed class MachinePage : PageBase
{
    private readonly Image _logo = new() { Height = 56, MinWidth = 80, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _logoBacking = new()
    {
        CornerRadius = new CornerRadius(0), Padding = new Thickness(0),
        Margin = new Thickness(0, 0, 18, 0),
    };
    private readonly TextBlock _hero = Ui.T("Co-Volt 调校面板", 20, semi: true);
    private readonly TextBlock _sub = Ui.Muted("--");
    private readonly StackPanel _info = Ui.V(2);
    private readonly TextBlock _pending = Ui.Muted("正在重新采集…");

    public MachinePage() : this(App.State!) { }

    public MachinePage(AppState state) : base(state)
    {
        var root = Ui.V(0);
        root.Children.Add(Ui.PageTitle("设备信息"));

        var heroGrid = new Grid { ColumnSpacing = 0 };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _logoBacking.Child = _logo;
        heroGrid.Children.Add(_logoBacking);
        var txt = Ui.V(4);
        txt.Children.Add(_hero);
        txt.Children.Add(_sub);
        Grid.SetColumn(txt, 1);
        heroGrid.Children.Add(txt);
        root.Children.Add(Ui.CardEl(heroGrid));

        var header = Ui.H(8);
        header.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(Ui.Btn("重新采集", (_, _) =>
        {
            _info.Children.Clear();
            _info.Children.Add(_pending);
            State.LoadMachineAsync();
        }));
        var card = Ui.Card("硬件与系统", out var body, header);
        body.Children.Add(_info);
        root.Children.Add(card);
        Content = Ui.ScrollPage(root);
    }

    public override void OnFirstShow() => Fill();
    public override void OnShow() => Fill();
    public override void OnBackendChanged() => Fill();
    public override void OnConfigReloaded() => Fill();
    public override void OnMachineReady() => Fill();

    private void Fill()
    {
        var m = State.Machine;
        ImageSource? logo = null;
        if (!string.IsNullOrEmpty(State.BrandLogoRel)) logo = Ui.LoadImage(State.BrandLogoRel, 56);
        logo ??= Ui.LoadImage("CoVolt.png", 56);
        _logo.Source = logo;
        _logo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        _ = Ui.ApplyLogoBackingAsync(_logoBacking, State.BrandLogoRel);
        _hero.Text = State.HeroTitle;
        _sub.Text = $"{State.FullModel}{(State.BrandSub.Length > 0 ? " · " + State.BrandSub : "")}";

        _info.Children.Clear();
        void Add(string label, string value, bool multiLine = false)
        {
            if (string.IsNullOrWhiteSpace(value)) value = "--";
            var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = Ui.T(label, 12.5, "TextSecondaryBrush");
            var v = Ui.T(value, 13, "TextPrimaryBrush");
            if (multiLine)
            {
                l.VerticalAlignment = VerticalAlignment.Top;
                v.VerticalAlignment = VerticalAlignment.Top;
                v.LineHeight = 21;
                l.LineHeight = 21;
            }
            Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
            _info.Children.Add(g);
        }

        Add("制造商", m["manufacturer"]);
        Add("型号", m["model"]);
        Add("系统型号", m["system_product"]);
        Add("系列 / 家族", $"{m["system_version"]} {m["system_family"]} {m["system_sku"]}".Trim());
        Add("OEM 型号", m["oem_model"]);
        Add("主板", m["board"]);
        Add("BIOS", $"{m["bios"]} {m["bios_version"]}".Trim());
        Add("处理器", State.CpuName);
        Add("微架构", $"{State.ArchLabel}（{State.Arch}，第 {State.Generation} 代）");
        Add("核心 / 线程", $"{m["cores"]} 核 / {m["threads"]} 线程");
        Add("微码", State.MicrocodeText);
        // 多显卡按块分行显示（每个 GPU 一行）
        string gpuLines = string.Join("\n", m["gpu"].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Add("图形卡", gpuLines, multiLine: true);
        // 内存按单根 DIMM 分行显示；网卡按物理有线 / 无线网卡分行显示（虚拟网卡在采集端已过滤）
        string memLines = m["mem_list"];
        if (string.IsNullOrWhiteSpace(memLines))
            memLines = string.Join("\n", m["mem_text"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        string netLines = m["net_list"];
        if (string.IsNullOrWhiteSpace(netLines))
            netLines = string.Join("\n", m["net"].Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Add("内存", memLines, multiLine: true);
        Add("网卡", netLines, multiLine: true);
        Add("操作系统", m["os"]);
        Add("计算机名", m["computer"]);

        if ((!m.All.Any() || m.All.All(kv => string.IsNullOrEmpty(kv.Value))) && string.IsNullOrEmpty(m["manufacturer"]))
            _info.Children.Add(Ui.Muted("尚未采集到机器信息（首次采集需要 2–5 秒，采集完成后本页会自动刷新）"));
    }
}