using System.Globalization;
using CoVolt.WinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace CoVolt.WinUI.Controls;

/// <summary>
/// 全站统一数字输入框：标准 TextBox 占满整个控件（点击任意空白/数字都能直接聚焦编辑），
/// 右侧仅保留一条很窄的 22 DIP 上下微调条（不再使用 WinUI NumberBox 的 Inline 按钮模板，
/// 避免微调按钮/浮层抢占点击区域导致鼠标点不进文本框）。
/// 支持：聚焦选中完全交还 WinUI 原生（单击定位光标、Tab 不改选中）、直接键盘输入、Enter 提交、Esc 还原、↑/↓ 步进、右侧 ▲/▼ 点按与长按连发、
/// 失焦自动提交并夹取到 [Minimum, Maximum]。Value 与 NumberBox 语义保持一致，可代码赋值并触发 ValueChanged。
/// </summary>
public sealed class NumericBox : UserControl
{
    private readonly TextBox _edit;
    private readonly Border _up;
    private readonly Border _down;
    private double _min;
    private double _max;
    private readonly double _step;
    private readonly int _digits;
    private double _value;
    private bool _syncing;
    private bool _deleteLocked;
    private bool _pending;
    private readonly Border _frame;

    /// <summary>Value 变化时触发（用户输入提交、微调按钮、键盘步进或代码赋值均会触发；相同值不重复触发）。</summary>
    public event EventHandler? ValueChanged;

    /// <summary>用户每敲一个字符就触发（不提交、不改写文本），供实时待生效高亮使用。</summary>
    public event EventHandler? TextEdited;

    public NumericBox(double min, double max, double value, double step = 1, int digits = 0, double width = 116, string unit = "")
    {
        if (max < min) (min, max) = (max, min);
        _min = min;
        _max = max;
        _step = step > 0 ? step : 1;
        _digits = Math.Clamp(digits, 0, 6);
        _value = Coerce(value, 0);
        Width = Math.Max(104, width + 20);
        Height = 32;
        MinHeight = 32;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        IsTabStop = false;

        _edit = new TextBox
        {
            Name = "InputBox",
            MinHeight = 32,
            Height = 32,
            // 数字左对齐，上下内边距归零；垂直居中由 ApplyTextBoxVisualFixes 直接设到内部 ContentElement 上（强制居中，不靠 padding 估算）。
            // 右侧留出 26 DIP 给 22 DIP 微调条，避免文字与箭头相碰。
            Padding = new Thickness(10, 0, 26, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Left,
            FontFamily = Ui.AppFont,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, // 与处理器卡片数值一致
            FontSize = 14,
        };
        AutomationProperties.SetName(_edit, "Numeric input");
        _edit.Text = Format(_value);
        // WinUI TextBox 默认模板内部 ContentElement(ScrollViewer) 默认贴顶，且自带清除按钮（X）会与微调箭头重叠。
        // 延迟创建的卡片里 Loaded 时视觉树可能尚未生成，仅在 Loaded 设一次会漏掉，导致“不点击不居中、点击后才居中”；
        // 因此用 LayoutUpdated + ApplyTemplate 兜底，模板一就绪就设置并退订。
        _edit.ApplyTemplate();
        _edit.LayoutUpdated += OnEditLayoutUpdated;
        EnsureTextBoxVisualFixes();
        _edit.Loaded += (_, _) => EnsureTextBoxVisualFixes();
        _edit.TextChanged += (_, _) =>
        {
            EnsureTextBoxVisualFixes();
            if (!_syncing) TextEdited?.Invoke(this, EventArgs.Empty);
        };
        // 代码同步文本时（失焦提交/外部赋值）不允许 TextBox 发起带入视野请求，
        // 否则点击卡片间隙导致本框失焦提交会把整页滚回该输入框位置；用户主动聚焦不受影响。
        _edit.AddHandler(UIElement.BringIntoViewRequestedEvent,
            new Windows.Foundation.TypedEventHandler<UIElement, Microsoft.UI.Xaml.BringIntoViewRequestedEventArgs>((_, e) =>
            {
                // 代码同步文本、或点击卡片间隙导致本框失焦时，WinUI 会对 TextBox 发起
                // BringIntoViewRequested，把整页滚回这个输入框的位置；在事件冒泡到 ScrollViewer
                // 类处理器之前就地吞掉。用户主动聚焦（FocusState != Unfocused）时照常放行。
                // 请求发出时 TextBox 可能仍处于 Pointer 焦点（带入视野先于失焦完成），
                // 因此只放行键盘导航（FocusState.Keyboard），其余一概吞掉。
                if (_syncing || _edit.FocusState != FocusState.Keyboard) e.Handled = true;
            }), handledEventsToo: true);
        _edit.GotFocus += (_, _) =>
        {
            // 聚焦会切到 TextBox 的 ButtonVisible 状态，这里再压一次清除按钮，配合属性回调确保它永不显示。
            // 选中状态完全交还 WinUI 原生：鼠标单击定位光标，Tab 聚焦也不再全选。
            EnsureTextBoxVisualFixes();
        };
        _edit.LostFocus += (_, _) => CommitFromText();
        // handledEventsToo=true：TextBox 类处理器可能先吃掉 Enter/Up/Down，仍要保证提交与步进生效。
        _edit.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnEditKeyDown), handledEventsToo: true);

