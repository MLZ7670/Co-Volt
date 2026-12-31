using CoVolt.App.Services;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace CoVolt.WinUI.Views;

/// <summary>应用内对话框（原生 WinUI ContentDialog）：风险提示、提示/确认、HSV 主题色取色器、实时限制原因详情。</summary>
public static class Dialogs
{
    /// <summary>仅 --dialog-anim 自检使用，便于按帧观察关闭动画。</summary>
    internal static ContentDialog? SelfTestDialog;

    public const string RiskText =
        "本软件仅提供软件层面修改（MSR / OC Mailbox）。\n如因参数设置不当导致蓝屏、死机或硬件损坏，风险由使用者自行承担。\n\n" +
        "继续使用即表示你已了解并自行承担相关风险。可在“设置”页关闭启动时的风险提示。";

    public const string RiskTextEn =
        "This software only makes software-level changes (MSR / OC Mailbox).\n" +
        "If improper settings cause a BSOD, freeze or hardware damage, you are responsible for the consequences.\n\n" +
        "Continued use means you understand and accept the risk. You can turn off the startup risk notice in Settings.";

    private static readonly string[] PresetColors =
    {
        "#FFB900", "#FF8C00", "#F7630C", "#CA5010", "#DA3B01", "#EF6950", "#D13438", "#E81123",
        "#E3008C", "#BF0077", "#C239B3", "#9A0089", "#0078D4", "#0063B1", "#6B69D6", "#8764B8",
        "#744DA9", "#0099BC", "#00B7C3", "#038387", "#00CC6A", "#10893E", "#7A7574", "#60CDFF",
        "#B146C2", "#E74856", "#767676",
    };

    public enum Win11DialogKind { Info, Warning, Error, Success }

