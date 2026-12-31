using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CoVolt.Osd;

/// <summary>
/// 与 ThinkBookToolkit 同机制的 WPF 悬浮监控窗：
/// DWM 逐像素透明合成（不用 AllowsTransparency，避免 DPI 变更死锁）、
/// 扩展样式不抢焦点、WS_EX_TRANSPARENT 鼠标穿透、DragMove 原生拖动（零逐帧 CPU 开销）。
/// </summary>
public sealed class OsdOverlay : Window
{
    private const int GwlExStyle = -20;
    private const int WmStyleChanging = 0x007C;
    private const int WmWindowPosChanging = 0x0046;
    private const int WmDwmCompositionChanged = 0x031E;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 2;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010, SwpShowWindow = 0x0040;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const double EdgeSnapThreshold = 10; // DIP，拖动过程中实时吸附到屏幕边缘
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    private HwndSource? _source;
    private bool _clickThrough;
    private bool _ready;
    private bool _dragging;
    private OsdConfig _cfg;
    private readonly bool _chinese;
    private readonly Dictionary<string, TextBlock> _values = new();
    private readonly Dictionary<string, FrameworkElement> _rows = new();
    private Border? _card;
    private TextBlock? _tempText;
    private SolidColorBrush _valueBrush = Brushes.White, _warnBrush = Brushes.Yellow, _hotBrush = Brushes.Red;
    private readonly FontFamily _font;

    public event Action<double, double>? PositionChanged;

    public OsdOverlay(OsdConfig cfg, bool chinese)
    {
        _cfg = cfg;
        _chinese = chinese;
        _font = new FontFamily(chinese ? "Microsoft YaHei UI" : "Segoe UI");
        Title = "Co-Volt OSD";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        IsHitTestVisible = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _ready = true;
            RestorePosition();
            EscalateZOrder();
        };
        PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        LocationChanged += (_, _) => { };
        Closed += (_, _) =>
        {
            _source?.RemoveHook(WndProc);
            _source = null;
        };

