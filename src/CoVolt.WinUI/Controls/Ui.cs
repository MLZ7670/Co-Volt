using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using CoVolt.WinUI.Services;
using CoVolt.WinUI.Views;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using FontWeights = Microsoft.UI.Text.FontWeights;
using Colors = Microsoft.UI.Colors;

namespace CoVolt.WinUI.Controls;

/// <summary>WinUI 3 原生控件工厂 + 调色板 + 动态布局辅助（与 WPF 版视觉语言保持一致，但全部使用原生 Fluent 控件）。</summary>
public static class Ui
{
    /// <summary>全站统一字体：系统默认 Segoe UI（中 / 英 / 数字同一族）。</summary>
    public static readonly FontFamily AppFont = new("Segoe UI");

    /// <summary>全站统一卡片间距（DIP）：竖排卡片底距与横排卡片列/行距一律使用此值。</summary>
    public const double CardGap = 10;

    public static SolidColorBrush B(string key) => ThemeService.Brush(key);
    public static Color Col(string key) => ThemeService.ColorOf(key);

    public static TextBlock T(string text, double size = 13, string color = "TextPrimaryBrush", bool wrap = true, bool semi = false, bool ellipsis = false)
    {
        var tb = new TextBlock
        {
            Text = Loc.Tr(text),
            FontFamily = AppFont,
            FontSize = size,
            Foreground = B(color),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (semi) tb.FontWeight = FontWeights.SemiBold;
        if (ellipsis) tb.TextTrimming = TextTrimming.CharacterEllipsis;
        Loc.Hook(tb);
        return tb;
    }

    public static TextBlock PageTitle(string text)
    {
        var tb = T(text, 28, "TextPrimaryBrush", wrap: false, semi: true);
        tb.Margin = new Thickness(0, 2, 0, 12);
        return tb;
    }

    public static TextBlock CardTitle(string text)
    {
        var tb = T(text, 14, "TextPrimaryBrush", wrap: true, semi: true);
        tb.Margin = new Thickness(0, 0, 0, 10);
        return tb;
    }

    public static TextBlock Muted(string text, double size = 12.5)
    {
        var tb = T(text, size, "TextSecondaryBrush");
        tb.LineHeight = 19;
        return tb;
    }

    public static StackPanel V(double spacing = 10)
    {
        return new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
    }

    public static StackPanel H(double spacing = 8)
    {
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
    }

    public static Border CardEl(UIElement content, Thickness? padding = null)
    {
        return new Border
        {
            Background = B("CardBrush"),
            BorderBrush = B("CardStrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = padding ?? new Thickness(16, 14, 16, 14),
            Child = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, CardGap),
        };
    }

    public static Border Card(string? title, out StackPanel body, FrameworkElement? header = null, string? glyph = null)
    {
        body = V(6);
        if (title is not null)
        {
            FrameworkElement titleEl = glyph is null ? CardTitle(title) : CardTitleWithGlyph(glyph, title);
            if (header is null)
            {
                body.Children.Add(titleEl);
            }
            else
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 8), ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                titleEl.VerticalAlignment = VerticalAlignment.Center;
                if (titleEl is FrameworkElement tfe) tfe.Margin = new Thickness(0);
                Grid.SetColumn(titleEl, 0);
                g.Children.Add(titleEl);
                if (header is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(header, 1);
                g.Children.Add(header);
                body.Children.Add(g);
            }
        }
        return CardEl(body);
    }

    private static StackPanel CardTitleWithGlyph(string glyph, string title)
    {
        var sp = H(8);
        sp.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Foreground = B("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var t = CardTitle(title);
        t.Margin = new Thickness(0);
        sp.Children.Add(t);
        return sp;
    }

    public static Button Btn(string text, RoutedEventHandler onClick, bool primary = false)
    {
        var b = new Button { Content = Loc.Tr(text), Padding = new Thickness(14, 6, 14, 6) };
        if (primary && Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? style) && style is Style st)
            b.Style = st;
        b.Click += onClick;
        return b;
    }

