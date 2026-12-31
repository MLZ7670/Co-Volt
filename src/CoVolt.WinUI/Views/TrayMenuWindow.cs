using CoVolt.Core.Interop;
using CoVolt.WinUI.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace CoVolt.WinUI.Views;

/// <summary>
/// 托盘右键菜单（重写版）：WinUI 3 原生 MenuFlyout + 点击位置锚定。
/// 行为与普通托盘应用一致：在鼠标点击的托盘图标旁边弹出（默认光标右下方，靠近屏幕右 / 下边缘时
/// 自动向左 / 向上翻转并夹紧到当前显示器工作区），不再固定死在屏幕右下角。
/// 菜单本体仍是原生 MenuFlyout（系统亚克力、圆角、阴影、弹出动画、悬停高亮），三项：
/// 显示主窗口 / 应用全部并卸载驱动 / 退出。
///
/// 锚点窗口为 1×1 全透明分层工具窗口（不渲染白点），只负责给 MenuFlyout 提供 XAML 根；
/// 内容左上对齐，避免默认居中对齐叠加初始窗口尺寸导致弹层偏移。已知 WinUI 锚点与弹层内容
/// 存在约 (2.0, 1.5) DIP 的阴影边距（按显示器 DPI 换算），据此反推出锚点窗口物理坐标。
///
/// 关闭策略：全局低级鼠标钩子（仅监听不拦截）负责菜单外点击；70 ms 定时器负责 Esc 与前台窗口
/// 切换；菜单内点击交给原生 MenuFlyoutItem 自行处理。关闭时统一卸载钩子并停止定时器。
/// </summary>
public sealed class TrayMenuWindow : Window
{
    public bool UsesNativeMenuFlyout => true;
    public bool UsesAcrylic => true;
    public int ItemCount => _items.Count;
    public bool IsOpenForSelfTest => _opened;
    public IReadOnlyList<string> MenuTexts => _texts;
    public FrameworkElement RootVisual => _host;

    private const int MenuWidthDip = 160;
    private const int MenuHeightDip = 90;
    private const int CursorGapDip = 4;      // 菜单与鼠标点击点之间的间距
    private const int ScreenMarginDip = 8;    // 距工作区边缘的最小留白
    private const double AnchorOffsetXDip = 2.0;
    private const double AnchorOffsetYDip = 1.5;

    private const int WhMouseLl = 14;
    private const int WmLeftButtonDown = 0x0201, WmRightButtonDown = 0x0204, WmMiddleButtonDown = 0x0207, WmXButtonDown = 0x020B;
    private const int VkEscape = 0x1B;
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x80000, WsExToolWindow = 0x80;
    private const int DwmwaNcRenderingPolicy = 2, DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34;