        BuildContent();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
        ApplyCompositedBackground();
        ApplyOverlayStyles();
        EscalateZOrder();
    }

    private void ApplyCompositedBackground()
    {
        if (_source?.CompositionTarget is not { } target) return;
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        int hr = DwmExtendFrameIntoClientArea(_source.Handle, ref margins);
        target.BackgroundColor = hr >= 0 ? Colors.Transparent : SystemColors.WindowColor;
    }

    private int OverlayStyles(int style)
    {
        style |= WsExToolWindow | WsExNoActivate;
        return _clickThrough ? style | WsExTransparent | WsExLayered : style & ~(WsExTransparent | WsExLayered);
    }

    private void ApplyOverlayStyles()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int ex = GetWindowLongPtr(handle, GwlExStyle).ToInt32();
        int wanted = OverlayStyles(ex);
        if (wanted != ex) SetWindowLongPtr(handle, GwlExStyle, new IntPtr(wanted));
        if (_clickThrough) SetLayeredWindowAttributes(handle, 0, 255, LwaAlpha);
    }

    private void EscalateZOrder((int X, int Y)? pixelPosition = null)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        _ = SetWindowPos(handle, HwndTopmost,
            pixelPosition?.X ?? 0, pixelPosition?.Y ?? 0, 0, 0,
            SwpNoSize | SwpNoActivate | (pixelPosition.HasValue ? 0 : SwpNoMove));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmStyleChanging && wParam.ToInt32() == GwlExStyle)
        {
            var s = Marshal.PtrToStructure<StyleStruct>(lParam);
            s.StyleNew = OverlayStyles(s.StyleNew);
            Marshal.StructureToPtr(s, lParam, false);
            handled = true;
        }
        else if (msg == WmWindowPosChanging)
        {
            var p = Marshal.PtrToStructure<WindowPosition>(lParam);
            p.Flags |= (int)SwpNoActivate;
            if (_dragging && (p.Flags & SwpNoMove) == 0 && p.Width > 0 && p.Height > 0)
                SnapWindowPos(ref p);
            Marshal.StructureToPtr(p, lParam, false);
            handled = true;
        }
        else if (msg == WmDwmCompositionChanged)
        {
            ApplyCompositedBackground();
        }
        else if ((uint)msg == TaskbarCreatedMessage)
        {
            ApplyOverlayStyles();
            EscalateZOrder();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void BuildContent()
    {
        _values.Clear();
        _rows.Clear();
        var cfg = _cfg;
        int fontSize = Math.Clamp(cfg.FontSize, 10, 36);
        int labelSize = Math.Clamp(cfg.LabelFontSize, 10, 36);
        byte alpha = (byte)Math.Round(Math.Clamp(cfg.Opacity, 0, 100) * 255.0 / 100.0);
        var labelColor = new SolidColorBrush(OsdConfig.ParseHex(cfg.LabelColor, OsdConfig.DefaultLabel));
        _valueBrush = new SolidColorBrush(OsdConfig.ParseHex(cfg.ValueColor, OsdConfig.DefaultValue));
        _warnBrush = new SolidColorBrush(OsdConfig.ParseHex(cfg.WarnColor, OsdConfig.DefaultWarn));
        _hotBrush = new SolidColorBrush(OsdConfig.ParseHex(cfg.HotColor, OsdConfig.DefaultHot));
        var bg = OsdConfig.ParseHex(cfg.BgColor, OsdConfig.DefaultBg);
        _clickThrough = cfg.Lock;

        // 横排 / 竖排切换，均无软件 Logo / 标题
        Panel itemsPanel = _cfg.Vertical
            ? new StackPanel()
            : new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var key in cfg.Items)
        {
            var def = OsdLabels.Items.FirstOrDefault(x => x.Key == key);
            if (def.Key is null) continue;
            var lab = new TextBlock
            {
                Text = _chinese ? def.Zh : def.En,
                FontFamily = _font, FontSize = labelSize,
                Foreground = labelColor, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, _cfg.Vertical ? 14 : 6, 0),
            };
            var val = new TextBlock
            {
                Text = "--", FontFamily = _font, FontSize = fontSize,
                FontWeight = FontWeights.SemiBold, Foreground = _valueBrush,
                TextAlignment = TextAlignment.Right,
                HorizontalAlignment = _cfg.Vertical ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            FrameworkElement row;
            if (_cfg.Vertical)
            {
                var g = new Grid
                {
                    Margin = new Thickness(0, 2, 0, 2),
                    MinWidth = Math.Max(205, labelSize * 8.0 + fontSize * 8.0 + 30),
                };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(lab, 0); Grid.SetColumn(val, 1);
                g.Children.Add(lab); g.Children.Add(val);
                row = g;
            }
            else
            {
                var sp = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 16, 4),
                };
                sp.Children.Add(lab); sp.Children.Add(val);
                row = sp;
            }
            itemsPanel.Children.Add(row);
            _values[def.Key] = val;
            _rows[def.Key] = row;
            if (def.Key == "temp") _tempText = val;
        }

        _card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B)),
            CornerRadius = new CornerRadius(10),
            Padding = _cfg.Vertical ? new Thickness(12, 11, 12, 3) : new Thickness(12, 8, 4, 4),
            Child = itemsPanel,
        };
        Content = _card;
        ApplyOverlayStyles();
    }

    public void ApplyConfig(OsdConfig cfg)
    {
        _cfg = cfg;
        BuildContent();
        UpdateLayout();
        RestorePosition();
        EscalateZOrder();
    }

    public void Update(Dictionary<string, string> values, int tempC)
    {
        if (!IsLoaded) return;
        foreach (var (key, tb) in _values)
            tb.Text = values.GetValueOrDefault(key, "--");
        if (_rows.TryGetValue("eavg", out var row))
            row.Visibility = values.GetValueOrDefault("has_e") == "1" ? Visibility.Visible : Visibility.Collapsed;
        if (_tempText is not null)
            _tempText.Foreground = tempC > 90 ? _hotBrush : tempC >= 70 ? _warnBrush : _valueBrush;
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_clickThrough || e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        // 与 TBT 一致：按下即进入系统原生模态移动循环，拖动期间零逐帧 Win32/XAML 开销
        _dragging = true;
        try { DragMove(); } catch { }
        finally { _dragging = false; }
        PositionChanged?.Invoke(Left, Top);
    }

    /// <summary>
    /// 拖动过程中实时吸附：在 WM_WINDOWPOSCHANGING 内修正系统即将应用的物理像素坐标，
    /// 不额外 SetWindowPos，因此不会抖动也不增加 CPU 占用；按窗口中心选当前显示器工作区。
    /// </summary>
    private void SnapWindowPos(ref WindowPosition pos)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double threshold = EdgeSnapThreshold * (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1);
        var center = new NativePoint { X = pos.X + pos.Width / 2, Y = pos.Y + pos.Height / 2 };
        var monitor = MonitorFromPoint(center, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var wa = info.WorkArea;

        if (Math.Abs(pos.X - wa.Left) <= threshold) pos.X = wa.Left;
        else if (Math.Abs(wa.Right - (pos.X + pos.Width)) <= threshold) pos.X = wa.Right - pos.Width;

        if (Math.Abs(pos.Y - wa.Top) <= threshold) pos.Y = wa.Top;
        else if (Math.Abs(wa.Bottom - (pos.Y + pos.Height)) <= threshold) pos.Y = wa.Bottom - pos.Height;
    }

    private void RestorePosition()
    {
        if (!_ready) return;
        double x = _cfg.X ?? -1, y = _cfg.Y ?? -1;
        if (!IsOnAnyScreen(x, y))
        {
            var wa = SystemParameters.WorkArea;
            x = wa.Right - ActualWidth - 16;
            y = wa.Top + 16;
        }
        Left = x;
        Top = y;
    }

    private static bool IsOnAnyScreen(double x, double y)
    {
        if (x < 0 && y < 0) return false;
        return x >= SystemParameters.VirtualScreenLeft - 50 &&
               x <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
               y >= SystemParameters.VirtualScreenTop - 50 &&
               y <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StyleStruct { public int StyleOld; public int StyleNew; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public IntPtr Window, InsertAfter;
        public int X, Y, Width, Height, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