    public static Button SubtleBtn(string text, RoutedEventHandler onClick)
    {
        var b = new Button
        {
            Content = Loc.Tr(text),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
        };
        b.Click += onClick;
        return b;
    }

    public static TextBox Edit(string value, string placeholder = "", double width = double.NaN, bool readOnly = false)
    {
        string ph = Loc.Tr(placeholder);
        var t = new TextBox
        {
            Text = value,
            PlaceholderText = ph,
            IsReadOnly = readOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (!double.IsNaN(width))
        {
            // 固定宽度按最小宽度保留，同时按当前语言占位符估算所需宽度：中文 / 英文占位符都不会被裁切，
            // 输入长内容时由 TextBox 内部横向滚动，不会把 WrapPanel 撑破。
            double need = ph.Length == 0 ? 0 : Math.Ceiling(EstimateTextWidth(ph) + 34);
            t.MinWidth = width;
            t.Width = Math.Max(width, Math.Min(need, width + 160));
        }
        return t;
    }

    /// <summary>粗略估算 14px 字号下文本宽度（CJK 约 1em，ASCII 约 0.56em），用于给输入框留出足够占位符宽度。</summary>
    private static double EstimateTextWidth(string s)
    {
        double w = 0;
        foreach (char c in s)
        {
            if (c >= 0x2E80) w += 14.0;
            else if (c == ' ') w += 4.5;
            else if (c is 'i' or 'l' or '.' or ',' or ':' or ';' or '\'' or '|' or '!' or 'I') w += 4.0;
            else if (char.IsUpper(c) || c == 'w' || c == 'm' || c == 'W' || c == 'M') w += 9.2;
            else w += 7.6;
        }
        return w;
    }

    public static NumericBox Num(double value, double min, double max, double step = 1, double digits = 0, double width = 116, string unit = "")
    {
        // 全站统一使用自绘 NumericBox（标准 TextBox 占满控件 + 右侧 22 DIP 窄微调条），
        // 替代 WinUI NumberBox：后者的 Inline/Compact 微调按钮会抢占点击区域，导致鼠标点不进文本框。
        return new NumericBox(min, max, double.IsNaN(value) ? 0 : value, step, (int)digits, width, unit);
    }

    public static double NumValue(NumericBox box) => double.IsNaN(box.Value) ? 0 : box.Value;

    /// <summary>把 ToggleSwitch 的 Header 文案移到开关左侧，形成“描述 + 开关”水平一行。</summary>
    public static FrameworkElement ToggleRow(ToggleSwitch sw, double minWidth = 0)
    {
        string label = sw.Header as string ?? "";
        sw.Header = null;
        sw.OnContent = "";
        sw.OffContent = "";
        sw.MinWidth = 0;
        sw.Padding = new Thickness(0);
        // WinUI ToggleSwitch 模板右侧自带留白，负右边距抵消，使可见胶囊右端与输入框右端齐平
        sw.Margin = new Thickness(0, 0, -12, 0);
        sw.HorizontalAlignment = HorizontalAlignment.Right;
        sw.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnSpacing = 8, MinHeight = 30, MinWidth = minWidth };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = T(label, 12.5, "TextPrimaryBrush", wrap: false);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 0); row.Children.Add(text);
        Grid.SetColumn(sw, 1); row.Children.Add(sw);
        return row;
    }

    public static Grid ValueRow(string name, out TextBlock value, double labelWidth = 108)
    {
        var g = new Grid { MinHeight = 26, ColumnSpacing = 8 };
        // 标签列随当前语言文本自适应宽度，避免英文等较长标签被固定列宽裁切
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = T(name, 12.5, "TextSecondaryBrush", wrap: false);
        l.MinWidth = labelWidth;
        var v = T("--", 13, "TextPrimaryBrush", wrap: false, semi: true, ellipsis: true);
        v.HorizontalAlignment = HorizontalAlignment.Right;
        v.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        value = v;
        return g;
    }

    public static ToggleSwitch Toggle(string header, bool isOn, Action<bool> changed)
    {
        var sw = new ToggleSwitch
        {
            Header = Loc.Tr(header),
            IsOn = isOn,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
        };
        sw.Toggled += (_, _) => changed(sw.IsOn);
        // 构造时直接挂钩快速单击补丁，无需 LayoutUpdated 全树扫描
        _fastClickPatched.GetValue(sw, _ =>
        {
            AttachFastClick(sw, () => sw.IsOn, v => sw.IsOn = v, h => sw.Toggled += (_, _) => h());
            return new object();
        });
        return sw;
    }

    // WinUI 3 ToggleSwitch / CheckBox 官方已知缺陷（microsoft-ui-xaml#3796）：在切换动画期间快速短单击会被吞掉。
    // 补丁：按下记录原状态，松开后经 DispatcherQueue 等原生处理完再检查；若原生未翻转则补翻一次，
    // 保证短点击必定生效且只触发一次 Toggled / Checked 事件。每个控件只挂一次。
    private static readonly ConditionalWeakTable<FrameworkElement, object> _fastClickPatched = new();

    // WinUI 3 已知缺陷 (#8829)：ComboBox 弹层打开瞬间若鼠标静止，光标会错误沿用
    // 上一次窗口边缘的 resize / 等待状态，移动鼠标才刷新。展开时重置为系统当前箭头即可。
    private static readonly ConditionalWeakTable<ComboBox, object> _comboCursorPatched = new();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetCursor(IntPtr hCursor);
    private const int IdcArrow = 32512;

    /// <summary>递归给可视树内所有 ComboBox 挂上展开时光标重置（幂等，不影响自定义鼠标主题）。</summary>
    public static void PatchComboCursor(DependencyObject root)
    {
        if (root is null) return;
        if (root is ComboBox cb)
        {
            _comboCursorPatched.GetValue(cb, _ =>
            {
                cb.DropDownOpened += (_, _) => ResetComboCursor();
                return new object();
            });
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            PatchComboCursor(VisualTreeHelper.GetChild(root, i));
    }

    private static void ResetComboCursor()
    {
        try
        {
            IntPtr arrow = LoadCursor(IntPtr.Zero, IdcArrow);
            if (arrow != IntPtr.Zero) SetCursor(arrow);
            var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            q?.TryEnqueue(() => { IntPtr a = LoadCursor(IntPtr.Zero, IdcArrow); if (a != IntPtr.Zero) SetCursor(a); });
        }
        catch { }
    }

    public static void PatchFastClickToggles(DependencyObject root)
    {
        if (root is null) return;
        // 图标字形保留系统符号字体；其余文字控件统一为 Segoe UI。
        if (root is FontIcon or SymbolIcon or PathIcon or BitmapIcon or AnimatedIcon) return;
        if (root is TextBlock tb)
        {
            if (tb.FontFamily.Source != AppFont.Source) tb.FontFamily = AppFont;
        }
        else if (root is Control ctrl && ctrl.FontFamily.Source != AppFont.Source)
            ctrl.FontFamily = AppFont;

        if (root is ToggleSwitch sw)
            _fastClickPatched.GetValue(sw, _ =>
            {
                AttachFastClick(sw, () => sw.IsOn, v => sw.IsOn = v, h => sw.Toggled += (_, _) => h());
                return new object();
            });
        else if (root is CheckBox cb)
            _fastClickPatched.GetValue(cb, _ =>
            {
                AttachFastClick(cb, () => cb.IsChecked == true, v => cb.IsChecked = v,
                    h => { cb.Checked += (_, _) => h(); cb.Unchecked += (_, _) => h(); });
                return new object();
            });
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            PatchFastClickToggles(VisualTreeHelper.GetChild(root, i));
    }

    private static void AttachFastClick(FrameworkElement el, Func<bool> get, Action<bool> set, Action<Action> onChange)
    {
        bool pressed = false, wasOn = false, nativeToggled = false;
        onChange(() => { if (pressed) nativeToggled = true; });

        el.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var pt = e.GetCurrentPoint(el);
            if (pt.Properties.IsRightButtonPressed) return;
            pressed = true;
            wasOn = get();
            nativeToggled = false;
        }), handledEventsToo: true);

        el.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            bool expected = !wasOn;
            var q = el.DispatcherQueue ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            q?.TryEnqueue(() =>
            {
                if (!nativeToggled && get() == wasOn)
                    set(expected);
            });
        }), handledEventsToo: true);

        el.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => pressed = false), handledEventsToo: true);
    }

    public static ComboBox Combo(IEnumerable<(string Text, int Value)> items, int selected, Action<int>? changed = null)
    {
        var cb = new ComboBox { MinWidth = 140 };
        foreach (var (text, val) in items)
            cb.Items.Add(new ComboBoxItem { Content = Loc.Tr(text), Tag = val });
        for (int i = 0; i < cb.Items.Count; i++)
            if (cb.Items[i] is ComboBoxItem it && it.Tag is int v && v == selected) cb.SelectedIndex = i;
        if (changed is not null)
            cb.SelectionChanged += (_, _) => changed(cb.SelectedItem is ComboBoxItem it && it.Tag is int v ? v : 0);
        return cb;
    }

    public static int ComboValue(ComboBox cb) => cb.SelectedItem is ComboBoxItem it && it.Tag is int v ? v : 0;

    public static void SetCombo(ComboBox cb, int value)
    {
        for (int i = 0; i < cb.Items.Count; i++)
            if (cb.Items[i] is ComboBoxItem it && it.Tag is int v && v == value) { cb.SelectedIndex = i; return; }
    }

    public static void SetStatus(TextBlock tb, string text, bool? ok = null)
    {
        tb.Text = Loc.Tr(text);
        tb.Foreground = B(ok == true ? "GoodBrush" : ok == false ? "BadBrush" : "TextSecondaryBrush");
    }

    public static void Separator(StackPanel parent)
    {
        parent.Children.Add(new Border
        {
            Height = 1,
            Background = B("DividerBrush"),
            Margin = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
    }

    /// <summary>
    /// 动态布局：宽度 ≥ breakpoint 时按 (列, 跨列, 行, 跨行) 排布；不足时自动纵向单列堆叠。
    /// 宽度逐帧平滑跟随，列数切换带 24 DIP 迟滞，避免侧栏动画临界点来回跳变或延迟重排抽搐。
    /// </summary>
    public static void ResponsiveColumns(Grid grid, double breakpoint,
        params (UIElement El, int Col, int ColSpan, int Row, int RowSpan)[] items)
        => ResponsiveColumns(grid, breakpoint, null, items);

    /// <summary>columnWidths：>0 为固定 DIP 宽，0 为 Star 自适应。</summary>
    public static void ResponsiveColumns(Grid grid, double breakpoint, double[]? columnWidths,
        params (UIElement El, int Col, int ColSpan, int Row, int RowSpan)[] items)
    {
        if (items.Length == 0) return;
        int maxRow = items.Max(i => i.Row + i.RowSpan);
        bool? applied = null;
        void Apply(bool stacked)
        {
            if (applied == stacked) return;
            applied = stacked;
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            if (stacked)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int r = 0; r < items.Length; r++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var el = (FrameworkElement)items[r].El;
                    Grid.SetColumn(el, 0);
                    Grid.SetColumnSpan(el, 1);
                    Grid.SetRow(el, r);
                    Grid.SetRowSpan(el, 1);
                }
            }
            else
            {
                int cols = items.Max(i => i.Col + i.ColSpan);
                for (int c = 0; c < cols; c++)
                {
                    double w = columnWidths is not null && c < columnWidths.Length ? columnWidths[c] : 0;
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = w > 0 ? new GridLength(w) : new GridLength(1, GridUnitType.Star)
                    });
                }
                for (int r = 0; r < maxRow; r++)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                foreach (var i in items)
                {
                    var el = (FrameworkElement)i.El;
                    Grid.SetColumn(el, i.Col);
                    Grid.SetColumnSpan(el, i.ColSpan);
                    Grid.SetRow(el, i.Row);
                    Grid.SetRowSpan(el, i.RowSpan);
                }
            }
        }
        Apply(false);
        grid.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            double w = e.NewSize.Width;
            if (applied == true) Apply(w < breakpoint + 24);      // 已堆叠：超过阈值 24 DIP 才恢复横排
            else Apply(w < breakpoint - 24);                      // 横排：低于阈值 24 DIP 才堆叠
        };
    }

    public static ScrollViewer ScrollPage(StackPanel root, double left = 28, double top = 8, double right = 28, double bottom = 24)
    {
        root.Margin = new Thickness(left, top, right, bottom);
        // 透明背景使卡片间隙的空白点击命中 root 而不是 ScrollViewer；
        // 吞掉该指针按下，避免 ScrollViewer 抢焦点/带入视野偶发把页面弹回顶部。
        root.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        var sv = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
            // 不能用 AllowFocusOnInteraction=false：WinUI 3 会连带禁止内部 TextBox 的指针聚焦，导致输入框点不动。
            UseSystemFocusVisuals = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        // 根因：点击卡片间隙等不可聚焦区域时，WinUI 3 焦点管理发起
        // BringIntoViewRequested（TargetElement=ScrollViewer，要求把聚焦过的输入框所在区域带入视野）。
        // ScrollViewer 的类处理器在冒泡事件之前就已执行滚动，单设 e.Handled=true 无法撤销；
        // 因此在此确切事件内同步把位置恢复到请求前的稳定偏移（输入控件为目标的正常带入视野照常放行）。
        string lastInput = "", lastFocus = "", lastBiv = "";
        double lastY = 0, lastSh = -1, stableOffset = 0;
        long lastT = 0, suppressAnchorUntil = 0;
        sv.AddHandler(UIElement.BringIntoViewRequestedEvent,
            new TypedEventHandler<UIElement, BringIntoViewRequestedEventArgs>((_, e) =>
            {
                var t = e.TargetElement;
                lastBiv = (t?.GetType().Name ?? "null") + "#" + (t as FrameworkElement)?.Name;
                // 失焦中的 TextBox 发起的带入视野同样要拦（点击卡片间隙时 WinUI 会把旧焦点输入框带回视野）
                bool blurTextBox = t is TextBox tb && tb.FocusState == FocusState.Unfocused;
                if (t is null || ReferenceEquals(t, sv) || ReferenceEquals(t, root) || t is not Control || blurTextBox)
                {
                    e.Handled = true;
                    double back = stableOffset;
                    suppressAnchorUntil = DateTime.UtcNow.Ticks + TimeSpan.FromMilliseconds(120).Ticks;
                    try { sv.DispatcherQueue.TryEnqueue(() => { try { sv.ChangeView(null, back, null, disableAnimation: true); } catch { } }); } catch { }
                }
            }), handledEventsToo: true);
        static string Desc(object? o) => o is null ? "null" : o.GetType().Name + "#" + (o as FrameworkElement)?.Name;
        sv.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => lastInput = "down:" + Desc(e.OriginalSource)), handledEventsToo: true);
        sv.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) => lastInput = "wheel:" + Desc(e.OriginalSource)), handledEventsToo: true);
        sv.GotFocus += (_, e) => lastFocus = Desc(e.OriginalSource);
        sv.ViewChanged += (_, _) =>
        {
            double y = sv.VerticalOffset; long now = DateTime.UtcNow.Ticks;
            bool abnormalUp = lastT != 0 && now - lastT < TimeSpan.FromMilliseconds(1500).Ticks && lastY - y > 20;
            if (abnormalUp)
            {
                // 已由日志确认的根因：点击卡片间隙后 TextBox 失焦引发带入视野，
                // WinUI 3 不响应此请求的 Handled，因此在跳变当帧按精确条件恢复稳定偏移。
                // 只匹配「最后一次输入是点击 + 带入视野目标是 TextBox + 可滚动高度未变」，
                // 不误伤滚轮、键盘导航、内容高度变化或页面切换。
                bool blurBiv = lastBiv.StartsWith("TextBox") && lastInput.StartsWith("down:");
                bool shSame = lastSh >= 0 && Math.Abs(lastSh - sv.ScrollableHeight) <= 2;
                if (blurBiv && shSame)
                {
                    double back = stableOffset;
                    suppressAnchorUntil = now + TimeSpan.FromMilliseconds(150).Ticks;
                    try { sv.ChangeView(null, back, null, disableAnimation: true); } catch { }
                }
            }
            if (now >= suppressAnchorUntil) stableOffset = y;
            lastY = y; lastSh = sv.ScrollableHeight; lastT = now;
        };
        return sv;
    }

    /// <summary>
    /// 去掉 Intel 原厂字符串里不统一的英文代数前缀（如 13th Gen / 12th Generation），
    /// 只用于显示；代际识别仍使用原始 State.CpuName。
    /// </summary>
    public static string StripGenerationPrefix(string cpu) =>
        System.Text.RegularExpressions.Regex.Replace(cpu.Trim(),
            @"^(?i)\d+(?:st|nd|rd|th)\s+Gen(?:eration)?\s+", "");

    /// <summary>仅用于概览显示：去代数前缀、品牌词与 "CPU @ 2.80GHz" 频率后缀，只保留纯型号（如 i7-4810MQ）。</summary>
    public static string CleanCpuName(string cpu) =>
        System.Text.RegularExpressions.Regex.Replace(
            StripGenerationPrefix(cpu)
                .Replace("(R)", "").Replace("(TM)", "").Replace("Intel ", "").Replace("Core ", "").Trim(),
            @"(?i)\s+(?:CPU\s+)?@\s*[\d.]+\s*(?:GHz|MHz)\s*$", "").Trim();

    /// <summary>从 exe 同目录 resources 读取图片（品牌 Logo / 应用图标），失败返回 null。</summary>
    /// <summary>采样非透明像素：暴露在透明背景上的浅色（近白低饱和）像素达到比例即判为浅色 logo（需深色底衬）。
    /// 彩底白字（如小米、LG）浅色像素被不透明彩底包围，不会误判；透明底白字（如光影精灵、雷神、OMEN）可正确识别。</summary>
    public static async Task<bool> IsLightLogoAsync(string rel)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "resources",
                rel.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
            using var sb = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Straight);
            if (sb is null) return false;
            byte[] bytes = new byte[sb.PixelWidth * sb.PixelHeight * 4];
            var buf = new Windows.Storage.Streams.Buffer((uint)bytes.Length);
            sb.CopyToBuffer(buf);
            var reader = Windows.Storage.Streams.DataReader.FromBuffer(buf);
            reader.ReadBytes(bytes);
            int stride = sb.PixelWidth * 4;
            int stepX = Math.Max(1, sb.PixelWidth / 30), stepY = Math.Max(1, sb.PixelHeight / 30);
            int cols = (sb.PixelWidth + stepX - 1) / stepX;
            int rows = (sb.PixelHeight + stepY - 1) / stepY;
            var alpha = new byte[cols * rows];
            var lightPx = new bool[cols * rows];
            int total = 0;
            for (int gy = 0; gy < rows; gy++)
            {
                int y = Math.Min(gy * stepY, sb.PixelHeight - 1);
                for (int gx = 0; gx < cols; gx++)
                {
                    int x = Math.Min(gx * stepX, sb.PixelWidth - 1);
                    int o = y * stride + x * 4;
                    if (o + 3 >= bytes.Length) continue;
                    byte b = bytes[o], g = bytes[o + 1], r = bytes[o + 2], a = bytes[o + 3];
                    int idx = gy * cols + gx;
                    alpha[idx] = a;
                    if (a < 128) continue;
                    total++;
                    // 接近白色且低饱和：浅色文字/图形；彩底白字（小米/LG）虽含白像素但被不透明彩底包围
                    int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    lightPx[idx] = (r + g + b) / 3.0 > 210 && (max - min) < 45;
                }
            }
            // 只统计紧邻透明背景的浅色像素：它们在浅色主题下会直接看不清，需要深色底衬
            int exposed = 0;
            for (int gy = 0; gy < rows; gy++)
            {
                for (int gx = 0; gx < cols; gx++)
                {
                    int idx = gy * cols + gx;
                    if (!lightPx[idx]) continue;
                    bool nearTransparent =
                        (gy == 0 || alpha[(gy - 1) * cols + gx] < 128) ||
                        (gy == rows - 1 || alpha[(gy + 1) * cols + gx] < 128) ||
                        (gx == 0 || alpha[gy * cols + gx - 1] < 128) ||
                        (gx == cols - 1 || alpha[gy * cols + gx + 1] < 128);
                    if (nearTransparent) exposed++;
                }
            }
            return total > 0 && exposed >= 10 && (double)exposed / total >= 0.05;
        }
        catch { return false; }
    }

    /// <summary>
    /// 主题自适应底衬：只在 logo 与当前主题背景同色（会看不清）时加反差底衬。
    /// 浅色 logo + 浅色主题 → 深色底衬；深色 logo + 深色主题 → 浅色底衬；其余不加。
    /// </summary>
    public static async Task ApplyLogoBackingAsync(Border backing, string? rel)
    {
        if (string.IsNullOrEmpty(rel))
        {
            backing.Background = null;
            backing.Padding = new Thickness(0);
            backing.CornerRadius = new CornerRadius(0);
            return;
        }
        bool light = await IsLightLogoAsync(rel);
        bool darkTheme = ThemeService.IsDark;
        bool needBacking = light == !darkTheme; // 浅色 logo 在浅色主题、深色 logo 在深色主题
        backing.Background = !needBacking ? null
            : light ? new SolidColorBrush(Color.FromArgb(225, 45, 55, 70))
                    : new SolidColorBrush(Color.FromArgb(215, 255, 255, 255));
        backing.Padding = needBacking ? new Thickness(6) : new Thickness(0);
        backing.CornerRadius = needBacking ? new CornerRadius(10) : new CornerRadius(0);
    }

    /// <summary>当前显示缩放（XamlRoot.RasterizationScale），由 MainWindow 初始化并随尺寸变化更新。</summary>
    public static double DisplayScale { get; set; } = 1.0;

    // 按（路径, DPI 换算后的解码高度）缓存，避免同一图标/LOGO 在页面切换时重复解码
    private static readonly Dictionary<(string Path, int PixelHeight), Microsoft.UI.Xaml.Media.ImageSource> ImageCache = new();

    public static Microsoft.UI.Xaml.Media.ImageSource? LoadImage(string rel, int decodePixelHeight = 0)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "resources", rel.Replace('/', '\\'));
            if (!File.Exists(path)) return null;
            // 按 DPI 换算成物理像素解码：既不浪费全尺寸解码，也不会在高分屏下欠采样变糊
            int px = decodePixelHeight > 0 ? Math.Max(1, (int)Math.Ceiling(decodePixelHeight * DisplayScale)) : 0;
            var key = (path, px);
            if (ImageCache.TryGetValue(key, out var cached)) return cached;
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            if (px > 0) bmp.DecodePixelHeight = px;
            bmp.UriSource = new Uri(path);
            ImageCache[key] = bmp;
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>低优先级预热常用徽章，避免首次滚动时同步创建/解码图片造成顿挫（需在 UI 线程调用）。</summary>
    public static void WarmupImages(params (string Rel, int Height)[] items)
    {
        foreach (var (rel, h) in items)
            if (!string.IsNullOrEmpty(rel)) LoadImage(rel, h);
    }

    /// <summary>
    /// 后台最低优先级顺序预读程序文件，把冷磁盘读与 Defender 首次扫描集中到启动空闲期，
    /// 避免首次滚动各页面时按需映射 DLL/PNG 造成顿挫。只读文件进系统缓存，不增加进程常驻内存。
    /// </summary>
    public static void WarmupDiskCache()
    {
        try
        {
            _ = Task.Run(() =>
            {
                try
                {
                    Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string root = AppContext.BaseDirectory;
                    var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { ".dll", ".pri", ".xbf", ".png", ".ico", ".winmd" };
                    byte[] buf = new byte[65536];
                    long total = 0;
                    int count = 0;
                    foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(root, f);
                        if (rel.StartsWith("config", StringComparison.OrdinalIgnoreCase) ||
                            rel.StartsWith("logs", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!exts.Contains(Path.GetExtension(f))) continue;
                        try
                        {
                            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                            int n;
                            while ((n = fs.Read(buf, 0, buf.Length)) > 0) total += n;
                            count++;
                        }
                        catch { }
                    }
                    CoVolt.Core.Interop.AppLog.Write(
                        $"disk cache warmup: {count} files {total / 1048576}MB in {sw.ElapsedMilliseconds}ms");
                }
                catch { }
            });
        }
        catch { }
    }

    /// <summary>显示 Win11 风格提示弹窗（不阻塞调用方，异步展示）。</summary>
    public static Task InfoAsync(Window owner, string title, string message) =>
        Dialogs.InfoAsync(owner, title, message);

    public static Task<bool> ConfirmAsync(Window owner, string title, string message, string primary, string close) =>
        Dialogs.ConfirmAsync(owner, title, message, primary, close, Dialogs.Win11DialogKind.Warning);
}

