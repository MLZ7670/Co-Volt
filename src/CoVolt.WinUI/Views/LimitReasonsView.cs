using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CoVolt.WinUI.Views;

/// <summary>限制原因详情视图：核心 / 核显 / 环形三个域的全部位域、触发历史与累计次数（500ms 实时刷新）。</summary>
public sealed class LimitReasonsView : Grid
{
    private readonly AppState _state;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, (WrapPanel Panel, TextBlock Summary, TextBlock Stats)> _sections = new();
    private bool _themeHooked;

    public LimitReasonsView(AppState state)
    {
        _state = state;
        Width = 600;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new TextBlock
        {
            Text = Loc.Pick(
                "红色 = 当前正在触发 · 黄色 = 本次运行曾触发（硬件 log 位）· 灰色 = 未触发\n" +
                "“历史记录”包含内存累计与硬件 log 位；点击“清除历史记录”会同时写 0 清除硬件 log 位。",
                "Red = currently active · Amber = triggered during this session (hardware log bit) · Gray = not triggered\n" +
                "\"History\" includes in-memory counts and hardware log bits; clicking \"Clear history\" also writes 0 to clear hardware log bits."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeService.Brush("TextSecondaryBrush"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Children.Add(top);

        var tabs = new TabView
        {
            Height = 332,
            IsAddTabButtonVisible = false,
            CanDragTabs = false,
            CanReorderTabs = false,
            Margin = new Thickness(0),
        };
        foreach (var (key, title, _) in new[]
                 {
                     ("core", "核心 (IA)", LimitDomain.Core),
                     ("gfx", "核显 (GT)", LimitDomain.Gfx),
                     ("ring", "环形 (Ring)", LimitDomain.Ring),
                 })
        {
            var panel = Ui.V(8);
            panel.Margin = new Thickness(4, 8, 4, 8);
            var summary = Ui.T("", 13, "TextPrimaryBrush");
            var wrap = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            var stats = Ui.Muted("", 12);
            panel.Children.Add(summary);
            panel.Children.Add(wrap);
            panel.Children.Add(stats);
            tabs.TabItems.Add(new TabViewItem
            {
                Header = Loc.Tr(title),
                IsClosable = false,
                Content = new ScrollViewer
                {
                    Content = panel,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                },
            });
            _sections[key] = (wrap, summary, stats);
        }
        Grid.SetRow(tabs, 1);
        Children.Add(tabs);

        Loaded += (_, _) =>
        {
            RefreshNow();
            _timer.Start();
            if (!_themeHooked) { ThemeService.Changed += OnThemeChanged; _themeHooked = true; }
        };
        Unloaded += (_, _) => DisposeTimer();
        _timer.Tick += (_, _) => RefreshNow();
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue.HasThreadAccess) RefreshNow();
        else DispatcherQueue.TryEnqueue(RefreshNow);
    }

    public void DisposeTimer()
    {
        try { _timer.Stop(); } catch { }
        if (_themeHooked)
        {
            _themeHooked = false;
            try { ThemeService.Changed -= OnThemeChanged; } catch { }
        }
    }

    public void RefreshNow()
    {
        int gen = _state.Generation;
        string arch = _state.Arch;
        bool dark = ThemeService.IsDark;
        Color redBg = Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
        Color amberBg = dark ? Color.FromArgb(255, 0x7A, 0x5C, 0x00) : Color.FromArgb(255, 0xFD, 0xE7, 0xA5);
        Color amberFg = dark ? Colors.White : Color.FromArgb(255, 0x5C, 0x3E, 0x00);
        Color noneBg = dark ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xEC, 0xEC, 0xEC);
        Color noneFg = dark ? Color.FromArgb(255, 0x99, 0x99, 0x99) : Color.FromArgb(255, 0x6E, 0x6E, 0x6E);
        Color idleBorder = dark ? Color.FromArgb(255, 0x55, 0x55, 0x55) : Color.FromArgb(255, 0xC8, 0xC8, 0xC8);
        Color nowBorder = dark ? Colors.White : Color.FromArgb(255, 0x8E, 0x1B, 0x11);

        foreach (var (key, domain, title) in new[]
                 {
                     ("core", LimitDomain.Core, "核心"),
                     ("gfx", LimitDomain.Gfx, "核显"),
                     ("ring", LimitDomain.Ring, "环形"),
                 })
        {
            var (wrap, summary, stats) = _sections[key];
            ulong cur = _state.LimitStatus.TryGetValue(key, out var c) ? c : 0;
            ulong hist = _state.LimitHistory.TryGetValue(key, out var h) ? h : 0;
            string extra = "";
            string titleText = Loc.Tr(title);
            string LimitText(ulong value)
            {
                var names = LimitReasons.Names(value, domain, gen, arch);
                if (names.Count == 0) return Loc.Tr("无");
                string shown = string.Join(" / ", names.Take(16).Select(n => Loc.Tr(n)));
                return names.Count > 16 ? shown + Loc.Pick(" 等", " etc.") : shown;
            }
            if (key == "gfx")
            {
                if (!_state.LimitGfxAvailable)
                {
                    summary.Text = Loc.Tr("核显限制原因不可用（无核显或当前平台没有对应寄存器）");
                    wrap.Children.Clear();
                    stats.Text = "";
                    continue;
                }
                if (_state.LimitGfxSource.Length > 0)
                    extra = Loc.Pick($"（来源：{_state.LimitGfxSource}）", $" (source: {_state.LimitGfxSource})");
            }
            summary.Text = Loc.Pick(
                $"{titleText} 当前：{LimitText(cur)}{extra}\n{titleText} 历史（触发过）：{LimitText(hist)}",
                $"{titleText} current: {LimitText(cur)}{extra}\n{titleText} history (triggered): {LimitText(hist)}");

            var table = LimitReasons.Table(domain, gen, arch);
            wrap.Children.Clear();
            for (int bit = 0; bit < 15; bit++)
            {
                bool known = table.TryGetValue(bit, out string? rawName);
                string name = known ? Loc.Tr(rawName!) : Loc.Pick($"保留位 {bit}", $"Reserved bit {bit}");
                bool now = ((cur >> bit) & 1) != 0;
                bool ever = ((hist >> bit) & 1) != 0;
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(now ? redBg : ever ? amberBg : noneBg),
                    BorderBrush = new SolidColorBrush(now ? nowBorder : idleBorder),
                    Opacity = known ? 1.0 : 0.45,
                    Child = new TextBlock
                    {
                        Text = $"bit{bit} {name}",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(now ? Colors.White : ever ? amberFg : noneFg),
                    },
                };
                wrap.Children.Add(chip);
            }
            var statParts = new List<string>();
            if (_state.LimitCounts.TryGetValue(key, out var counts) && counts.Count > 0)
            {
                foreach (var kv in counts.OrderBy(k => k.Key))
                {
                    string nm = table.TryGetValue(kv.Key, out string? n) ? Loc.Tr(n) : Loc.Pick($"位{kv.Key}", $"Bit {kv.Key}");
                    string last = _state.LimitLast.TryGetValue(key, out var dict) && dict.TryGetValue(kv.Key, out string? t) ? Loc.Pick($"（最近 {t}）", $" (last {t})") : "";
                    statParts.Add($"{nm} ×{kv.Value}{last}");
                }
            }
            stats.Text = statParts.Count == 0 ? Loc.Pick("触发统计：暂无", "Trigger stats: none") : Loc.Tr("触发统计：") + string.Join(Loc.Pick("；", "; "), statParts);
        }
    }
}