    private readonly Grid _host = new() { Width = 1, Height = 1, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly MenuFlyout _menu = new() { Placement = FlyoutPlacementMode.Bottom };
    private readonly List<string> _texts = new();
    private readonly List<MenuFlyoutItem> _items = new();

    private Action? _pendingAction;
    private bool _opened;
    private bool _closing;
    private bool _watchersRunning;
    private double _scale = 1.0;
    private RectInt32 _contentRect;
    private IntPtr _anchorHwnd;
    private IntPtr _foregroundAtOpen;
    private IntPtr _mouseHook;
    private LowLevelMouseProc? _mouseHookProc;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dismissTimer;

    public TrayMenuWindow(Action onShow, Action onApplyUnload, Action onQuit)
    {
        Title = "Co-Volt";
        ExtendsContentIntoTitleBar = false;
        ConfigureAnchorWindow();
        ThemeService.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            ThemeService.Changed -= OnThemeChanged;
            _opened = false;
            StopDismissWatchers();
        };

        _host.RequestedTheme = ThemeService.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _host.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _host.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; DismissFromOutside(); }
        };
        Content = _host;
        ApplyAnchorTransparency();
        try { AppWindow.Hide(); } catch { }

        AddMenuItem("显示主窗口", onShow);
        AddMenuItem("应用全部并卸载驱动", onApplyUnload);
        AddMenuItem("退出", onQuit);

        _menu.Opened += (_, _) =>
        {
            _opened = true;
            _foregroundAtOpen = GetForegroundWindow();
            StartDismissWatchers();
        };
        _menu.Closed += (_, _) =>
        {
            _opened = false;
            StopDismissWatchers();
            try { AppWindow.Hide(); } catch { }
            Action? action = _pendingAction;
            _pendingAction = null;
            DispatcherQueue.TryEnqueue(() =>
            {
                try { action?.Invoke(); } catch (Exception ex) { AppLog.Write("tray menu item error: " + ex); }
                CloseAnchor();
            });
        };
    }

    // ---------------- 窗口与菜单构建 ----------------

    private void ConfigureAnchorWindow()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter p)
            {
                p.SetBorderAndTitleBar(false, false);
                p.IsAlwaysOnTop = true;
                p.IsResizable = false;
                p.IsMaximizable = false;
                p.IsMinimizable = false;
            }
            AppWindow.IsShownInSwitchers = false;
            WindowMessageHook.SetToolWindow(this);
            _anchorHwnd = WindowNative.GetWindowHandle(this);
            AppWindow.Move(new PointInt32(-32000, -32000));
            AppWindow.Resize(new SizeInt32(1, 1));
        }
        catch (Exception ex) { AppLog.Write("tray menu init error: " + ex.Message); }
    }

    private void ApplyAnchorTransparency()
    {
        try
        {
            if (_anchorHwnd == IntPtr.Zero) return;
            long exStyle = GetWindowLongPtrW(_anchorHwnd, GwlExStyle).ToInt64();
            exStyle |= WsExLayered | WsExToolWindow;
            SetWindowLongPtrW(_anchorHwnd, GwlExStyle, new IntPtr(exStyle));
            SetLayeredWindowAttributes(_anchorHwnd, 0, 0, 2); // LWA_ALPHA=2, alpha=0 完全透明
            int disabled = 2; // DWMNCRP_DISABLED
            DwmSetWindowAttribute(_anchorHwnd, DwmwaNcRenderingPolicy, ref disabled, sizeof(int));
            int noRound = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(_anchorHwnd, DwmwaWindowCornerPreference, ref noRound, sizeof(int));
            uint none = 0xFFFFFFFE; // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(_anchorHwnd, DwmwaBorderColor, ref none, sizeof(uint));
        }
        catch { }
    }

    private void AddMenuItem(string text, Action action)
    {
        string translated = Loc.Tr(text);
        var item = new MenuFlyoutItem
        {
            Text = translated,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 12.5,
            Padding = new Thickness(8, 0, 8, 0),
            MinWidth = MenuWidthDip,
            MinHeight = 28,
        };
        item.Click += (_, _) => _pendingAction = action;
        _menu.Items.Add(item);
        _items.Add(item);
        _texts.Add(translated);
    }

    private void OnThemeChanged()
    {
        try
        {
            if (!_opened) _host.RequestedTheme = ThemeService.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        }
        catch { }
    }

    // ---------------- 弹出与定位 ----------------

    /// <summary>在鼠标点击的托盘图标位置（px, py，物理像素）旁边弹出菜单。</summary>
    public void ShowAt(int px, int py)
    {
        if (_closing || _opened) return;
        try
        {
            _scale = GetMonitorScale(px, py);
            DisplayArea area = DisplayArea.GetFromPoint(new PointInt32(px, py), DisplayAreaFallback.Nearest);
            RectInt32 wa = area.WorkArea;
            int menuW = (int)Math.Round(MenuWidthDip * _scale);
            int menuH = (int)Math.Round(MenuHeightDip * _scale);
            int gap = (int)Math.Round(CursorGapDip * _scale);
            int margin = (int)Math.Round(ScreenMarginDip * _scale);

            // 与系统托盘菜单一致：优先在光标右下方弹出；下方 / 右方空间不足时向上 / 向左翻转，
            // 最后夹紧到当前显示器工作区，确保不会越界或被任务栏遮挡。
            int left = px + gap;
            if (left + menuW > wa.X + wa.Width - margin) left = px - menuW - gap;
            left = Math.Clamp(left, wa.X + margin, Math.Max(wa.X + margin, wa.X + wa.Width - margin - menuW));

            int top = py + gap;
            if (top + menuH > wa.Y + wa.Height - margin) top = py - menuH - gap;
            top = Math.Clamp(top, wa.Y + margin, Math.Max(wa.Y + margin, wa.Y + wa.Height - margin - menuH));

            _contentRect = new RectInt32(left, top, menuW, menuH);
            int anchorX = left - (int)Math.Round(AnchorOffsetXDip * _scale);
            int anchorY = top - (int)Math.Round(AnchorOffsetYDip * _scale);

            AppWindow.Move(new PointInt32(anchorX, anchorY));
            AppWindow.Resize(new SizeInt32(1, 1));
            ApplyAnchorTransparency();
            Activate();

            if (_host.XamlRoot is not null && _host.IsLoaded)
            {
                OpenFlyout();
                return;
            }

            // 新建 Window 首次 Activate 后内容树还未 Loaded，此时 ShowAt 会抛 ArgumentException；
            // 等锚点 Loaded 再弹出，并用低优先级轮询兜底。
            RoutedEventHandler? onLoaded = null;
            onLoaded = (_, _) =>
            {
                _host.Loaded -= onLoaded;
                OpenFlyout();
            };
            _host.Loaded += onLoaded;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                foreach (int waitMs in new[] { 60, 120, 180 })
                {
                    await Task.Delay(waitMs);
                    if (_opened || _closing) return;
                    if (_host.XamlRoot is not null)
                    {
                        _host.Loaded -= onLoaded;
                        OpenFlyout();
                        return;
                    }
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Write("tray menu show error: " + ex);
            CloseAnchor();
        }
    }

    private void OpenFlyout()
    {
        if (_closing || _opened) return;
        try
        {
            _menu.ShowAt(_host, new Point(0, 0));
        }
        catch (Exception ex)
        {
            AppLog.Write("tray menu open error: " + ex);
            CloseAnchor();
        }
    }

    // ---------------- 自动关闭监听 ----------------

    private void StartDismissWatchers()
    {
        StopDismissWatchers();
        _watchersRunning = true;
        try
        {
            _mouseHookProc = OnLowLevelMouse;
            _mouseHook = SetWindowsHookExW(WhMouseLl, _mouseHookProc, GetModuleHandleW(null), 0);
            if (_mouseHook == IntPtr.Zero)
                AppLog.Write($"tray dismiss hook failed err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) { AppLog.Write("tray dismiss hook error: " + ex.Message); }

        try
        {
            _dismissTimer ??= DispatcherQueue.CreateTimer();
            _dismissTimer.Interval = TimeSpan.FromMilliseconds(70);
            _dismissTimer.Tick -= OnDismissTimerTick;
            _dismissTimer.Tick += OnDismissTimerTick;
            _dismissTimer.Start();
        }
        catch (Exception ex) { AppLog.Write("tray dismiss timer error: " + ex.Message); }
    }

    private void StopDismissWatchers()
    {
        _watchersRunning = false;
        try { _dismissTimer?.Stop(); } catch { }
        if (_mouseHook != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_mouseHook); } catch { }
            _mouseHook = IntPtr.Zero;
        }
        _mouseHookProc = null;
    }

    private void OnDismissTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_watchersRunning || !_opened || _closing) return;
        try
        {
            if ((GetAsyncKeyState(VkEscape) & 0x8000) != 0)
            {
                DismissFromOutside();
                return;
            }
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _foregroundAtOpen)
            {
                GetWindowThreadProcessId(fg, out uint pid);
                if (pid != (uint)Environment.ProcessId)
                {
                    DismissFromOutside();
                }
            }
        }
        catch { }
    }

    private IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _watchersRunning && _opened && !_closing)
        {
            int msg = wParam.ToInt32();
            if (msg is WmLeftButtonDown or WmRightButtonDown or WmMiddleButtonDown or WmXButtonDown)
            {
                var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                if (!IsPointInsideMenu(info.Point))
                {
                    POINT pt = info.Point;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_opened && !_closing)
                        {
                            DismissFromOutside();
                        }
                    });
                }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsPointInsideMenu(POINT pt)
    {
        int pad = (int)Math.Round(4 * _scale); // 给弹出层边缘 / 阴影留容差
        return pt.X >= _contentRect.X - pad && pt.X <= _contentRect.X + _contentRect.Width + pad
            && pt.Y >= _contentRect.Y - pad && pt.Y <= _contentRect.Y + _contentRect.Height + pad;
    }

    public void DismissFromOutside()
    {
        _pendingAction = null;
        StopDismissWatchers();
        try { if (_opened) _menu.Hide(); } catch { }
        CloseAnchor();
    }

    private void CloseAnchor()
    {
        if (_closing) return;
        _closing = true;
        StopDismissWatchers();
        try { AppWindow.Hide(); } catch { }
        DispatcherQueue.TryEnqueue(() => { try { Close(); } catch { } });
    }

    // ---------------- 预览（离屏自检） ----------------

    public FrameworkElement CreatePreviewVisual()
    {
        var presenter = new StackPanel
        {
            RequestedTheme = ThemeService.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            MinWidth = MenuWidthDip,
            Padding = new Thickness(4),
        };
        foreach (string text in _texts)
        {
            presenter.Children.Add(new Button
            {
                Content = text,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                FontSize = 12.5,
                MinHeight = 28,
            });
        }
        return presenter;
    }

    public void PreviewHoverForSelfTest(int index) { }

    // ---------------- Win32 ----------------

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public POINT Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint val, int size);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    private static double GetMonitorScale(int px, int py)
    {
        try
        {
            IntPtr mon = MonitorFromPoint(new POINT { X = px, Y = py }, 2);
            if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx >= 72)
                return dx / 96.0;
        }
        catch { }
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 72) return dpi / 96.0;
        }
        catch { }
        return 1.0;
    }
}