/// <summary>
/// 动态网格容器：按可用宽度自动计算列数（1..maxCols），所有子项等宽、按行排布；支持运行时追加/清空子项。
/// </summary>
public sealed class AdaptiveTileGrid : Grid
{
    private readonly double _minItemWidth;
    private readonly int _maxCols;
    private readonly double _spacing;
    private readonly List<FrameworkElement> _items = new();
    private int _cols = -1;
    private int _lastCount = -1;

    public AdaptiveTileGrid(double minItemWidth, int maxCols = 4, double spacing = 10)
    {
        _minItemWidth = Math.Max(40, minItemWidth);
        _maxCols = Math.Max(1, maxCols);
        _spacing = Math.Max(0, spacing);
        ColumnSpacing = _spacing;
        RowSpacing = _spacing;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        SizeChanged += (_, e) => { if (e.NewSize.Width > 0) Layout(e.NewSize.Width); };
    }

    public void Add(FrameworkElement item)
    {
        _items.Add(item);
        Children.Add(item);
        Layout(ActualWidth > 0 ? ActualWidth : double.NaN);
    }

    public void Clear()
    {
        _items.Clear();
        Children.Clear();
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        _cols = -1;
        _lastCount = -1;
    }

    private void Layout(double width)
    {
        int count = _items.Count;
        if (count == 0) return;
        int maxAllowed = Math.Min(_maxCols, count);
        int cols;
        if (double.IsNaN(width) || width <= 0)
            cols = maxAllowed;
        else
        {
            double step = _minItemWidth + _spacing;
            int raw = Math.Clamp((int)((width + _spacing) / step), 1, maxAllowed);
            cols = raw;
            // 24 DIP 迟滞：侧栏动画的临界宽度不会让列数反复跳变，
            // 同时宽度本身逐帧跟随平滑变化，不出现延迟重排的弹跳。
            if (_cols > 0 && raw != _cols)
            {
                if (raw > _cols && width < raw * step - _spacing + 24) cols = _cols;
                else if (raw < _cols && width > _cols * step - _spacing - 24) cols = _cols;
            }
        }
        int rows = (count + cols - 1) / cols;
        if (cols != _cols || count != _lastCount)
        {
            _cols = cols;
            _lastCount = count;
            ColumnDefinitions.Clear();
            RowDefinitions.Clear();
            for (int c = 0; c < cols; c++)
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < rows; r++)
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < count; i++)
            {
                Grid.SetColumn(_items[i], i % cols);
                Grid.SetRow(_items[i], i / cols);
                Grid.SetColumnSpan(_items[i], 1);
                Grid.SetRowSpan(_items[i], 1);
            }
        }
    }
}