    public static async Task<bool> ShowRiskAsync(Window owner)
    {
        try
        {
            if (owner.Content?.XamlRoot is null) return true;
            var panel = Ui.V(12);
            panel.Width = 456;
            panel.HorizontalAlignment = HorizontalAlignment.Stretch;
            var head = Ui.H(10);
            head.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 26, Foreground = Ui.B("WarnBrush") });
            head.Children.Add(Ui.T("风险提示", 18, semi: true));
            panel.Children.Add(head);
            panel.Children.Add(Ui.T(Loc.IsEnglish ? RiskTextEn : RiskText, 13.5));
            var dlg = new ContentDialog
            {
                XamlRoot = owner.Content.XamlRoot,
                Content = panel,
                PrimaryButtonText = Loc.Tr("同意并继续"),
                CloseButtonText = Loc.Tr("退出程序"),
                DefaultButton = ContentDialogButton.Primary,
            };
            PatchDialogAnimation(dlg);
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }
        catch { return true; }
    }

    /// <summary>Win11 弹窗信息（对应 WPF Win11Dialog.Info）。</summary>
    public static async Task InfoAsync(Window owner, string title, string message, string okText = "确定",
        Win11DialogKind kind = Win11DialogKind.Info)
    {
        try
        {
            if (owner.Content?.XamlRoot is null) return;
            var dlg = new ContentDialog
            {
                XamlRoot = owner.Content.XamlRoot,
                Title = Loc.Tr(title),
                Content = BuildMessageBody(message, kind),
                CloseButtonText = Loc.Tr(okText),
                DefaultButton = ContentDialogButton.Close,
            };
            PatchDialogAnimation(dlg);
            await dlg.ShowAsync();
        }
        catch { }
    }

    /// <summary>Win11 确认弹窗（对应 WPF Win11Dialog.Confirm）。</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message,
        string primaryText = "确定", string? closeText = "取消",
        Win11DialogKind kind = Win11DialogKind.Warning, bool dangerPrimary = false, bool defaultClose = false)
    {
        try
        {
            if (owner.Content?.XamlRoot is null) return false;
            var dlg = new ContentDialog
            {
                XamlRoot = owner.Content.XamlRoot,
                Title = Loc.Tr(title),
                Content = BuildMessageBody(message, kind),
                PrimaryButtonText = Loc.Tr(primaryText),
                CloseButtonText = Loc.Tr(closeText ?? "取消"),
                DefaultButton = (dangerPrimary || defaultClose) ? ContentDialogButton.Close : ContentDialogButton.Primary,
            };
            PatchDialogAnimation(dlg);
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }
        catch { return false; }
    }

    internal static FrameworkElement BuildMessageBody(string message, Win11DialogKind kind)
    {
        string glyph = kind switch
        {
            Win11DialogKind.Warning => "\uE7BA",
            Win11DialogKind.Error => "\uE783",
            Win11DialogKind.Success => "\uE73E",
            _ => "\uE946",
        };
        string key = kind switch
        {
            Win11DialogKind.Warning => "WarnBrush",
            Win11DialogKind.Error => "BadBrush",
            Win11DialogKind.Success => "GoodBrush",
            _ => "AccentTextBrush",
        };
        Color c = ThemeService.ColorOf(key);
        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0x26, c.R, c.G, c.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 18,
                Foreground = new SolidColorBrush(c),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var text = Ui.T(message, 14, "TextPrimaryBrush");
        text.LineHeight = 22;
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        text.VerticalAlignment = VerticalAlignment.Top;
        text.HorizontalAlignment = HorizontalAlignment.Stretch;
        text.Margin = new Thickness(0, 5, 0, 0);
        // 使用 Grid + 星号文本列（而不是横向 StackPanel）：横向 StackPanel 会给文本无限宽度导致不换行，
        // 长文案被 ContentDialog 右边界直接裁掉（如“启用 InpOutX64”警告正文第一行）。
        var row = new Grid { ColumnSpacing = 12, Width = 456, HorizontalAlignment = HorizontalAlignment.Stretch };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(badge);
        row.Children.Add(text);
        return row;
    }

    // Storyboard 动画（具备动画优先级，不会被 WinUI 视觉状态覆盖）：
    // 无缩放、180ms 淡入淡出 + 6 DIP 位移，开/关严格对称；
    // 新动画启动前先 Stop 旧动画，并在打开续体中检查关闭标记，避免快速开关时两个动画争抢同一属性。
    private static Storyboard? _activeAnim;
    private static readonly HashSet<ContentDialog> _closingDialogs = new();

    private static void RunDialogAnim(ContentDialog dlg, bool open, Action? done, FrameworkElement? targetArg)
    {
        try
        {
            var target = targetArg ?? FindDialogVisual(dlg);
            if (target is null) { done?.Invoke(); return; }
            try { _activeAnim?.Stop(); } catch { }
            target.Transitions = new TransitionCollection();
            if (target.RenderTransform is not CompositeTransform ct)
            {
                ct = new CompositeTransform();
                target.RenderTransform = ct;
            }
            ct.ScaleX = 1; ct.ScaleY = 1; ct.TranslateX = 0;
            var dur = TimeSpan.FromMilliseconds(180);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var sb = new Storyboard { Duration = dur };

            var op = new DoubleAnimation
            {
                From = open ? 0.0 : 1.0, To = open ? 1.0 : 0.0,
                Duration = dur, EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd,
            };
            Storyboard.SetTarget(op, target);
            Storyboard.SetTargetProperty(op, "Opacity");
            sb.Children.Add(op);

            var ty = new DoubleAnimation
            {
                From = open ? 6.0 : 0.0, To = open ? 0.0 : 6.0,
                Duration = dur, EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd,
            };
            Storyboard.SetTarget(ty, ct);
            Storyboard.SetTargetProperty(ty, "TranslateY");
            sb.Children.Add(ty);

            if (!open) sb.Completed += (_, _) => done?.Invoke();
            _activeAnim = sb;
            sb.Begin();
        }
        catch { done?.Invoke(); }
    }

    /// <summary>
    /// WinUI 3 ContentDialog 动画补丁：对弹窗卡片统一补一对对称的淡入 + 6 DIP 位移
    /// （打开 180ms / 关闭 180ms），关闭时通过 Closing 的 Deferral 等动画播完再真正关闭。
    /// </summary>
    private static void PatchDialogAnimation(ContentDialog dlg)
    {
        // 弹窗宿主画刷按应用/元素主题解析；显式锁定，避免主题切换瞬间打开的弹窗仍是浅色
        dlg.RequestedTheme = ThemeService.ElementTheme;
        // Loading 早于首次渲染：先压透明避免卡片先以不透明闪一帧造成“双闪”
        dlg.Loading += (_, _) => dlg.Opacity = 0;
        dlg.Closed += (_, _) => { dlg.Opacity = 1; _closingDialogs.Remove(dlg); SelfTestDialog = null; };
        SelfTestDialog = dlg;
        // WinUI 3 的 Opened 触发时 Popup 内 BackgroundElement 尚未进入视觉树，等模板就绪后再启动单次淡入
        dlg.Opened += async (_, _) =>
        {
            dlg.Opacity = 0;
            FrameworkElement? target = null;
            for (int i = 0; i < 15 && target is null; i++)
            {
                target = FindDialogVisual(dlg);
                if (target is null)
                {
                    try { await Task.Delay(16); } catch { break; }
                }
            }
            if (target is null || _closingDialogs.Contains(dlg)) { dlg.Opacity = 1; return; }
            dlg.Opacity = 1;
            RunDialogAnim(dlg, true, null, target);
        };
        dlg.Closing += (_, e) =>
        {
            _closingDialogs.Add(dlg);
            var deferral = e.GetDeferral();
            int done = 0;
            void Complete()
            {
                if (Interlocked.Exchange(ref done, 1) != 0) return;
                try { deferral.Complete(); } catch { }
            }
            RunDialogAnim(dlg, false, Complete, null);
            Task.Delay(350).ContinueWith(__ => Complete()); // 兜底：动画异常也不能让弹窗关不掉
        };
    }

    private static FrameworkElement? FindDialogVisual(DependencyObject root)
    {
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                // 只命中真正的弹窗卡片 BackgroundElement（圆角 8），不能命中外层铺满窗口的 Container，
                // 否则缩放/淡入会作用到整个弹窗遮罩层，表现为闪一下或看起来没有动画。
                if (c is Border b && b.Name == "BackgroundElement") return b;
                var found = FindDialogVisual(c);
                if (found is not null) return found;
            }
        }
        catch { }
        return null;
    }

    public static async Task<string?> PickColorAsync(Window owner, string initialHex, string title = "选择颜色")
    {
        try
        {
            if (owner.Content?.XamlRoot is null) return null;
            var root = BuildColorPickerContent(initialHex, out var getHex, out var validate);
            var dlg = new ContentDialog
            {
                XamlRoot = owner.Content.XamlRoot,
                Title = Loc.Tr(title),
                Content = root,
                PrimaryButtonText = Loc.Tr("确定"),
                CloseButtonText = Loc.Tr("取消"),
                DefaultButton = ContentDialogButton.Primary,
            };
            PatchDialogAnimation(dlg);
            dlg.PrimaryButtonClick += (_, args) => validate(args);
            return await dlg.ShowAsync() == ContentDialogResult.Primary ? getHex() : null;
        }
        catch { return null; }
    }

    /// <summary>HSV 取色器：饱和度/明度面板 + 色相条 + 十六进制/RGB + 预设色（完整移植 WPF 版 ColorPickerDialog）。</summary>
    internal static Grid BuildColorPickerContent(string initialHex, out Func<string> getHex, out Action<ContentDialogButtonClickEventArgs> validate)
    {
        string current = ThemeService.NormalizeHex(initialHex, "#0078D4");
        double hue = 0, sat = 0, val = 0;
        bool sync = false;

        var root = new Grid { Width = 440, RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 饱和度 / 明度面板 + 色相条 ----
        var picker = new Grid { Height = 200, ColumnSpacing = 12 };
        picker.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        picker.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

        var svGrid = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        var svBaseBrush = new SolidColorBrush(Colors.Red);
        var svBase = new Rectangle { IsHitTestVisible = false, Fill = svBaseBrush };
        var svWhite = new Rectangle { IsHitTestVisible = false };
        var svBlack = new Rectangle { IsHitTestVisible = false };
        var svCanvas = new Canvas { IsHitTestVisible = false };
        var svThumb = new Ellipse
        {
            Width = 14, Height = 14, Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 2,
            Fill = new SolidColorBrush(ThemeService.RawAccent),
        };
        svCanvas.Children.Add(svThumb);
        svGrid.Children.Add(svBase);
        svGrid.Children.Add(svWhite);
        svGrid.Children.Add(svBlack);
        svGrid.Children.Add(svCanvas);
        var svHost = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderBrush = Ui.B("CardStrokeBrush"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Colors.Transparent),
            Child = svGrid,
        };
        picker.Children.Add(svHost);

        var hueGrid = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        var hueBase = new Rectangle { IsHitTestVisible = false };
        var hueCanvas = new Canvas { IsHitTestVisible = false };
        var hueThumb = new Ellipse
        {
            Width = 18, Height = 8, Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 1.5,
            Fill = new SolidColorBrush(Colors.Red),
        };
        hueCanvas.Children.Add(hueThumb);
        hueGrid.Children.Add(hueBase);
        hueGrid.Children.Add(hueCanvas);
        var hueHost = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderBrush = Ui.B("CardStrokeBrush"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Colors.Transparent),
            Child = hueGrid,
        };
        Grid.SetColumn(hueHost, 1);
        picker.Children.Add(hueHost);
        var hueBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        foreach (var (offset, color) in new[]
                 {
                     (0.00, Color.FromArgb(255, 255, 0, 0)),
                     (0.17, Color.FromArgb(255, 255, 255, 0)),
                     (0.33, Color.FromArgb(255, 0, 255, 0)),
                     (0.50, Color.FromArgb(255, 0, 255, 255)),
                     (0.67, Color.FromArgb(255, 0, 0, 255)),
                     (0.83, Color.FromArgb(255, 255, 0, 255)),
                     (1.00, Color.FromArgb(255, 255, 0, 0)),
                 })
            hueBrush.GradientStops.Add(new GradientStop { Offset = offset, Color = color });
        hueBase.Fill = hueBrush;
        // 拖动时只改 Color，不每次重建画刷（高回报率鼠标下重建画刷会卡死 UI 线程）
        var svWhiteBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
            GradientStops = { new GradientStop { Offset = 0, Color = Colors.White }, new GradientStop { Offset = 1, Color = Colors.Red } },
        };
        var svBlackBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = { new GradientStop { Offset = 0, Color = Color.FromArgb(0, 0, 0, 0) }, new GradientStop { Offset = 1, Color = Colors.Black } },
        };
        var svThumbBrush = new SolidColorBrush(ThemeService.RawAccent);
        var hueThumbBrush = new SolidColorBrush(Colors.Red);
        var previewBrush = new SolidColorBrush(ThemeService.ParseHex(current, ThemeService.RawAccent));
        svWhite.Fill = svWhiteBrush;
        svBlack.Fill = svBlackBrush;
        svThumb.Fill = svThumbBrush;
        hueThumb.Fill = hueThumbBrush;

        // ---- 预览 + HEX + RGB ----
        var preview = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(6),
            BorderBrush = Ui.B("CardStrokeBrush"), BorderThickness = new Thickness(1),
            Background = previewBrush,
        };
        var hexBox = Ui.Edit(current, "#RRGGBB", 124);
        hexBox.MaxLength = 7;
        // 可编辑 R / G / B 三个 0~255 数值框，与十六进制及取色面板双向同步
        TextBox[] rgbBoxes = new TextBox[3];
        var rgbRow = Ui.H(4);
        rgbRow.VerticalAlignment = VerticalAlignment.Center;
        for (int i = 0; i < 3; i++)
        {
            var tag = Ui.T(new[] { "R", "G", "B" }[i], 12.5, "TextSecondaryBrush", wrap: false);
            tag.VerticalAlignment = VerticalAlignment.Center;
            rgbBoxes[i] = Ui.Edit("0", "", 44);
            rgbBoxes[i].MaxLength = 3;
            rgbBoxes[i].VerticalAlignment = VerticalAlignment.Center;
            rgbRow.Children.Add(tag);
            rgbRow.Children.Add(rgbBoxes[i]);
        }
        var infoRow = Ui.H(10);
        infoRow.Children.Add(preview);
        infoRow.Children.Add(hexBox);
        infoRow.Children.Add(rgbRow);
        Grid.SetRow(infoRow, 1);
        root.Children.Add(picker);
        root.Children.Add(infoRow);

        // ---- 预设色 ----
        var presetLabel = Ui.Muted("预设颜色", 12.5);
        Grid.SetRow(presetLabel, 2);
        var wrap = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        Grid.SetRow(wrap, 3);

        Color CurrentColor()
        {
            var c = HsvToRgb(hue, sat, val);
            return Color.FromArgb(255, c.R, c.G, c.B);
        }

        void PositionThumbs()
        {
            double w = svGrid.ActualWidth, h = svGrid.ActualHeight;
            if (w > 0 && h > 0)
            {
                double x = sat * w - svThumb.Width / 2;
                double y = (1 - val) * h - svThumb.Height / 2;
                Canvas.SetLeft(svThumb, x);
                Canvas.SetTop(svThumb, y);
            }
            double hh = hueGrid.ActualHeight;
            if (hh > 0)
            {
                double y = hue / 360.0 * hh - hueThumb.Height / 2;
                Canvas.SetTop(hueThumb, y);
            }
        }

        void UpdateVisuals(bool skipHexBox = false, bool skipRgbBoxes = false)
        {
            Color pure = HsvToRgb(hue, 1, 1);
            svBaseBrush.Color = pure;
            svWhiteBrush.GradientStops[1].Color = pure;
            var cur = CurrentColor();
            svThumbBrush.Color = cur;
            hueThumbBrush.Color = pure;
            previewBrush.Color = cur;
            PositionThumbs();
            if (!skipRgbBoxes)
            {
                string[] texts = { cur.R.ToString(), cur.G.ToString(), cur.B.ToString() };
                sync = true;
                for (int i = 0; i < 3; i++)
                    if (rgbBoxes[i].Text != texts[i]) rgbBoxes[i].Text = texts[i];
                sync = false;
            }
            if (!skipHexBox)
            {
                string hex = ThemeService.Hex(cur);
                sync = true;
                if (hexBox.Text != hex) hexBox.Text = hex;
                sync = false;
            }
        }

        void SetFromColor(Color c)
        {
            (double h, double s, double v) = RgbToHsv(c);
            if (h >= 0) hue = h;
            sat = s;
            val = v;
            UpdateVisuals();
        }

        // 初始颜色（在挂接事件前完成，避免首次同步回环）
        {
            var c0 = ThemeService.ParseHex(current, ThemeService.RawAccent);
            (double h0, double s0, double v0) = RgbToHsv(c0);
            if (h0 >= 0) hue = h0;
            sat = s0;
            val = v0;
            UpdateVisuals();
        }

        // 预设色板：用 Border 自绘色块，避免 Button 默认 PointerOver 半透明层盖掉色块本色、ToolTip 遮挡相邻色块
        foreach (var hex in PresetColors)
        {
            Color sc = ThemeService.ParseHex(hex, ThemeService.RawAccent);
            var sw = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(sc),
                BorderBrush = Ui.B("CardStrokeBrush"), BorderThickness = new Thickness(1),
                Tag = hex,
            };
            sw.PointerEntered += (_, _) =>
            {
                sw.BorderBrush = new SolidColorBrush(Colors.White);
                sw.BorderThickness = new Thickness(2);
            };
            sw.PointerExited += (_, _) =>
            {
                sw.BorderBrush = Ui.B("CardStrokeBrush");
                sw.BorderThickness = new Thickness(1);
            };
            sw.PointerPressed += (_, e) =>
            {
                SetFromColor(sc);
                e.Handled = true;
            };
            wrap.Children.Add(sw);
        }
        root.Children.Add(presetLabel);
        root.Children.Add(wrap);

        // ---- 指针拖动（捕获指针，拖出面板仍跟手）----
        bool svDrag = false, hueDrag = false;
        long lastMoveTicks = 0;
        void ThrottledUpdate()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now - lastMoveTicks < System.Diagnostics.Stopwatch.Frequency / 60) return;
            lastMoveTicks = now;
            UpdateVisuals();
        }
        void UpdateSv(Point p)
        {
            double w = Math.Max(1, svGrid.ActualWidth), h = Math.Max(1, svGrid.ActualHeight);
            sat = Math.Clamp(p.X / w, 0, 1);
            val = Math.Clamp(1 - p.Y / h, 0, 1);
            ThrottledUpdate();
        }
        void UpdateHue(Point p)
        {
            double h = Math.Max(1, hueGrid.ActualHeight);
            hue = Math.Clamp(p.Y / h, 0, 1) * 360;
            ThrottledUpdate();
        }
        svGrid.PointerPressed += (_, e) =>
        {
            svDrag = true;
            svGrid.CapturePointer(e.Pointer);
            UpdateSv(e.GetCurrentPoint(svGrid).Position);
            e.Handled = true;
        };
        svGrid.PointerMoved += (_, e) =>
        {
            if (svDrag) UpdateSv(e.GetCurrentPoint(svGrid).Position);
        };
        void EndSv(PointerRoutedEventArgs e)
        {
            if (!svDrag) return;
            svDrag = false;
            svGrid.ReleasePointerCapture(e.Pointer);
        }
        svGrid.PointerReleased += (_, e) => EndSv(e);
        svGrid.PointerCaptureLost += (_, _) => svDrag = false;
        svGrid.SizeChanged += (_, _) => PositionThumbs();

        hueGrid.PointerPressed += (_, e) =>
        {
            hueDrag = true;
            hueGrid.CapturePointer(e.Pointer);
            UpdateHue(e.GetCurrentPoint(hueGrid).Position);
            e.Handled = true;
        };
        hueGrid.PointerMoved += (_, e) =>
        {
            if (hueDrag) UpdateHue(e.GetCurrentPoint(hueGrid).Position);
        };
        hueGrid.PointerReleased += (_, e) =>
        {
            if (!hueDrag) return;
            hueDrag = false;
            hueGrid.ReleasePointerCapture(e.Pointer);
        };
        hueGrid.PointerCaptureLost += (_, _) => hueDrag = false;
        hueGrid.SizeChanged += (_, _) => PositionThumbs();

        for (int i = 0; i < 3; i++)
        {
            int channel = i;
            rgbBoxes[channel].TextChanged += (_, _) =>
            {
                if (sync) return;
                int[] vals = new int[3];
                for (int k = 0; k < 3; k++)
                    if (!int.TryParse(rgbBoxes[k].Text.Trim(), out vals[k])) return;
                var c = Color.FromArgb(255,
                    (byte)Math.Clamp(vals[0], 0, 255),
                    (byte)Math.Clamp(vals[1], 0, 255),
                    (byte)Math.Clamp(vals[2], 0, 255));
                current = ThemeService.Hex(c);
                (double h, double sv, double v) = RgbToHsv(c);
                if (h >= 0) hue = h;
                sat = sv;
                val = v;
                UpdateVisuals(skipRgbBoxes: true);
            };
            rgbBoxes[channel].LosingFocus += (_, _) =>
            {
                if (sync) return;
                sync = true;
                try
                {
                    var c = ThemeService.ParseHex(current, ThemeService.RawAccent);
                    rgbBoxes[0].Text = c.R.ToString();
                    rgbBoxes[1].Text = c.G.ToString();
                    rgbBoxes[2].Text = c.B.ToString();
                }
                finally { sync = false; }
            };
        }

        hexBox.TextChanged += (_, _) =>
        {
            if (sync) return;
            string t = ThemeService.NormalizeHex(hexBox.Text, "");
            if (t.Length != 7) return;
            var c = ThemeService.ParseHex(t, ThemeService.RawAccent);
            current = t;
            (double h, double s, double v) = RgbToHsv(c);
            if (h >= 0) hue = h;
            sat = s;
            val = v;
            UpdateVisuals(skipHexBox: true);
        };

        getHex = () => ThemeService.NormalizeHex(hexBox.Text, current);
        validate = args =>
        {
            string t = ThemeService.NormalizeHex(hexBox.Text, "");
            if (t.Length != 7)
            {
                args.Cancel = true;
                hexBox.PlaceholderText = Loc.Tr("请输入 #RRGGBB 格式");
            }
            else
            {
                current = t;
                hexBox.Text = t;
            }
        };
        return root;
    }

    public static async Task ShowLimitReasonsAsync(Window owner, AppState state)
    {
        try
        {
            if (owner.Content?.XamlRoot is null) return;
            var view = new LimitReasonsView(state);
            var dlg = new ContentDialog
            {
                XamlRoot = owner.Content.XamlRoot,
                Title = Loc.Tr("限制原因详情"),
                Content = view,
                PrimaryButtonText = Loc.Pick("清除历史记录（含硬件 log 位）", "Clear history (incl. HW log)"),
                SecondaryButtonText = Loc.Tr("清除统计"),
                CloseButtonText = Loc.Tr("关闭"),
                DefaultButton = ContentDialogButton.None,
            };
            // 三个按钮统一样式（白色默认按钮），关闭按钮不再因默认按钮而高亮成深色。
            try
            {
                if (Application.Current.Resources.TryGetValue("DefaultButtonStyle", out object? style) && style is Style plain)
                {
                    dlg.PrimaryButtonStyle = plain;
                    dlg.SecondaryButtonStyle = plain;
                    dlg.CloseButtonStyle = plain;
                }
            }
            catch { }
            // 打开 / 关闭均使用 ContentDialog 原生对称动效，不再单独加打开动画导致进出不一致。
            try
            {
                dlg.Resources["ContentDialogMaxWidth"] = 700.0;
                dlg.Resources["ContentDialogMinWidth"] = 620.0;
            }
            catch { }
            PatchDialogAnimation(dlg);
            dlg.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                state.ResetLimitHistory();
                state.ResetLimitCounts();
                view.RefreshNow();
            };
            dlg.SecondaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                state.ResetLimitCounts();
                view.RefreshNow();
            };
            await dlg.ShowAsync();
            view.DisposeTimer();
        }
        catch { }
    }

    /// <summary>离屏自检：构建各对话框内容但不显示，确认 XAML 控件可正常实例化。</summary>
    public static List<string> SelfTest(AppState state)
    {
        var errors = new List<string>();
        try
        {
            var cp = BuildColorPickerContent("#60CDFF", out var getHex, out _);
            if (cp is null || getHex() != "#60CDFF") errors.Add("ColorPicker root invalid");
        }
        catch (Exception ex) { errors.Add("ColorPicker: " + ex.Message); }
        try
        {
            var view = new LimitReasonsView(state);
            view.RefreshNow();
            view.DisposeTimer();
        }
        catch (Exception ex) { errors.Add("LimitReasons: " + ex.Message); }
        try
        {
            if (RiskText.Length < 30) errors.Add("RiskText empty");
            _ = BuildMessageBody("自检消息", Win11DialogKind.Warning);
            var usageText = UsageWindow.BodyText();
            if (usageText.Length < 200) errors.Add("UsageWindow body too short");
        }
        catch (Exception ex) { errors.Add("UsageWindow text: " + ex.Message); }
        return errors;
    }

    // ---------------- HSV / RGB 工具 ----------------

    private static (double h, double s, double v) RgbToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        if (d <= 1e-9) return (-1, 0, max);
        double h = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, d / max, max);
    }

    private static Color HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromArgb(255,
            (byte)Math.Round(Math.Clamp(r + m, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(g + m, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(b + m, 0, 1) * 255));
    }
}