        _up = MakeSpinButton("\uE70E", +1);
        _down = MakeSpinButton("\uE70D", -1);
        var spin = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Width = 22,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
        };
        spin.Children.Add(_up);
        spin.Children.Add(_down);
        void SyncSpinEnabled()
        {
            spin.IsHitTestVisible = IsEnabled;
            foreach (var child in spin.Children)
                if (child is UIElement u) u.Opacity = IsEnabled ? 1 : 0.5;
        }
        IsEnabledChanged += (_, _) => SyncSpinEnabled();
        SyncSpinEnabled();

        var grid = new Grid();
        grid.Children.Add(_edit);
        if (!string.IsNullOrEmpty(unit))
        {
            // 单位显示在数字右侧、微调条左侧，不拦截点击；数字仍保持左对齐可编辑。
            grid.Children.Add(new TextBlock
            {
                Text = unit,
                FontSize = 12,
                Foreground = ThemeService.Brush("TextTertiaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 28, 0),
                IsHitTestVisible = false,
            });
        }
        grid.Children.Add(spin);
        // 待生效描边画在独立覆盖层，不包住 grid：Border 带 CornerRadius 时会按 BorderThickness 内缩裁剪子元素，
        // 包住固定 32px 高的 TextBox 会把其底边裁掉（非高亮输入框下边框消失）。
        _frame = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            Background = new SolidColorBrush(Colors.Transparent),
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        grid.Children.Add(_frame);
        Content = grid;
    }

    /// <summary>输入值与硬件实际值不一致时的“待生效”高亮（琥珀描边 + 淡底）。</summary>
    public bool Pending
    {
        get => _pending;
        set
        {
            if (_pending == value) return;
            _pending = value;
            _frame.BorderThickness = _pending ? new Thickness(1.5) : new Thickness(0);
            _frame.BorderBrush = _pending ? ThemeService.Brush("WarnBrush") : new SolidColorBrush(Colors.Transparent);
            _frame.Background = _pending ? ThemeService.Brush("PendingFillBrush") : new SolidColorBrush(Colors.Transparent);
        }
    }

    /// <summary>只读：已提交的数值，绝不触发 CommitFromText 或改写文本框。</summary>
    public double CommittedValue => _value;

    /// <summary>只读：当前正在编辑的草稿数值；空或非法返回 null，绝不改写文本框。</summary>
    public double? DraftValue
    {
        get
        {
            string text = (_edit.Text ?? "").Trim();
            return text.Length > 0 && TryParse(text, out double parsed) ? Coerce(parsed, _value) : null;
        }
    }

    /// <summary>当前数值（始终在 [Minimum, Maximum] 内，并已按显示小数位取整）。</summary>
    public double Value
    {
        // 读取时若文本框里还有未提交的编辑（例如输入后直接点击“应用”按钮，失焦事件尚未派发），
        // 先提交再返回，保证应用/自检/联动逻辑一定拿到用户刚输入的值。
        get { if (!_syncing) CommitFromText(); return _value; }
        set => SetValue(value, notify: true);
    }

    public double Minimum => _min;
    public double Maximum => _max;

    /// <summary>按机器实际寄存器单位动态调整范围（如 PL1/PL2 随 MSR 0x606 功率单位变化），
    /// 若当前值超出新范围则夹取并同步文本。</summary>
    public void SetRange(double min, double max)
    {
        if (max < min) (min, max) = (max, min);
        if (Math.Abs(min - _min) < 1e-9 && Math.Abs(max - _max) < 1e-9) return;
        _min = min; _max = max;
        double clamped = Coerce(_value, 0);
        if (Math.Abs(clamped - _value) > 1e-9) SetValue(clamped, notify: true);
    }

    private bool _visualFixesApplied;

    private void OnEditLayoutUpdated(object? sender, object e) => EnsureTextBoxVisualFixes();

    /// <summary>模板视觉树就绪后强制内容垂直居中、永久压制清除按钮；成功后退订 LayoutUpdated。</summary>
    private void EnsureTextBoxVisualFixes()
    {
        if (_visualFixesApplied) return;
        if (FindNamedDescendant<ScrollViewer>(_edit, "ContentElement") is null ||
            FindNamedDescendant<Button>(_edit, "DeleteButton") is null) return;
        SuppressBuiltInDeleteButton();
        _visualFixesApplied = true;
        _edit.LayoutUpdated -= OnEditLayoutUpdated;
    }

    /// <summary>直接修正 TextBox 内部视觉树：强制内容垂直居中，并永久压制自带清除按钮。</summary>
    private void SuppressBuiltInDeleteButton()
    {
        // WinUI TextBox 默认模板里的 ContentElement(ScrollViewer) 是 Stretch 且内容贴顶，
        // VerticalContentAlignment 对它不起作用；改为 Center 让内容按控件真实高度强制垂直居中。
        var content = FindNamedDescendant<ScrollViewer>(_edit, "ContentElement");
        if (content is not null) content.VerticalAlignment = VerticalAlignment.Center;

        var del = FindNamedDescendant<Button>(_edit, "DeleteButton");
        if (del is null) return;
        // WinUI TextBox 的 ButtonVisible/ButtonNotVisible 状态会在聚焦或输入时把 Visibility 改回 Visible，
        // 仅设一次 Collapsed 会被覆盖；注册属性回调把它永久锁死在 Collapsed，彻底消除与微调箭头的重叠。
        if (!_deleteLocked)
        {
            _deleteLocked = true;
            del.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (s, _) =>
            {
                if (s is UIElement u && u.Visibility != Visibility.Collapsed) u.Visibility = Visibility.Collapsed;
            });
        }
        del.Visibility = Visibility.Collapsed;
        del.Opacity = 0;
        del.Width = 0;
        del.MinWidth = 0;
        del.MaxWidth = 0;
        del.Height = 0;
        del.MinHeight = 0;
        del.Padding = new Thickness(0);
        del.BorderThickness = new Thickness(0);
        del.IsHitTestVisible = false;
        del.IsTabStop = false;
        del.AllowFocusOnInteraction = false;
        del.IsEnabled = false;
    }

    private static T? FindNamedDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T fe && fe.Name == name) return fe;
                var r = FindNamedDescendant<T>(c, name);
                if (r is not null) return r;
            }
        }
        catch { }
        return null;
    }

    /// <summary>轻量微调箭头：Border + TextBlock 替代 RepeatButton 模板（每实例省约 16 个视觉节点），保留点按与长按连发。</summary>
    private Border MakeSpinButton(string glyph, int direction)
    {
        var b = new Border
        {
            Width = 22,
            Height = 14,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 8,
                Foreground = ThemeService.Brush("TextSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            },
        };
        DispatcherTimer? delay = null, repeat = null;
        void Stop()
        {
            if (delay is not null) { delay.Stop(); delay.Tick -= OnDelay; delay = null; }
            if (repeat is not null) { repeat.Stop(); repeat.Tick -= OnRepeat; repeat = null; }
        }
        void Fire() { if (IsEnabled) { CommitFromText(); Step(direction); } }
        void OnDelay(object? s, object e)
        {
            Stop();
            repeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            repeat.Tick += OnRepeat;
            repeat.Start();
        }
        void OnRepeat(object? s, object e) => Fire();
        // 点按微调箭头不抢走文本框焦点：Border 本身不参与焦点，且仅处理左键。
        b.PointerPressed += (_, e) =>
        {
            if (!IsEnabled || e.GetCurrentPoint(b).Properties.IsRightButtonPressed) return;
            Stop();
            Fire();
            delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            delay.Tick += OnDelay;
            delay.Start();
        };
        b.PointerReleased += (_, _) => Stop();
        b.PointerCanceled += (_, _) => Stop();
        b.PointerExited += (_, _) => Stop();
        return b;
    }

    private void OnEditKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                CommitFromText();
                _edit.SelectAll();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                SyncText();
                _edit.SelectAll();
                e.Handled = true;
                break;
            case VirtualKey.Up:
                CommitFromText();
                Step(+1);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                CommitFromText();
                Step(-1);
                e.Handled = true;
                break;
        }
    }

    private void Step(int direction)
    {
        // 先按更高一位取整，避免 0.008 之类的小数步进累积二进制浮点误差。
        double next = Math.Round(_value + direction * _step, Math.Min(6, _digits + 3), MidpointRounding.AwayFromZero);
        SetValue(next, notify: true);
        if (_edit.FocusState != FocusState.Unfocused) _edit.SelectAll();
    }

    /// <summary>提交文本框里尚未确认的编辑（失焦/Enter 会自动调用；外部也可在读取数值前主动调用）。</summary>
    public void Commit() => CommitFromText();

    private void CommitFromText()
    {
        if (_syncing) return;
        string text = (_edit.Text ?? "").Trim();
        if (text.Length == 0 || !TryParse(text, out double parsed))
        {
            SyncText();
            return;
        }
        SetValue(parsed, notify: true);
    }

    private static bool TryParse(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        // 兼容逗号小数点与当前区域格式（例如 1,5 表示 1.5）。
        string alt = text.Replace(',', '.');
        if (double.TryParse(alt, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private void SetValue(double value, bool notify)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            SyncText();
            return;
        }
        double next = Coerce(value, _value);
        bool changed = Math.Abs(next - _value) > 1e-9;
        _value = next;
        SyncText();
        if (changed && notify) ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private double Coerce(double value, double fallback)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = fallback;
        value = Math.Clamp(value, _min, _max);
        double p = Math.Pow(10, _digits);
        return Math.Round(value * p, MidpointRounding.AwayFromZero) / p;
    }

    private string Format(double value) => value.ToString("F" + _digits, CultureInfo.InvariantCulture);

    private void SyncText()
    {
        // 根因修复：点击卡片间隙时本控件失焦 → CommitFromText → SetValue → SyncText。
        // 即使数值/文本完全没变，旧版也无条件写 _edit.Text，WinUI TextBox.Text 的 setter
        // 会发起 BringIntoViewRequested 把该输入框带入视野，导致页面从底部瞬间跳回该框所在位置。
        // 文本一致时直接返回，不触碰 TextBox.Text，从源头消除失焦提交引发的跳顶。
        string text = Format(_value);
        if (_edit.Text == text) return;
        _syncing = true;
        try { _edit.Text = text; }
        finally { _syncing = false; }
    }
}