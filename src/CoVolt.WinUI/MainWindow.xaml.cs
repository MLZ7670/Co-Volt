using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Config;
using CoVolt.Core.Interop;
using CoVolt.Core.Msr;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using CoVolt.WinUI.Views;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using WinColor = Windows.UI.Color;

namespace CoVolt.WinUI;

/// <summary>WinUI 3 主窗口：Mica 背景 + 原生 NavigationView + Entrance 页面过渡 + 页面缓存 + 托盘 + 状态栏。</summary>
public sealed partial class MainWindow : Window
{
    private readonly AppState _state;
    private readonly int _startPage;
    private readonly string _command;
    private readonly Dictionary<int, PageBase> _pages = new();
    private TrayIcon? _tray;
    private TrayMenuWindow? _trayMenu;
    private WindowMessageHook? _msgHook;
    private DispatcherQueueTimer? _systemThemeTimer;
    private DispatcherQueueTimer? _winGeomTimer;
    // 每帧徽章补偿的缓存：避免每帧反射查字段和遍历视觉树
    private static readonly System.Reflection.FieldInfo? CpuBadgeField =
        typeof(OverviewPage).GetField("_cpuBadge",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private FrameworkElement? _cachedContentRoot;
    private bool _badgeHookActive;
    private bool _quitting;
    private bool _micaSupported;
    private ThemeMicaBackdrop? _micaBackdrop;
    private bool _suppressNav;
    private bool _selfTest;
    private bool _hiddenToTray;
    private int _currentIndex = -1;
    private int _prevIndex = 0;
    private bool _lastMinimal;
    private bool _suppressDriverClick;

    private const int SettingsIndex = 8;

    private static readonly Type[] PageTypes =
    {
        typeof(OverviewPage), typeof(MonitorPage), typeof(VoltagePage), typeof(PowerPage), typeof(VfPage),
        typeof(OcMailboxPage), typeof(MachinePage), typeof(HardwarePage), typeof(SettingsPage), typeof(GlossaryPage),
    };

    public MainWindow(AppState state, int startPage, string command)
    {
        _state = state;
        _startPage = Math.Clamp(startPage, 0, PageTypes.Length - 1);
        _command = command ?? "";
        InitializeComponent();
        // 浮层已打开时，再点按钮必定关闭（带缩回按钮动画，避免轻 dismiss 偶发失效导致关不掉）
        DriverStatusButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            if (DriverStatusPopup.IsOpen)
            {
                _suppressDriverClick = true;
                CloseDriverStatusPopup();
            }
        }), handledEventsToo: true);
        // 点击浮层/按钮以外的窗口区域时，以同样动画收起（替代系统 LightDismiss，保证关闭也有动画）
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!DriverStatusPopup.IsOpen || _driverPopupClosing) return;
            if (e.OriginalSource is DependencyObject src && IsInsideDriverHost(src)) return;
            CloseDriverStatusPopup();
        }), handledEventsToo: true);
        Activated += (_, _) => { if (DriverStatusPopup.IsOpen && !_driverPopupClosing) CloseDriverStatusPopup(); };
        // 快速连点按钮时吞掉双击事件，绝不冒泡成标题栏双击最大化
        DriverStatusButton.AddHandler(UIElement.DoubleTappedEvent,
            new Microsoft.UI.Xaml.Input.DoubleTappedEventHandler((_, e) => e.Handled = true), handledEventsToo: true);
        // 沿用系统默认字体（Segoe UI 系列）；这里给所有开关装短单击补丁（覆盖动态创建的页面控件）
        Root.Loaded += (_, _) => { Ui.PatchFastClickToggles(Root); Ui.PatchComboCursor(Root); };
        // 只设置一次 Nav.Resources：WinUI 在窗口首次布局后资源字典会被占用，再写入会抛 COMException(0x800F0902)，
        // 之前主题切换就是在这里异常中断导致页面没有重建（深浅色切换失效、旧页面刷子与新背景不匹配）。
        ApplyStaticNavResources();
        // 动态布局：导航栏进入紧凑 / 最小模式时自动收起展开面板，避免透明侧栏叠在页面内容上；
        // 用户手动点汉堡按钮打开覆盖式侧栏时，临时使用不透明背景（否则透明侧栏 + 内容会重叠）。
        Nav.DisplayModeChanged += (_, _) => OnNavDisplayModeChanged();
        Nav.PaneOpening += (_, _) => UpdatePaneOverlayBackground(true);
        Nav.PaneOpened += (_, _) => UpdatePaneOverlayBackground();
        Nav.PaneClosing += (_, _) => UpdatePaneOverlayBackground(false);
        Nav.PaneClosed += (_, _) => UpdatePaneOverlayBackground();
        Root.SizeChanged += (_, _) => { Ui.DisplayScale = WindowScale(); SyncMinimalLift(); };
        ApplyLanguageChrome();

        // 自定义标题栏：整条标题栏都可拖动（右侧驱动状态按钮等交互控件仍可正常点击）
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        Ui.DisplayScale = WindowScale();
        TitleIcon.Source = Ui.LoadImage("CoVolt.png", 18);
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "resources", "CoVolt.ico")); } catch { }
        UpdateProfileTitle();
        // 右上角驱动状态（MSR 通道 + InpOutX64）
        UpdateDriverStatus();
        try
        {
            double scale = WindowScale();
            var cfg = _state.Config;
            int wDip = Math.Clamp(cfg.GetInt("UI", "win_w", 1240), 640, 3840);
            int hDip = Math.Clamp(cfg.GetInt("UI", "win_h", 840), 560, 2160);
            int w = (int)Math.Round(wDip * scale), h = (int)Math.Round(hDip * scale);
            AppWindow.ResizeClient(new SizeInt32(w, h));
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            SizeInt32 outer = AppWindow.Size;
            int ow = outer.Width > 0 ? outer.Width : w;
            int oh = outer.Height > 0 ? outer.Height : h;
            int x = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - ow) / 2);
            int y = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - oh) / 2);
            // 恢复上次位置前确认仍落在某块显示器工作区内，避免外接屏拔掉后窗口跑出屏幕
            if (cfg.HasKey("UI", "win_x") && cfg.HasKey("UI", "win_y"))
            {
                int sx = cfg.GetInt("UI", "win_x", x), sy = cfg.GetInt("UI", "win_y", y);
                foreach (var mon in DisplayArea.FindAll())
                {
                    var wa = mon.WorkArea;
                    if (sx >= wa.X && sy >= wa.Y &&
                        sx + ow <= wa.X + wa.Width && sy + oh <= wa.Y + wa.Height)
                    { x = sx; y = sy; break; }
                }
            }
            AppWindow.Move(new PointInt32(x, y));
        }
        catch { }
        try
        {
            _micaSupported = MicaController.IsSupported();
            if (_micaSupported)
            {
                _micaBackdrop = new ThemeMicaBackdrop();
                SystemBackdrop = _micaBackdrop;
            }
        }
        catch { _micaSupported = false; }

        // 最小尺寸（640×560）与窗口消息钩子（跟随系统深浅色/主题色）
        try { _msgHook = new WindowMessageHook(this, OnSystemWindowMessage, 640, 560); } catch { }
        WindowMessageHook.ApplyWin11Chrome(this);

        // 说明：页面宿主为 ContentControl + 原生 EntranceThemeTransition（见 MainWindow.xaml），
        // 不使用 Frame.Navigate（WinUI 3 在纯 C# Page 上会触发原生 AV）。

        // 状态事件（后台线程 → UI 线程）
        _state.SampleReady += s => { OsdBridge.OnSample(s); DispatcherQueue.TryEnqueue(() => CurrentPage?.OnSample(s)); };
        _state.BackendChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            UpdateDriverStatus();
            ApplyNavVisibility();
            foreach (var p in _pages.Values.ToList())
            {
                try { p.OnBackendChanged(); } catch { }
            }
        });
        _state.MachineReady += () => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyNavVisibility();
            foreach (var p in _pages.Values.ToList())
            {
                try { p.OnMachineReady(); } catch { }
                try { p.OnBackendChanged(); } catch { }
            }
        });
        _state.ConfigReloaded += () => DispatcherQueue.TryEnqueue(() =>
        {
            ThemeService.Apply(_state.Config);
            UpdateProfileTitle();
            UpdateDriverStatus();
            foreach (var p in _pages.Values.ToList())
            {
                try { p.OnConfigReloaded(); } catch { }
            }
        });

        ThemeService.Changed += OnThemeServiceChanged;

        // 关闭到托盘 / 最小化暂停轮询
        AppWindow.Closing += OnAppWindowClosing;
        AppWindow.Changed += (_, e) => { UpdatePollingState(); if (e.DidSizeChange || e.DidPositionChange) ScheduleWinGeomSave(); };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                UpdatePollingState();
                ThemeService.RefreshFromSystem();
            }
        };
        Closed += (_, _) =>
        {
            SaveWinGeom();
            try { ThemeService.Changed -= OnThemeServiceChanged; } catch { }
            try { if (_driverPopupFrameHandler is not null) CompositionTarget.Rendering -= _driverPopupFrameHandler; } catch { }
            try { _msgHook?.Dispose(); _msgHook = null; } catch { }
        };

        ApplyThemeCore(rebuildPage: false);
    }

    private PageBase? CurrentPage => PageHost.Content as PageBase;

    private static readonly (string Tag, string Zh)[] NavLabelSources =
    {
        ("0", "概览"), ("1", "CPU 监测"), ("2", "电压偏移"), ("3", "功耗与散热"), ("4", "V/F 曲线"),
        ("5", "OC Mailbox"), ("6", "设备信息"), ("7", "硬件访问"), ("8", "设置"), ("9", "术语表"),
    };

    private void ApplyLanguageChrome()
    {
        TitleText.Text = Loc.Tr("Co-Volt 调校面板");
        foreach (var item in Nav.MenuItems)
        {
            if (item is not NavigationViewItem nvi || nvi.Tag is not string tag) continue;
            foreach (var (t, zh) in NavLabelSources)
                if (t == tag) { nvi.Content = Loc.Tr(zh); break; }
        }
        UpdateProfileTitle();
    }

    /// <summary>按 Python 版 _apply_generation_ui 策略隐藏不生效的页面导航项：
    /// V/F 曲线仅支持 VF 时显示；OC Mailbox 仅 OCMB 通道（iocbios2 / IPF，与 Python is_ocmb_backend 一致）显示；
    /// 若当前停留在隐藏页则切回概览。</summary>
    private void ApplyNavVisibility()
    {
        bool vfOk = _state.Support("vf");
        bool ocmbOk = _state.Backend?.IsOcmb == true;
        foreach (var item in Nav.MenuItems)
        {
            if (item is not NavigationViewItem nvi || nvi.Tag is not string s) continue;
            if (s == "4") nvi.Visibility = vfOk ? Visibility.Visible : Visibility.Collapsed;
            else if (s == "5") nvi.Visibility = ocmbOk ? Visibility.Visible : Visibility.Collapsed;
        }
        if ((_currentIndex == 4 && !vfOk) || (_currentIndex == 5 && !ocmbOk))
            NavigateTo(0, animate: false);
        AppLog.Write($"nav visibility: vf={vfOk} ocmb={ocmbOk} backend={_state.Backend?.Kind}");
    }

    private void UpdateProfileTitle()
    {
        string profile = _state.ProfileName ?? "";
        string title = Loc.Tr("Co-Volt - Intel MSR 调校面板") + (profile.Length > 0 ? $" · {profile}" : "");
        Title = title;
        // WinUI 3 自定义标题栏下系统浮层取 AppWindow.Title，默认会显示 AppUserModelID（CoVolt.MSR.Panel）
        try { AppWindow.Title = title; } catch { }
    }

    private bool _driverPopupClosing;
    private EventHandler<object>? _driverPopupFrameHandler;
    private double _driverPopupYEnd;

    private bool IsInsideDriverHost(DependencyObject obj)
    {
        for (DependencyObject? cur = obj; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, DriverStatusHost)) return true;
        return false;
    }

    /// <summary>浮层开/关对称动画：180ms、从按钮下沿滑出/缩回 6 DIP + 淡入淡出。
    /// 不做任何缩放或 RenderTransform（避免 Popup 合成表面逐帧重栅格导致撕裂），
    /// 由 CompositionTarget.Rendering 每帧驱动 Opacity 与 Popup.VerticalOffset，开/关严格互为镜像。</summary>
    private void AnimateDriverPopup(bool open, Action? done = null)
    {
        if (_driverPopupFrameHandler is not null)
            CompositionTarget.Rendering -= _driverPopupFrameHandler;
        double yStart = Math.Max(0, _driverPopupYEnd - 6);
        double yEnd = _driverPopupYEnd;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        EventHandler<object> handler = null!;
        handler = (_, _) =>
        {
            double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / 180.0);
            double e = t * t * (3 - 2 * t); // smoothstep，开/关同一缓动
            double p = open ? e : 1 - e;
            DriverStatusPanel.Opacity = p;
            DriverStatusPopup.VerticalOffset = open ? yStart + (yEnd - yStart) * e : yEnd - (yEnd - yStart) * e;
            if (t >= 1)
            {
                CompositionTarget.Rendering -= handler;
                _driverPopupFrameHandler = null;
                done?.Invoke();
            }
        };
        _driverPopupFrameHandler = handler;
        CompositionTarget.Rendering += handler;
    }

    private void OpenDriverStatusPopup()
    {
        if (_driverPopupClosing) return;
        // 浮层右边缘与按钮右对齐
        double btnW = DriverStatusButton.ActualWidth > 0 ? DriverStatusButton.ActualWidth : 58;
        double btnH = DriverStatusButton.ActualHeight > 0 ? DriverStatusButton.ActualHeight : 24;
        DriverStatusSurface.RequestedTheme = ThemeService.ElementTheme;
        DriverStatusPopup.HorizontalOffset = -(DriverStatusSurface.Width - btnW);
        _driverPopupYEnd = btnH + 4;
        DriverStatusPopup.VerticalOffset = Math.Max(0, _driverPopupYEnd - 6);
        // 打开前一次性定好承载层高度（动画过程中不再改变，避免合成表面尺寸变化导致撕裂）
        DriverStatusSurface.Height = DriverStatusIoDetail.Visibility == Visibility.Visible ? 112 : 74;
        DriverStatusPanel.Opacity = 0;
        DriverStatusPopup.IsOpen = true;
        AnimateDriverPopup(true);
    }

    private void CloseDriverStatusPopup()
    {
        if (!DriverStatusPopup.IsOpen || _driverPopupClosing) return;
        _driverPopupClosing = true;
        void Finish()
        {
            if (!_driverPopupClosing) return;
            _driverPopupClosing = false;
            DriverStatusPopup.IsOpen = false;
        }
        AnimateDriverPopup(false, Finish);
        Task.Delay(260).ContinueWith(__ => DispatcherQueue.TryEnqueue(Finish));
    }

    private void OnDriverStatusClick(object sender, RoutedEventArgs e)
    {
        if (_suppressDriverClick) { _suppressDriverClick = false; return; }
        if (DriverStatusPopup.IsOpen) { CloseDriverStatusPopup(); return; }
        OpenDriverStatusPopup();
    }

    /// <summary>右上角独立小按钮：点击展开 MSR 通道与 IO 状态详情。</summary>
    private void UpdateDriverStatus()
    {
        string msr = _state.HasBackend ? Loc.Tr(_state.BackendName) : Loc.Tr("未连接");
        bool inpoutEnabled = _state.Config.GetBool("UI", "inpout", false);
        string io = _state.InpOut.IsOpen ? Loc.Tr("已打开") : Loc.Tr(inpoutEnabled ? "不可用" : "未启用");
        DriverStatusButton.Content = Loc.Tr("驱动状态");
        // Button 默认模板在 PointerOver/Pressed 状态会把 ContentPresenter.Foreground 改成系统灰，
        // 覆盖按钮自身的红色；只覆盖文字颜色资源，保留原生悬停/按下背景动画。
        var driverFg = ThemeService.Brush(_state.HasBackend ? "TextSecondaryBrush" : "BadBrush");
        DriverStatusButton.Foreground = driverFg;
        DriverStatusButton.Background = ThemeService.Brush("SubtleFillBrush");
        DriverStatusButton.BorderBrush = ThemeService.Brush("CardStrokeBrush");
        DriverStatusButton.Resources["ButtonForegroundPointerOver"] = driverFg;
        DriverStatusButton.Resources["ButtonForegroundPressed"] = driverFg;
        DriverStatusButton.Resources["ButtonForegroundDisabled"] = driverFg;

        DriverStatusPanel.Background = ThemeService.Brush("FlyoutBackgroundBrush");
        DriverStatusPanel.BorderBrush = ThemeService.Brush("CardStrokeBrush");
        DriverStatusDivider.Background = ThemeService.Brush("DividerBrush");
        DriverStatusMsr.Text = $"{Loc.Tr("MSR 通道")}: {msr}";
        DriverStatusMsr.Foreground = ThemeService.Brush(_state.HasBackend ? "TextPrimaryBrush" : "BadBrush");
        DriverStatusIo.Text = $"{Loc.Tr("IO 状态")}: {io}";
        DriverStatusIo.Foreground = ThemeService.Brush(_state.InpOut.IsOpen ? "TextPrimaryBrush" : "TextSecondaryBrush");
        string ioDetail = "";
        if (!_state.InpOut.IsOpen && inpoutEnabled && !string.IsNullOrWhiteSpace(_state.InpOut.Error))
            ioDetail = _state.InpOut.Error;
        DriverStatusIoDetail.Text = Loc.Tr(ioDetail);
        DriverStatusIoDetail.Foreground = ThemeService.Brush("TextSecondaryBrush");
        DriverStatusIoDetail.Visibility = string.IsNullOrWhiteSpace(ioDetail) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>设置页切换界面语言后调用：更新导航/标题并按新语言重建页面（保留滚动位置与未应用背景输入）。</summary>
    public void RefreshLanguage()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(RefreshLanguage);
            return;
        }
        ApplyLanguageChrome();
        // 复用外观重建流程：清空页面缓存、重建当前页并恢复滚动偏移 / 未应用背景路径，且不播放页面切换动画
        ApplyThemeCore(rebuildPage: true);
    }

    private void OnThemeServiceChanged()
    {
        if (DispatcherQueue.HasThreadAccess) ApplyThemeCore(rebuildPage: true);
        else DispatcherQueue.TryEnqueue(() => ApplyThemeCore(rebuildPage: true));
    }

    // ---------------- 系统主题 / 主题色跟随（对应 WPF HwndSource 钩子） ----------------

    private void OnSystemWindowMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // WM_SETTINGCHANGE / WM_SYSCOLORCHANGE / WM_DWMCOLORIZATIONCOLORCHANGED（深浅色、强调色）
        if (msg is not (0x001A or 0x0015 or 0x0320)) return;
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(ScheduleSystemThemeRefresh);
            return;
        }
        ScheduleSystemThemeRefresh();
    }

    private void ScheduleSystemThemeRefresh()
    {
        if (_systemThemeTimer is null)
        {
            _systemThemeTimer = DispatcherQueue.CreateTimer();
            _systemThemeTimer.Interval = TimeSpan.FromMilliseconds(180);
            _systemThemeTimer.IsRepeating = false;
            _systemThemeTimer.Tick += (_, _) => ThemeService.RefreshFromSystem();
        }
        _systemThemeTimer.Stop();
        _systemThemeTimer.Start();
    }

    // ---------------- 启动流程 ----------------

    public async Task RunStartupAsync(StartupOptions o)
    {
        AppLog.Write("startup: RunStartupAsync begin selfTest=" + o.SelfTest);
        _selfTest = o.SelfTest;
        bool autoMin = o.BootCfg.GetBool("UI", "auto_min", false);
        bool tray = o.BootCfg.GetBool("UI", "tray", true);
        // 自启带 --apply 时也要尊重 --minimized / auto_min：原来 !o.ApplyOnStart 会让自启强制显示窗口
        bool startHidden = !o.SelfTest && ((o.StartMin || autoMin) && tray);

        if (o.SelfTest)
        {
            try
            {
                double sc = WindowScale();
                AppWindow.MoveAndResize(new RectInt32(-32000, -32000, (int)(o.RenderW * sc), (int)(o.RenderH * sc)));
            }
            catch { }
            Activate();
        }
        else if (startHidden)
        {
            AppLog.Write("start hidden to tray");
            _hiddenToTray = true;
            AppWindow.Hide();
        }
        else
        {
            Activate();
        }
        AppLog.Write("startup: window activated");

        // 等待窗口完成首次布局（Root.XamlRoot 就绪即可，不再固定等待 160ms）
        for (int i = 0; i < 40 && Root.XamlRoot is null; i++) await Task.Delay(8);
        await Task.Delay(16);
        AppLog.Write("startup: xaml root ready");

        // 先把起始页构建并渲染出来（只读取本地配置/CPU 标识与缓存状态，不触碰硬件），
        // 这样窗口一出现就有完整界面，而不是空白等待风险提示/后端初始化，体感启动明显更快。
        bool interactive = !o.SelfTest && !o.ApplyOnStart && !o.StartMin;
        if (!startHidden)
        {
            SelectPage(_startPage);
            // 让首帧先布局渲染，再显示模态风险提示/说明窗口
            await Task.Delay(16);
        }
        else
        {
            // 静默启动到托盘：后台低优先级预建起始页，避免首次唤出时同步建页造成明显卡顿
            AppLog.Write("step: start hidden, prewarm page");
            try
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        // 必须挂进 PageHost 完成视觉树与首次布局，仅 EnsurePage 不能消除首次唤出/滚动卡顿。
                        // 注意：此处不能调用 RenderTargetBitmap.RenderAsync——隐藏窗口上等待合成器会死锁
                        // UI 线程（表现为进程在跑但无托盘无窗口）；渲染预热仅在唤出后（窗口可见）执行。
                        SelectPage(_startPage);
                        string? badge = CpuBadgeResolver.Resolve(_state.CpuName);
                        string brand = _state.BrandLogoRel;
                        Ui.WarmupImages(
                            ("CoVolt.png", 0), ("CoVolt.png", 18), ("CoVolt.png", 46), ("CoVolt.png", 56),
                            (brand, 46), (brand, 56), (badge ?? "", 72));
                        AppLog.Write("prewarm page done");
                    }
                    catch (Exception ex) { AppLog.Write("prewarm page error: " + ex.Message); }
                });
            }
            catch (Exception ex) { AppLog.Write("prewarm enqueue error: " + ex.Message); }
        }

        if (o.RiskNeeded && interactive)
        {
            // 弹窗关闭后会 Activate 主窗口，绕过 ShowFromTray；若此前延迟建页，必须在此补建，避免空白页
            if (PageHost.Content is not PageBase) SelectPage(_startPage);
            Activate();
            bool ok = await Dialogs.ShowRiskAsync(this);
            if (!ok)
            {
                AppLog.Write("risk notice closed, exit");
                Quit();
                return;
            }
            if (o.FirstRunRisk) o.BootCfg.Set("UI", "risk_ack", true);
        }
        if (o.FirstRunGuide && interactive)
        {
            if (PageHost.Content is not PageBase) SelectPage(_startPage);
            Root.IsHitTestVisible = false;
            try { await UsageWindow.ShowFirstRunAsync(); }
            finally
            {
                Root.IsHitTestVisible = true;
                try { Activate(); } catch { }
            }
            o.BootCfg.Set("UI", "readme_ack", true);
        }
        if (o.RiskNeeded && !interactive && o.FirstRunRisk)
            o.BootCfg.Set("UI", "risk_ack", true);
        if (o.FirstRunGuide && !interactive)
            o.BootCfg.Set("UI", "readme_ack", true);

        AppLog.Write("startup: risk prompts done inter=" + interactive);
        // 运行时初始化（风险提示确认后才打开硬件后端）
        AppLog.Write("step: open backend");
        _state.OpenBackend();
        AppLog.Write("step: backend opened, load machine");
        _state.LoadMachineAsync();
        AppLog.Write("step: start polling");
        _state.StartPolling();
        UpdatePollingState();
        OsdBridge.Sync(_state, o.SelfTest);
        AppLog.Write("startup: backend + polling ready");
        if (!o.SelfTest) Ui.WarmupDiskCache();

        if (!o.SelfTest && tray && _tray is null)
        {
            try
            {
                string icon = Path.Combine(AppContext.BaseDirectory, "resources", "CoVolt.ico");
                _tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), icon, ShowFromTray, ShowTrayMenu, Quit);
            }
            catch (Exception ex) { AppLog.Write("tray init error: " + ex.Message); }
        }

        if (o.TraySmoke)
        {
            await RunTraySmokeAsync();
            return;
        }
        if (_command.Length > 0) HandleInstanceCommand(_command);
        else if (o.Command.Length > 0) HandleInstanceCommand(o.Command);

        if (o.ProbeTvb) RunTvbProbe();

        // 与自启任务命令行配合：是否自动应用已保存设置由「当前生效配置（可能是 profile）」里的 auto_apply 决定
        bool autoApply = o.ApplyOnStart || _state.Config.GetBool("UI", "auto_apply", false);
        if (autoApply && !o.SelfTest) StartAutoApply();
        else if (!o.SelfTest) _ = Task.Run(() =>
        {
            Thread.Sleep(300);
            _state.ReadCurrentEffectiveValues("startup");
            DispatcherQueue.TryEnqueue(RefreshCreatedPagesFromHardware);
        });

        if (o.SelfTest)
        {
            await Task.Delay(2000);
            await RunSelfTestAsync(o);
            AppLog.Write("selftest done, exit");
            Quit();
        }
        else if (startHidden)
        {
            // 启动最小化到托盘且未关闭托盘通知时，同样弹出提示（与关窗隐藏到托盘一致）
            if (_hiddenToTray) TrayToast("已最小化到托盘，可双击打开界面或者右键选择显示。");
            // 不再 TrimWorkingSet：会把刚预热的视觉树与图片缓存换出，导致首次唤出重新读盘卡顿
        }
    }

    /// <summary>只读诊断：枚举 OC Mailbox 0x24/0x26/0x28/0x2A 在包级与按核执行时的响应，定位 XTU 单核 TVB 的真实命令。</summary>
    private void RunTvbProbe()
    {
        _ = Task.Run(() =>
        {
            var b = _state.Backend;
            if (b is null || !b.IsOcmb) { AppLog.Write("probe-tvb: no OC Mailbox backend"); return; }
            var cpus = _state.PCoreCpus();
            AppLog.Write($"probe-tvb: backend={_state.BackendName} pCpus={string.Join(",", cpus)}");
            try
            {
                for (byte p1 = 0; p1 <= 16; p1++)
                {
                    var r = MsrAccess.OcMailbox(b, 0x24, p1, 0, 0);
                    if (r.Ok) AppLog.Write($"probe-tvb pkg 0x24 p1={p1} status={r.Status} word=0x{r.OutData:X8}");
                }
                for (int i = 0; i < Math.Min(2, cpus.Count); i++)
                {
                    int cpu = cpus[i];
                    foreach (byte cmd in new byte[] { 0x24, 0x26, 0x28, 0x2A })
                    {
                        foreach (byte p1 in new byte[] { 0, 1, (byte)(i + 1), (byte)(i + 9) })
                        {
                            var r = MsrAccess.OcMailboxOnCore(b, cpu, cmd, p1, 0, 0);
                            if (r.Ok) AppLog.Write($"probe-tvb core{cpu} 0x{cmd:X2} p1={p1} status={r.Status} word=0x{r.OutData:X8}");
                        }
                    }
                }
                for (int i = 0; i < cpus.Count; i++)
                {
                    var r = MsrAccess.OcMailboxOnCore(b, cpus[i], 0x24, 1, 0, 0);
                    if (r.Ok) AppLog.Write($"probe-tvb allP core{cpus[i]} 0x24 p1=1 status={r.Status} word=0x{r.OutData:X8}");
                }
                // 第二轮：p2 维度、0x26 包级/按核、以及各核 0x10/0x1C 原始字
                for (byte p2 = 0; p2 <= 8; p2++)
                {
                    var r = MsrAccess.OcMailbox(b, 0x24, 1, p2, 0);
                    if (r.Ok) AppLog.Write($"probe-tvb pkg 0x24 p1=1 p2={p2} status={r.Status} word=0x{r.OutData:X8}");
                }
                foreach (byte cmd in new byte[] { 0x26, 0x28, 0x2A })
                {
                    for (byte p1 = 0; p1 <= 8; p1++)
                    {
                        var r = MsrAccess.OcMailbox(b, cmd, p1, 0, 0);
                        AppLog.Write($"probe-tvb pkg 0x{cmd:X2} p1={p1} ok={r.Ok} status={r.Status} word=0x{r.OutData:X8}");
                    }
                }
                for (int i = 0; i < Math.Min(2, cpus.Count); i++)
                {
                    int cpu = cpus[i];
                    foreach (byte cmd in new byte[] { 0x26, 0x28 })
                    {
                        var r = MsrAccess.OcMailboxOnCore(b, cpu, cmd, 1, 0, 0);
                        AppLog.Write($"probe-tvb core{cpu} 0x{cmd:X2} p1=1 ok={r.Ok} status={r.Status} word=0x{r.OutData:X8}");
                    }
                }
                for (int i = 0; i < cpus.Count; i++)
                {
                    int cpu = cpus[i];
                    var r10 = MsrAccess.OcMailboxOnCore(b, cpu, 0x10, 0, 0, 0);
                    var r1c = MsrAccess.OcMailboxOnCore(b, cpu, 0x1C, 0, 0, 0);
                    AppLog.Write($"probe-tvb raw core{cpus[i]} 0x10={r10.Ok}:{r10.Status}:0x{r10.OutData:X8} 0x1C={r1c.Ok}:{r1c.Status}:0x{r1c.OutData:X8}");
                }
            }
            catch (Exception ex) { AppLog.Write("probe-tvb error: " + ex.Message); }
            AppLog.Write("probe-tvb done");
        });
    }

    private void StartAutoApply()
    {
        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 3 && !_state.HasBackend; attempt++)
            {
                await Task.Delay(700);
                _state.OpenBackend();
            }
            await Task.Delay(700);
            // 用户已打开 OC Mailbox 页并正在读取时，让前台交互优先，避免启动自动应用抢占硬件通道。
            for (int i = 0; i < 100 && _state.UserMailboxBusy; i++) await Task.Delay(150);
            // 启动先记录当前生效值，再执行自动应用，最后记录应用后实际生效值，便于对比。
            _state.ReadCurrentEffectiveValues("startup-before");
            string msg;
            try { msg = _state.ApplyAllFromConfig(silent: true); }
            catch (Exception ex) { msg = "自动应用异常：" + ex.Message; }
            // 结果只写入启动日志 / CSV 日志，不再在界面状态栏显示
            AppLog.Write("auto apply: " + msg);
            _state.ReadCurrentEffectiveValues("startup-after");
            // 自动应用已改变硬件生效值：通知所有已创建页面统一回读硬件生效值回填输入框，
            // 保证「打开后直接显示」与手动点「读取」的结果完全一致。
            DispatcherQueue.TryEnqueue(RefreshCreatedPagesFromHardware);
        });
    }

    /// <summary>对所有已创建页面统一回读硬件生效值回填输入框（不改变配置）。</summary>
    private void RefreshCreatedPagesFromHardware()
    {
        int n = 0;
        foreach (var p in _pages.Values.ToList())
        {
            try { p.OnBackendChanged(); n++; } catch { }
        }
        AppLog.Write($"startup refresh pages from hardware: {n}");
    }

    // ---------------- 主题 / 外观 ----------------

    private void ApplyThemeCore(bool rebuildPage)
    {
        Root.RequestedTheme = ThemeService.ElementTheme;

        bool dark = ThemeService.IsDark;
        // Mica 背景跟随应用内主题（而不是仅跟随系统）：显式更新 SystemBackdropConfiguration.Theme，
        // 避免切到深色时页面已切换但 Mica 仍为浅色。
        try { if (_micaBackdrop is not null) _micaBackdrop.Theme = dark ? ElementTheme.Dark : ElementTheme.Light; } catch { }
        var fg = dark ? Colors.White : Colors.Black;
        var fgInactive = dark ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x80, 0x80, 0x80);

        TitleText.Foreground = ThemeService.Brush("TextPrimaryBrush");
        UpdateDriverStatus();
        try
        {
            var tb = AppWindow.TitleBar;
            tb.ButtonForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = fgInactive;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonPressedForegroundColor = dark ? Color.FromArgb(255, 0xCC, 0xCC, 0xCC) : Color.FromArgb(255, 0x33, 0x33, 0x33);
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
            tb.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
        }
        catch { }
        try { WindowMessageHook.ApplyWin11Chrome(this); } catch { }
        try { ApplyBackground(); }
        catch (Exception ex) { AppLog.Write("ApplyBackground error: " + ex); }

        if (!rebuildPage || _currentIndex < 0) return;

        // WinUI 页面刷子为静态快照：主题切换时重建全部页面（包含设置页），并还原滚动位置与未应用的背景路径输入
        int idx = _currentIndex;
        double scrollOffset = 0;
        string? pendingBgText = null;
        try
        {
            var sv = CurrentPage?.Content as ScrollViewer ?? FindScrollViewer(CurrentPage);
            scrollOffset = sv?.VerticalOffset ?? 0;
            pendingBgText = (CurrentPage as SettingsPage)?.UnsavedBackgroundText;
        }
        catch { }
        _pages.Clear();
        _currentIndex = -1;
        NavigateTo(idx, animate: false);
        if (pendingBgText is not null && CurrentPage is SettingsPage sp)
            sp.RestoreUnsavedBackgroundText(pendingBgText);
        if (scrollOffset > 1) _ = RestoreScrollAfterLayoutAsync(scrollOffset);
    }

    private async Task RestoreScrollAfterLayoutAsync(double offset)
    {
        // 新页面首次测量前 ChangeView 会被夹到 0，等布局完成后再恢复并二次校正
        try { await Task.Delay(80); } catch { }
        try
        {
            var sv = CurrentPage?.Content as ScrollViewer ?? FindScrollViewer(CurrentPage);
            sv?.ChangeView(null, offset, null, disableAnimation: true);
        }
        catch { }
        try { await Task.Delay(120); } catch { }
        try
        {
            var sv = CurrentPage?.Content as ScrollViewer ?? FindScrollViewer(CurrentPage);
            if (sv is not null && Math.Abs(sv.VerticalOffset - offset) > 2)
                sv.ChangeView(null, offset, null, disableAnimation: true);
        }
        catch { }
    }

    public void RefreshAppearance()
    {
        ThemeService.Apply(_state.Config); // Changed → ApplyThemeCore(rebuildPage: true)
    }

    /// <summary>构造时一次性写入 NavigationView 透明背景资源（与 Win11 系统应用一致：导航/内容共用 Mica 或背景图）。</summary>
    private void ApplyStaticNavResources()
    {
        try
        {
            var res = Nav.Resources;
            var clear = new SolidColorBrush(Colors.Transparent);
            res["NavigationViewContentBackground"] = clear;
            res["NavigationViewContentGridBorderBrush"] = clear;
            res["NavigationViewContentGridBorderThickness"] = new Thickness(0);
            res["NavigationViewContentGridCornerRadius"] = new CornerRadius(0);
            res["NavigationViewMinimalContentGridBorderBrush"] = clear;
            res["NavigationViewMinimalContentGridBorderThickness"] = new Thickness(0);
            res["NavigationViewTopPaneBackground"] = clear;
            res["NavigationViewDefaultPaneBackground"] = clear;
            res["NavigationViewExpandedPaneBackground"] = clear;
            res["NavigationViewCompactPaneBackground"] = clear;
        }
        catch (Exception ex) { AppLog.Write("ApplyStaticNavResources error: " + ex.Message); }
    }

    private void ApplyBackground()
    {
        string bg = _state.Config.Get("UI", "bg_image", "");
        string? path = null;
        try
        {
            if (bg == "@builtin" || bg.StartsWith("@builtin", StringComparison.Ordinal))
            {
                string p = Path.Combine(AppContext.BaseDirectory, "resources", "background.png");
                if (File.Exists(p)) path = p;
            }
            else if (bg.Length > 0 && File.Exists(bg)) path = bg;
        }
        catch { }

        if (path is not null)
        {
            try
            {
                Root.Background = new ImageBrush
                {
                    ImageSource = new BitmapImage(new Uri(path)),
                    Stretch = Stretch.UniformToFill,
                };
            }
            catch { Root.Background = ThemeService.Brush("WindowSolidBrush"); }
        }
        else if (_micaSupported)
        {
            Root.Background = new SolidColorBrush(Colors.Transparent);
        }
        else
        {
            Root.Background = ThemeService.Brush("WindowSolidBrush");
        }

        // 导航透明背景资源已在构造时一次性设置（ApplyStaticNavResources），运行时不再改写 Nav.Resources，
        // 否则资源字典被模板占用后写入会抛异常，进而中断主题切换。
        UpdatePaneOverlayBackground();
    }

    private const double TitleBarHeight = 40;

    private void OnNavDisplayModeChanged()
    {
        // 从宽屏拖窄时 WinUI 可能保留 IsPaneOpen=true，导致紧凑模式下侧栏以覆盖形式打开；这里强制收起
        if (Nav.DisplayMode != NavigationViewDisplayMode.Expanded) Nav.IsPaneOpen = false;
        SyncMinimalLift();
        UpdatePaneOverlayBackground();
    }

    /// <summary>仅最窄（Minimal，侧栏图标列完全消失）时把 Nav 上移一个标题栏高度，
    /// 让原生展开按钮抬到标题栏行并让软件名称让路；正常宽度保持原位、名称贴最左。</summary>

    /// <summary>
    /// 原生 SplitView 用「布局宽度瞬时阶跃 ±164 + RenderTransform 动画」实现侧栏展开，
    /// 导致首帧卡片按新宽度排版却仍在旧位置，右对齐的 Intel 徽章反向跳 (164/3) DIP。
    /// 这里按同一帧 ContentRoot 视觉位移精确算出合成层补偿，纯 TranslateTransform 不触发布局，
    /// 使徽章在展开和收起全程严格单调。
    /// </summary>
    /// <summary>每帧徽章补偿只在概览页且窗口可见时挂钩；隐藏到托盘期间保持零每帧回调。</summary>
    private void UpdateBadgeHook()
    {
        bool needBadge = CurrentPage is OverviewPage && !_hiddenToTray;
        if (needBadge && !_badgeHookActive)
        {
            CompositionTarget.Rendering += OnRenderingCompensateBadge;
            _badgeHookActive = true;
        }
        else if (!needBadge && _badgeHookActive)
        {
            CompositionTarget.Rendering -= OnRenderingCompensateBadge;
            _badgeHookActive = false;
        }
    }

    private void OnRenderingCompensateBadge(object? sender, object e) => SyncBadgeCompensation();

    private void SyncBadgeCompensation()
    {
        if (CurrentPage is not OverviewPage ov) return;
        var badge = CpuBadgeField?.GetValue(ov) as FrameworkElement;
        if (badge is null) return;
        var cr = _cachedContentRoot ??= FindDescendantByName(Nav, "ContentRoot") as FrameworkElement;
        if (cr is null || cr.ActualWidth <= 0) return;
        double crX = cr.TransformToVisual(Nav).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        double compact = Nav.CompactPaneLength > 0 ? Nav.CompactPaneLength : 48;
        double open = Nav.OpenPaneLength > 0 ? Nav.OpenPaneLength : 212;
        // 布局宽度已在动画首帧阶跃：展开态稳态 crW≈open 方向，收起态稳态 crW≈窗口宽-compact
        bool expandedLayout = cr.ActualWidth < Root.ActualWidth - (open + compact) / 2;
        double colDelta = (open - compact) / 3.0; // 3 列等宽时首列宽度阶跃量
        double comp = expandedLayout
            ? Math.Clamp((open - crX) / (open - compact), 0, 1) * colDelta
            : -Math.Clamp((crX - compact) / (open - compact), 0, 1) * colDelta;
        if (badge.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            badge.RenderTransform = tt;
        }
        if (Math.Abs(tt.X - comp) > 0.1) tt.X = comp;
    }

    private void SyncMinimalLift()
    {
        bool minimal = Nav.DisplayMode == NavigationViewDisplayMode.Minimal;
        double targetTop = minimal ? -(TitleBarHeight + 4) : 0;
        if (minimal == _lastMinimal && Nav.Margin.Top == targetTop) return;
        _lastMinimal = minimal;
        // NavigationView 模板给 TogglePaneButton 留了 4 DIP 顶部偏移（实测 48x40 @ y=4）；
        // Minimal 时额外扣掉这 4 DIP，让原生展开按钮中心与 40px 标题栏内的 18px Logo 中心精确重合。
        Nav.Margin = new Thickness(0, minimal ? -(TitleBarHeight + 4) : 0, 0, 0);
        // PageHost 位于 Nav.Content 内：Minimal 时 Nav 上移 44 DIP，内容需补回同样高度贴住标题栏下沿
        PageHost.Margin = new Thickness(0, minimal ? TitleBarHeight + 4 : 0, 0, 0);
        AnimateTitleSpacer(minimal ? 48 : 14);
    }

    private void AnimateTitleSpacer(double targetWidth)
    {
        if (Math.Abs(TitleSpacer.Width - targetWidth) < 0.5) return;
        var anim = new DoubleAnimation
        {
            To = targetWidth,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            // Width 属于影响布局的依赖属性，必须启用依赖动画否则 Storyboard 直接被忽略
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(anim, TitleSpacer);
        Storyboard.SetTargetProperty(anim, "Width");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Completed += (_, _) => TitleSpacer.Width = targetWidth;
        sb.Begin();
    }

    private void UpdatePaneOverlayBackground(bool? previewOpen = null)
    {
        try
        {
            bool open = previewOpen ?? Nav.IsPaneOpen;
            bool overlay = Nav.DisplayMode != NavigationViewDisplayMode.Expanded && open;
            // WinUI 模板的 PaneRoot 背景是模板加载时快照的透明刷子，改资源字典不会刷新它；
            // 覆盖式侧栏打开时必须直接把 PaneRoot 背景设为不透明，避免导航文字叠在页面内容上。
            // 这里只改视觉元素属性，不写 Nav.Resources（布局后写入资源字典会抛 COMException）。
            if (FindDescendantByName(Nav, "PaneRoot") is Panel paneRoot)
                paneRoot.Background = overlay ? ThemeService.Brush("WindowSolidBrush") : new SolidColorBrush(Colors.Transparent);
        }
        catch { }
    }

    private static TextBlock? FindFirstTextBlock(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is TextBlock tb) return tb;
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var f = FindFirstTextBlock(VisualTreeHelper.GetChild(root, i));
                if (f is not null) return f;
            }
        }
        catch { }
        return null;
    }

    private static FrameworkElement? FindDescendantByName(DependencyObject root, string name)
    {
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement fe && fe.Name == name) return fe;
                var found = FindDescendantByName(child, name);
                if (found is not null) return found;
            }
        }
        catch { }
        return null;
    }

    // ---------------- 导航（缓存页面，保留未应用输入） ----------------

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNav) return;
        if (args.SelectedItemContainer?.Tag is string s && int.TryParse(s, out int idx)) NavigateTo(idx, animate: true);
    }

    private void SelectPage(int idx)
    {
        if (idx < 0 || idx >= PageTypes.Length) idx = 0;
        NavigationViewItem? target = null;
        foreach (var item in Nav.MenuItems)
        {
            if (item is NavigationViewItem nvi && nvi.Tag is string s && int.TryParse(s, out int v) && v == idx)
            {
                target = nvi;
                break;
            }
        }
        _suppressNav = true;
        try { if (target is not null) Nav.SelectedItem = target; }
        finally { _suppressNav = false; }
        NavigateTo(idx, animate: false);
    }

    /// <summary>回到进入当前页之前的页面（保持侧栏选中项同步，无入场动画）。</summary>
    public void ReturnToPreviousPage() => SelectPage(_prevIndex >= 0 ? _prevIndex : 0);

    /// <summary>按需创建并缓存页面实例（供正常导航与启动后台预热共用）。</summary>
    private PageBase EnsurePage(int idx)
    {
        if (_pages.TryGetValue(idx, out var existing)) return existing;
        Type type = PageTypes[idx];
        var swCtor = System.Diagnostics.Stopwatch.StartNew();
        var page = (PageBase)(Activator.CreateInstance(type) ?? throw new InvalidOperationException("page ctor returned null"));
        long ctorMs = swCtor.ElapsedMilliseconds;
        _pages[idx] = page;
        Ui.PatchFastClickToggles(page);
        page.Loaded += (_, _) => Ui.PatchComboCursor(page);
        page.PrepareFirstShow();
        try { page.OnConfigReloaded(); } catch (Exception ex) { AppLog.Write($"page {type.Name} config reload error: {ex.Message}"); }
        try { page.OnBackendChanged(); } catch (Exception ex) { AppLog.Write($"page {type.Name} backend change error: {ex.Message}"); }
        if (_selfTest) AppLog.Write($"nav {idx} {type.Name} ctor={ctorMs}ms init={swCtor.ElapsedMilliseconds-ctorMs}ms");
        return page;
    }

    private void NavigateTo(int idx, bool animate)
    {
        if (idx < 0 || idx >= PageTypes.Length) return;
        if (idx == _currentIndex && PageHost.Content is PageBase && animate) return;
        if (idx == _currentIndex && ReferenceEquals(PageHost.Content, _pages.GetValueOrDefault(idx)) && !animate)
        {
            // 同一实例已在宿主中，无需重复设置
            return;
        }
        Type type = PageTypes[idx];
        try
        {
            if (CurrentPage is { } old && idx != _currentIndex) old.DetachPage();
            if (_currentIndex >= 0 && idx != _currentIndex) _prevIndex = _currentIndex;

            var page = EnsurePage(idx);

            // 非动画切换（启动 / 主题重建 / 自检）：临时清空过渡
            var trans = PageHost.ContentTransitions;
            TransitionCollection? saved = null;
            if (!animate && trans is not null)
            {
                saved = new TransitionCollection();
                foreach (var t in trans) saved.Add(t);
                trans.Clear();
            }
            _currentIndex = idx;
            PageHost.Content = page;
            UpdateBadgeHook();
            Ui.PatchComboCursor(page);
            if (saved is not null && trans is not null)
            {
                trans.Clear();
                foreach (var t in saved) trans.Add(t);
            }
            page.AttachPage();
            ResetPageScroll(page);
            // 紧凑 / 最小模式下选中页面后自动收起覆盖侧栏
            if (Nav.DisplayMode != NavigationViewDisplayMode.Expanded) Nav.IsPaneOpen = false;
            if (_selfTest) AppLog.Write($"nav {idx} {type.Name} ok=True cached={_pages.Count}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"nav {idx} {type.Name} error: {ex}");
            if (!_selfTest)
                _ = Dialogs.InfoAsync(this, Loc.Tr("页面加载失败"), $"{type.Name}：{ex.Message}", Loc.Tr("确定"), Dialogs.Win11DialogKind.Error);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ScrollViewer sv) return sv;
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found is not null) return found;
            }
        }
        catch { }
        return null;
    }

    private void ResetPageScroll(PageBase page)
    {
        // Win11 导航行为：切换页面后内容回到顶部
        if (_selfTest) AppLog.Write($"resetPageScroll {page.GetType().Name}");
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                var sv = page.Content as ScrollViewer ?? FindScrollViewer(page);
                sv?.ChangeView(null, 0, null, disableAnimation: true);
            }
            catch { }
        });
    }

    // ---------------- 托盘 / 关闭 / 退出 ----------------

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_quitting) return;
        if (_state.Config.GetBool("UI", "tray", true) && _tray is not null)
        {
            args.Cancel = true;
            HideToTray(showToast: true);
            AppLog.Write("hide to tray");
        }
        else
        {
            _quitting = true;
            Cleanup();
            // 等同 WPF Application.Current.Shutdown()：等本次关闭完成后退出整个应用
            DispatcherQueue.TryEnqueue(() => { try { Application.Current.Exit(); } catch { } });
        }
    }

    private void TrayToast(string text)
    {
        if (_tray is null || _state.Config.GetBool("UI", "no_toast", false)) return;
        try { _tray.ShowBalloon("Co-Volt", Loc.Tr(text)); } catch { }
    }

    public void HideToTray(bool showToast)
    {
        try { AppWindow.Hide(); } catch { }
        _hiddenToTray = true;
        UpdateBadgeHook();
        _state.PollingEnabled = false;
        if (showToast)
            TrayToast("已最小化到托盘，可双击打开界面或者右键选择显示。");
        UpdatePollingState();
        DispatcherQueue.TryEnqueue(TrimWorkingSet);
    }

    public void ShowFromTray()
    {
        try
        {
            _trayMenu?.DismissFromOutside();
            AppWindow.Show();
            _hiddenToTray = false;
            UpdateBadgeHook();
            if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
            Activate();
            // 静默启动到托盘时延迟了页面创建，唤出时只要内容宿主为空就补建，避免空白窗口
            if (_currentIndex < 0 || PageHost.Content is not PageBase)
            {
                try
                {
                    AppLog.Write($"ShowFromTray: deferred page idx={_startPage} current={_currentIndex} host={PageHost.Content?.GetType().Name ?? "null"}");
                    SelectPage(_startPage);
                }
                catch (Exception ex) { AppLog.Write("deferred page error: " + ex.Message); }
            }
            UpdatePollingState();
            // 隐藏期间合成器未为窗口建链，唤出瞬间集中走测量/布局/光栅化会造成首次滚动掉帧；
            // 对内容宿主强制渲染一帧，把渲染管线在用户滚动前热起来（低优先级、一次性）
            try
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
                {
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                        if (PageHost.Content is FrameworkElement fe && fe.ActualWidth > 0)
                            await rtb.RenderAsync(PageHost);
                        AppLog.Write($"show-from-tray render warmup: {sw.ElapsedMilliseconds}ms");
                    }
                    catch { }
                });
            }
            catch { }
            // 置顶闪烁以提示用户窗口已唤出
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        }
        catch { }
    }

    internal void UpdatePollingState()
    {
        try
        {
            bool minimized = AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized;
            // OSD 可见时即使主窗口隐藏到托盘也保持采样，否则 OSD 会停在旧数据
            _state.PollingEnabled = (!_hiddenToTray && !minimized) || OsdBridge.IsActive;
        }
        catch { }
    }

    /// <summary>真机诊断：--tray-smoke 自动在物理屏幕右下角呼出一次原生托盘菜单，日志记录开合状态后退出。</summary>
    private async Task RunTraySmokeAsync()
    {
        try
        {
            await Task.Delay(1200);
            AppLog.Write($"tray-smoke: tray={(_tray is not null)}");
            try { AppWindow.Hide(); } catch { }
            await Task.Delay(350);
            var wa = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            // 模拟托盘隐藏图标面板中的右键点击位置（任务栏上方偏左下），验证菜单在点击位置旁边弹出而不是固定屏幕右下角。
            int px = wa.X + 140, py = wa.Y + wa.Height - 220;
            AppLog.Write($"tray-smoke: show at ({px},{py}) work=({wa.X},{wa.Y},{wa.Width},{wa.Height})");
            ShowTrayMenu(px, py);
            await Task.Delay(600);
            AppLog.Write($"tray-smoke: open after 0.6s={_trayMenu?.IsOpenForSelfTest}");
            await Task.Delay(1000);
            AppLog.Write($"tray-smoke: open after 1.6s={_trayMenu?.IsOpenForSelfTest}");
            await Task.Delay(4500);
            AppLog.Write($"tray-smoke: open after 6.1s={_trayMenu?.IsOpenForSelfTest}");
            _trayMenu?.DismissFromOutside();
            await Task.Delay(500);
            AppLog.Write($"tray-smoke: dismissed menuNull={_trayMenu is null}");
        }
        catch (Exception ex) { AppLog.Write("tray-smoke error: " + ex); }
        Quit();
    }

    private void ShowTrayMenu(int px, int py)
    {
        try
        {
            _trayMenu?.DismissFromOutside();
            var menu = new TrayMenuWindow(ShowFromTray, ApplyAllAndUnloadFromTray, Quit);
            _trayMenu = menu;
            menu.Closed += (_, _) => { if (ReferenceEquals(_trayMenu, menu)) _trayMenu = null; };
            menu.ShowAt(px, py);
        }
        catch (Exception ex)
        {
            AppLog.Write("tray menu error: " + ex.Message);
            // 兜底：自定义菜单创建失败时仍允许显示主窗口
            ShowFromTray();
        }
    }

    private void ApplyAllAndUnloadFromTray()
    {
        try
        {
            SetStatus("正在应用全部设置并卸载驱动…");
            string msg = _state.ApplyAllAndUnload();
            AppLog.Write("tray apply-unload: " + msg.Replace('\n', ' '));
        }
        catch (Exception ex) { AppLog.Write("tray apply-unload error: " + ex.Message); }
        Quit();
    }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    /// <summary>当前窗口 DPI 缩放（96 DPI = 1.0）；AppWindow 尺寸使用物理像素，需要按此换算。</summary>
    private void ScheduleWinGeomSave()
    {
        if (_selfTest) return;
        _winGeomTimer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        _winGeomTimer.Interval = TimeSpan.FromMilliseconds(400);
        _winGeomTimer.Tick += (_, _) => { _winGeomTimer.Stop(); SaveWinGeom(); };
        _winGeomTimer.Stop();
        _winGeomTimer.Start();
    }

    private void SaveWinGeom()
    {
        if (_selfTest) return;
        try
        {
            var pos = AppWindow.Position;
            var size = AppWindow.ClientSize;
            if (pos.X < -10000 || pos.Y < -10000 || size.Width < 100 || size.Height < 100) return;
            double scale = WindowScale();
            var cfg = _state.Config;
            cfg.Set("UI", "win_x", pos.X, defer: true);
            cfg.Set("UI", "win_y", pos.Y, defer: true);
            cfg.Set("UI", "win_w", (int)Math.Round(size.Width / scale), defer: true);
            cfg.Set("UI", "win_h", (int)Math.Round(size.Height / scale), defer: true);
            cfg.Save();
        }
        catch { }
    }

    private double WindowScale()
    {
        try
        {
            uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }

    public void HandleInstanceCommand(string cmd)
    {
        AppLog.Write("command: " + cmd);
        switch (cmd)
        {
            case "show":
                ShowFromTray();
                break;
            case "apply-unload":
                ShowFromTray();
                SetStatus("正在应用全部设置并卸载驱动…");
                string msg = _state.ApplyAllAndUnload();
                AppLog.Write("apply-unload: " + msg.Replace('\n', ' '));
                Quit();
                break;
            case "ping":
                break;
        }
    }

    /// <summary>重启 Co-Volt（用于切换 MSR 数据通道）：落盘配置、释放单实例锁后拉起新实例并退出当前进程。</summary>
    public void Restart()
    {
        if (_quitting) return;
        AppLog.Write("restart requested");
        try
        {
            _state.Config.Save();
            _state.StopPolling();
            (Application.Current as App)?.ReleaseInstance();
            string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Co-Volt.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
            });
        }
        catch (Exception ex)
        {
            AppLog.Write("restart failed: " + ex.Message);
            return;
        }
        Quit();
    }

    public void Quit()
    {
        if (_quitting)
        {
            try { Application.Current.Exit(); } catch { }
            return;
        }
        _quitting = true;
        Cleanup();
        try { Application.Current.Exit(); } catch { }
    }

    private void Cleanup()
    {
        try { OsdBridge.Stop(); } catch { }
        try { _systemThemeTimer?.Stop(); } catch { }
        try { if (_badgeHookActive) CompositionTarget.Rendering -= OnRenderingCompensateBadge; _badgeHookActive = false; } catch { }
        try { if (_driverPopupFrameHandler is not null) CompositionTarget.Rendering -= _driverPopupFrameHandler; } catch { }
        try { _msgHook?.Dispose(); _msgHook = null; } catch { }
        try { ThemeService.Changed -= OnThemeServiceChanged; } catch { }
        try { _trayMenu?.DismissFromOutside(); _trayMenu = null; } catch { }
        try { _tray?.Dispose(); _tray = null; } catch { }
        try { (Application.Current as App)?.CleanupOnExit(); } catch { }
        try { _state.StopPolling(); _state.RestorePowerPlan(); } catch { }
    }

    // ---------------- 性能优化 ----------------

    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr hProcess);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

    /// <summary>隐藏到托盘后压缩工作集，释放可换出页；再次唤出时由系统按需换入。</summary>
    private static void TrimWorkingSet()
    {
        try { GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false); } catch { }
        try { EmptyWorkingSet(GetCurrentProcess()); } catch { }
    }

    // ---------------- 状态栏（已移除界面显示，保留兼容接口） ----------------

    /// <summary>保留供各页面调用；底部状态栏已删除，不再显示全局状态文字（写入结果仍记录到启动日志与 CSV 日志）。</summary>
    public void SetStatus(string text) { }

    // ---------------- 离屏自检 / 渲染 ----------------

    private async Task RunSelfTestAsync(StartupOptions o)
    {
        AppLog.Write($"selftest start pages={PageTypes.Length} mica={_micaSupported} backend={_state.BackendName} hasBackend={_state.HasBackend} lang={Loc.Mode}/{Loc.EffectiveCode}");
        try { _state.ReadCurrentEffectiveValues("selftest"); }
        catch (Exception ex) { AppLog.Write("selftest effective read error: " + ex.Message); }
        try
        {
            double r0 = DriverStatusRows.RowDefinitions[0].Height.Value;
            double r2 = DriverStatusRows.RowDefinitions[2].Height.Value;
            AppLog.Write($"selftest driver popup: rows={r0:F0}/{r2:F0} equal={Math.Abs(r0 - r2) < 0.01} " +
                $"surface={DriverStatusSurface.Width:F0}x{DriverStatusSurface.Height:F0} " +
                $"dragW={TitleBarDragRegion.ActualWidth:F0}/{TitleBar.ActualWidth:F0} " +
                $"msr='{DriverStatusMsr.Text}' io='{DriverStatusIo.Text}'");
        }
        catch (Exception ex) { AppLog.Write("selftest driver popup error: " + ex.Message); }
        bool render = !string.IsNullOrWhiteSpace(o.RenderDir);
        try
        {
            // 等后台整机信息采集完成，确保设备信息页渲染/自检包含真实操作系统等字段
            for (int i = 0; i < 60 && !_state.Machine.Has("manufacturer") && !_state.Machine.Has("os"); i++)
                await Task.Delay(100);
        }
        catch { }
        if (render)
        {
            try
            {
                Directory.CreateDirectory(o.RenderDir);
                // 离屏渲染时保留用户设置的背景图，否则才用纯色代替 Mica（隐藏窗口拿不到系统 Mica 材质）
                string bgCfg = _state.Config.Get("UI", "bg_image", "");
                if (_micaSupported && bgCfg.Length == 0) Root.Background = ThemeService.Brush("WindowSolidBrush");
            }
            catch { render = false; }
        }
        for (int i = 0; i < PageTypes.Length; i++)
        {
            try
            {
                NavigateTo(i, animate: false);
                await Task.Delay(350);
                PageBase? page = CurrentPage;
                AppLog.Write($"selftest page {i} {PageTypes[i].Name} -> {(page is null ? "NULL" : page.GetType().Name)} root={Root.ActualWidth:F0}x{Root.ActualHeight:F0} host={PageHost.ActualWidth:F0} page={(page?.ActualWidth ?? 0):F0} nav={Nav.ActualWidth:F0} paneOpen={Nav.IsPaneOpen} mode={Nav.PaneDisplayMode}");
                LogI18nLeftover($"page {i} {PageTypes[i].Name}", page);
                if (render && page is not null)
                {
                    try
                    {
                        Root.UpdateLayout();
                        await Task.Delay(120);
                        await RenderToPngAsync(Path.Combine(o.RenderDir, $"{i:D2}_{PageTypes[i].Name}.png"));
                        if (page is CoVolt.WinUI.Views.OcMailboxPage ocmb)
                        {
                            // 先验证真实滚动路径：直接滚到底部时不调用 SelfTestRealizeAll，确认 ViewChanged 自动按帧实例化卡片。
                            if (ocmb.Content is ScrollViewer autosc)
                            {
                                autosc.ChangeView(null, autosc.ScrollableHeight, null, disableAnimation: true);
                                await Task.Delay(600);
                                AppLog.Write("selftest ocmb autoscroll: " + ocmb.SelfTestStats());
                                autosc.ChangeView(null, 0, null, disableAnimation: true);
                                await Task.Delay(150);
                            }
                            // 再验证离线卡片：强制全部实例化（此时 TVB 表应仍为折叠、0 行、未读取），
                            // 然后模拟手动“展开”验证按物理 P 核数动态建行，再截取页面底部。
                            var swRealize = System.Diagnostics.Stopwatch.StartNew();
                            string realizeInfo = ocmb.SelfTestRealizeAll();
                            Root.UpdateLayout();
                            AppLog.Write($"selftest ocmb realize: {realizeInfo} totalMs={swRealize.ElapsedMilliseconds}");
                            await Task.Delay(400);
                            AppLog.Write("selftest ocmb settled(default): " + ocmb.SelfTestStats());
                            string tvbExpandInfo = ocmb.SelfTestTvbExpand();
                            Root.UpdateLayout();
                            AppLog.Write("selftest ocmb tvb expand: " + tvbExpandInfo);
                            AppLog.Write("selftest ocmb 8P16E: " + CoVolt.WinUI.Views.OcMailboxPage.SelfTest8P16EScenario());
                            try
                            {
                                var topo = CoVolt.Core.Sampling.Topology.Query();
                                AppLog.Write($"selftest topology: pLogical={topo.P?.Count ?? 0} eLogical={topo.E?.Count ?? 0} pCores={topo.PCores} eCores={topo.ECores}");
                            }
                            catch (Exception ex) { AppLog.Write("selftest topology error: " + ex.Message); }
                            await Task.Delay(500);
                            AppLog.Write("selftest ocmb settled(expanded): " + ocmb.SelfTestStats());
                            AppLog.Write("selftest ocmb colors: " + ocmb.SelfTestCoreColors());
                            if (ocmb.Content is ScrollViewer osc)
                            {
                                double tvbOff = ocmb.SelfTestTvbOffset();
                                if (tvbOff >= 0)
                                {
                                osc.ChangeView(null, Math.Max(0, tvbOff - 20), null, disableAnimation: true);
                                await Task.Delay(200);
                                await RenderToPngAsync(Path.Combine(o.RenderDir, "05c_OcMailboxPage_tvb.png"));
                                }
                                osc.ChangeView(null, osc.ScrollableHeight, null, disableAnimation: true);
                                await Task.Delay(250);
                                await RenderToPngAsync(Path.Combine(o.RenderDir, "05b_OcMailboxPage_bottom.png"));
                                osc.ChangeView(null, 0, null, disableAnimation: true);
                            }
                        }
                        if (PageTypes[i] == typeof(PowerPage) && page.Content is ScrollViewer psc)
                        {
                            // 额外截取底部，验证倍频策略与 HWP 两卡竖向排列
                            psc.ChangeView(null, Math.Min(psc.ScrollableHeight, 680), null, disableAnimation: true);
                            await Task.Delay(200);
                            await RenderToPngAsync(Path.Combine(o.RenderDir, "03b_PowerPage_bottom.png"));
                            psc.ChangeView(null, 0, null, disableAnimation: true);
                            if (page is PowerPage pp)
                            {
                                pp.SelfTestSetPlSwitches(false, true);
                                await Task.Delay(120);
                                await RenderToPngAsync(Path.Combine(o.RenderDir, "03c_PowerPage_plLock.png"));
                                pp.SelfTestSetPlSwitches(true, false);
                                await Task.Delay(120);
                                await RenderToPngAsync(Path.Combine(o.RenderDir, "03d_PowerPage_noPl.png"));
                                pp.SelfTestSetPlSwitches(false, false);
                                psc.ChangeView(null, Math.Min(psc.ScrollableHeight, 680), null, disableAnimation: true);
                                await Task.Delay(120);
                                pp.SelfTestSetNoHwp(true);
                                await Task.Delay(120);
                                await RenderToPngAsync(Path.Combine(o.RenderDir, "03e_PowerPage_noHwp.png"));
                                AppLog.Write($"selftest noHwp: applyHwp='{_state.ApplyHwpFromConfig()}' noHwpSaved={_state.Config.GetBool("HWP", "nohwp", false)}");
                                pp.SelfTestSetNoHwp(false);
                            }
                        }
                        if (PageTypes[i] == typeof(SettingsPage) && page.Content is ScrollViewer scroller)
                        {
                            // 额外截取“个性化”区域，验证主题色槽位 / 主题卡片 / 动态宽度
                            scroller.ChangeView(null, 640, null, disableAnimation: true);
                            await Task.Delay(150);
                            await RenderToPngAsync(Path.Combine(o.RenderDir, "08b_SettingsAppearance.png"));
                            scroller.ChangeView(null, 1250, null, disableAnimation: true);
                            await Task.Delay(150);
                            await RenderToPngAsync(Path.Combine(o.RenderDir, "08c_SettingsProfiles.png"));
                            scroller.ChangeView(null, 0, null, disableAnimation: true);
                        }
                    }
                    catch (Exception ex) { AppLog.Write($"render page {i} error: {ex.Message}"); }
                    // 功耗页多停留一小段时间，便于外部自动化/目视验证 NumericBox 的真实键盘输入（仅自检路径）。
                    if (PageTypes[i] == typeof(PowerPage)) await Task.Delay(1500);
                }
            }
            catch (Exception ex) { AppLog.Write($"selftest page {i} error: {ex}"); }
        }
        // 验证窗口从宽屏动态缩窄到紧凑 / 最小模式的布局与覆盖侧栏背景（离屏）
        if (render && !string.IsNullOrWhiteSpace(o.RenderDir))
        {
            try
            {
                NavigateTo(0, animate: false);
                await Task.Delay(250);
                double sc = WindowScale();
                AppWindow.ResizeClient(new SizeInt32((int)(760 * sc), (int)(840 * sc)));
                await Task.Delay(500);
                AppLog.Write($"selftest resize760: mode={Nav.DisplayMode} paneOpen={Nav.IsPaneOpen} root={Root.ActualWidth:F0}x{Root.ActualHeight:F0} host={PageHost.ActualWidth:F0} nav={Nav.ActualWidth:F0}");
                await RenderToPngAsync(Path.Combine(o.RenderDir, "14_Resize760_Overview.png"));
                Nav.IsPaneOpen = true;
                await Task.Delay(450);
                AppLog.Write($"selftest compactOverlay: mode={Nav.DisplayMode} paneOpen={Nav.IsPaneOpen}");
                await RenderToPngAsync(Path.Combine(o.RenderDir, "15_CompactOverlay.png"));
                Nav.IsPaneOpen = false;
                await Task.Delay(250);
                AppWindow.ResizeClient(new SizeInt32((int)(640 * sc), (int)(840 * sc)));
                await Task.Delay(500);
                AppLog.Write($"selftest resize640: mode={Nav.DisplayMode} paneOpen={Nav.IsPaneOpen} root={Root.ActualWidth:F0}x{Root.ActualHeight:F0} host={PageHost.ActualWidth:F0} nav={Nav.ActualWidth:F0}");
                await RenderToPngAsync(Path.Combine(o.RenderDir, "16_Resize640_Overview.png"));
                SelectPage(SettingsIndex);
                await Task.Delay(500);
                await RenderToPngAsync(Path.Combine(o.RenderDir, "17_Resize640_Settings.png"));
                SelectPage(0);
                await Task.Delay(250);
                AppWindow.ResizeClient(new SizeInt32((int)(o.RenderW * sc), (int)(o.RenderH * sc)));
                await Task.Delay(400);
            }
            catch (Exception ex) { AppLog.Write("selftest dynamic resize error: " + ex.Message); }
        }

        // 验证页面缓存复用与对话框构建（不弹窗、不写硬件）
        try
        {
            int before = _pages.Count;
            NavigateTo(0, animate: false);
            int cachedAfter = _pages.TryGetValue(0, out var p0) ? 1 : 0;
            AppLog.Write($"selftest page cache: before={before} cached0={cachedAfter} samePage={p0 is not null}");
        }
        catch (Exception ex) { AppLog.Write("selftest cache error: " + ex.Message); }
        try
        {
            var issues = Dialogs.SelfTest(_state);
            AppLog.Write(issues.Count == 0 ? "selftest dialogs: OK" : "selftest dialogs issues: " + string.Join("; ", issues));
        }
        catch (Exception ex) { AppLog.Write("selftest dialogs error: " + ex.Message); }
        try
        {
            var u = new UsageWindow();
            WindowMessageHook.SetToolWindow(u); // 离屏自检时不抢占任务栏
            try { u.AppWindow.Move(new PointInt32(-32000, -32000)); } catch { }
            u.Activate();
            await Task.Delay(300);
            if (render && !string.IsNullOrWhiteSpace(o.RenderDir))
                await RenderElementToPngAsync(u.RootElement, Path.Combine(o.RenderDir, "10_UsageWindow.png"));
            AppLog.Write("selftest usagewindow ctor: OK textLen=" + UsageWindow.GuideText().Length);
            AppLog.Write($"selftest file dialog: OPENFILENAMEW blittable size={SettingsPage.FileDialogStructSizeForSelfTest()} bytes (manual Unicode buffers)");
            LogI18nLeftover("UsageWindow", u.RootElement);
            u.Close();
        }
        catch (Exception ex) { AppLog.Write("selftest usagewindow error: " + ex.Message); }
        try
        {
            var tm = new TrayMenuWindow(() => { }, () => { }, () => { });
            AppLog.Write($"selftest traymenu ctor: OK native={tm.UsesNativeMenuFlyout} items={tm.ItemCount}");
            if (Loc.IsEnglish)
            {
                int left = tm.MenuTexts.Count(Loc.HasCjk);
                if (left > 0) AppLog.Write($"i18n leftover TrayMenu: count={left}");
            }
            if (render && !string.IsNullOrWhiteSpace(o.RenderDir))
            {
                try
                {
                    tm.AppWindow.Move(new PointInt32(-32000, -32000));
                    var preview = tm.CreatePreviewVisual();
                    preview.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    await Task.Delay(100);
                    LogI18nLeftover("TrayMenu", preview);
                    var previewWrap = new Border
                    {
                        Padding = new Thickness(4),
                        Background = ThemeService.Brush("FlyoutBackgroundBrush"),
                        Child = preview,
                    };
                    // 预览仅渲染原生 MenuFlyoutItem 同款控件；不在离屏自检中真正 ShowAt，避免 Popup 被系统夹回屏幕可见区域。
                    await RenderOffscreenContentAsync(previewWrap, 240, 200, Path.Combine(o.RenderDir, "13_TrayMenu.png"));
                }
                catch (Exception ex) { AppLog.Write("selftest traymenu render error: " + ex.Message); }
            }
            tm.Close();
        }
        catch (Exception ex) { AppLog.Write("selftest traymenu error: " + ex.Message); }

        if (render && !string.IsNullOrWhiteSpace(o.RenderDir))
        {
            try
            {
                var cp = Dialogs.BuildColorPickerContent("#60CDFF", out _, out _);
                LogI18nLeftover("ColorPicker", cp);
                var cpWrap = new Border
                {
                    Background = ThemeService.Brush("DialogBackgroundBrush"),
                    Padding = new Thickness(24),
                    Child = cp,
                };
                await RenderOffscreenContentAsync(cpWrap, 520, 500, Path.Combine(o.RenderDir, "11_ColorPicker.png"));
            }
            catch (Exception ex) { AppLog.Write("selftest colorpicker render error: " + ex.Message); }
            try
            {
                // 仅中文环境跑：这条合成弹窗直接使用中文原文（真实弹窗走 Loc 词典），英文环境会误报 leftover
                if (!Loc.IsEnglish) {
                var body = Dialogs.BuildMessageBody(
                    "MMIO 读写需要 InpOutX64 驱动，是否现在打开？\n\n• 不打开则无法读取/写入 MMIO，编辑框无法预填当前值。\n• InpOutX64 是未签名的内核驱动，可能与第三方安全软件冲突，或与支持“内存完整性”的系统不兼容。\n选“是”立即打开；选“否”则取消启用实验性写入（仍可在设置页手动开启驱动后再来启用）。",
                    Dialogs.Win11DialogKind.Warning);
                var stack = Ui.V(14);
                stack.Children.Add(Ui.T("打开 InpOutX64", 20, semi: true));
                stack.Children.Add(body);
                var dlgWrap = new Border
                {
                    Width = 500,
                    Background = ThemeService.Brush("DialogBackgroundBrush"),
                    Padding = new Thickness(24),
                    CornerRadius = new CornerRadius(8),
                    Child = stack,
                };
                LogI18nLeftover("DialogInpOut", dlgWrap);
                await RenderOffscreenContentAsync(dlgWrap, 520, 300, Path.Combine(o.RenderDir, "19_DialogInpOut.png"));
                }
            }
            catch (Exception ex) { AppLog.Write("selftest dialog render error: " + ex.Message); }
            try
            {
                var lr = new LimitReasonsView(_state);
                LogI18nLeftover("LimitReasons", lr);
                var lrWrap = new Border
                {
                    Background = ThemeService.Brush("DialogBackgroundBrush"),
                    Padding = new Thickness(20),
                    Child = lr,
                };
                await RenderOffscreenContentAsync(lrWrap, 700, 500, Path.Combine(o.RenderDir, "12_LimitReasons.png"));
                lr.DisposeTimer();
            }
            catch (Exception ex) { AppLog.Write("selftest limitreasons render error: " + ex.Message); }
        }

        // 模拟运行时切换主题：验证页面重建、设置页滚动位置与未应用背景路径保留
        try
        {
            NavigateTo(SettingsIndex, animate: false);
            await Task.Delay(220);
            if (CurrentPage is SettingsPage sp)
            {
                sp.RestoreUnsavedBackgroundText("@builtin（内置背景图）");
                if (sp.Content is ScrollViewer sc) sc.ChangeView(null, 640, null, disableAnimation: true);
                await Task.Delay(120);
            }
            ThemeService.SetPreviewOverride("dark", null, null);
            ThemeService.Apply(null);
            await Task.Delay(520);
            var sv = CurrentPage?.Content as ScrollViewer ?? FindScrollViewer(CurrentPage);
            string bg = (CurrentPage as SettingsPage)?.UnsavedBackgroundText ?? "";
            string fgDbg = "";
            try
            {
                var tb0 = FindFirstTextBlock(CurrentPage);
                if (tb0?.Foreground is SolidColorBrush sb) fgDbg = $"#{sb.Color.A:X2}{sb.Color.R:X2}{sb.Color.G:X2}{sb.Color.B:X2}";
            }
            catch { }
            AppLog.Write($"selftest theme switch: page={CurrentPage?.GetType().Name} pages={_pages.Count} " +
                         $"offset={(sv?.VerticalOffset ?? -1):F0} bgKept={bg.StartsWith("@builtin", StringComparison.Ordinal)} " +
                         $"isDark={ThemeService.IsDark} rootReq={Root.RequestedTheme} rootActual={Root.ActualTheme} pageActual={CurrentPage?.ActualTheme} titleFg={fgDbg}");
            if (render && !string.IsNullOrWhiteSpace(o.RenderDir))
            {
                // RenderTargetBitmap 不包含 Mica 合成层：自检截图时临时铺上纯色窗口底，便于核对深色卡片对比度
                Root.Background = ThemeService.Brush("WindowSolidBrush");
                await Task.Delay(120);
                await RenderToPngAsync(Path.Combine(o.RenderDir, "18_ThemeSwitchDark.png"));
                try { ApplyBackground(); } catch { }
            }
        }
        catch (Exception ex) { AppLog.Write("selftest theme switch error: " + ex); }

        // 模拟运行时切换界面语言：验证重建当前页、滚动位置、未应用背景路径与导航标题同步
        try
        {
            string origMode = Loc.Mode;
            string otherMode = Loc.EffectiveCode == Loc.ModeEnglish ? Loc.ModeChinese : Loc.ModeEnglish;
            _state.Config.Set("UI", "language", otherMode);
            Loc.SetMode(otherMode);
            RefreshLanguage();
            await Task.Delay(520);
            var lsv = CurrentPage?.Content as ScrollViewer ?? FindScrollViewer(CurrentPage);
            string lbg = (CurrentPage as SettingsPage)?.UnsavedBackgroundText ?? "";
            bool navEn = false;
            foreach (var item in Nav.MenuItems)
                if (item is NavigationViewItem nvi && nvi.Tag is string t && t == "0")
                    navEn = !Loc.HasCjk((nvi.Content as string) ?? "");
            AppLog.Write($"selftest language switch: page={CurrentPage?.GetType().Name} pages={_pages.Count} " +
                         $"lang={Loc.EffectiveCode} navLocalized={navEn} offset={(lsv?.VerticalOffset ?? -1):F0} bgKept={lbg.StartsWith("@builtin", StringComparison.Ordinal)}");
            _state.Config.Set("UI", "language", origMode);
            Loc.SetMode(origMode);
            RefreshLanguage();
            await Task.Delay(420);
        }
        catch (Exception ex) { AppLog.Write("selftest language switch error: " + ex); }

        await SelfTestInputsAsync();
        if (!string.IsNullOrWhiteSpace(o.CompatDir))
        {
            await RunCompatMatrixAsync(o.CompatDir);
            await RunBrandMatrixAsync(Path.Combine(o.CompatDir, "brand_cpu"));
        }
        if (o.DialogAnim)
            await RunDialogAnimTestAsync();
        try { SelectPage(0); } catch { }
        await Task.CompletedTask;
    }

    /// <summary>仅 --dialog-anim 自检：打开一个提示弹窗并在稳定后关闭，供逐帧录屏检查动画。</summary>
    private async Task RunDialogAnimTestAsync()
    {
        AppLog.Write("dialog-anim start");
        Activate();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try { await Dialogs.InfoAsync(this, "动画测试", "弹窗关闭动画逐帧检查", "确定", Dialogs.Win11DialogKind.Info); }
            catch (Exception ex) { AppLog.Write("dialog-anim error: " + ex.Message); }
        });
        await Task.Delay(1300);
        AppLog.Write("dialog-anim hide");
        DispatcherQueue.TryEnqueue(() => { try { Dialogs.SelfTestDialog?.Hide(); } catch { } });
        await Task.Delay(600);
        AppLog.Write("dialog-anim done");
    }

    /// <summary>
    /// 输入框回归自检（仅 --selftest）：优先走 NumericBox 内置 TextBox 的“聚焦→改写文本→移焦提交”真实流程，
    /// 检查 NumericBox.Value 是否正确回写；同时确认 NumericBox 中心点命中 TextBox 而不是右侧微调按钮。
    /// </summary>
    private async Task SelfTestInputsAsync()
    {
        try
        {
            SelectPage(3);
            await Task.Delay(350);
            var boxes = new List<NumericBox>();
            var edits = new List<TextBox>();
            void Walk(DependencyObject o)
            {
                try
                {
                    if (o is NumericBox nb) boxes.Add(nb);
                    else if (o is TextBox tx) edits.Add(tx);
                    int n = VisualTreeHelper.GetChildrenCount(o);
                    for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(o, i));
                }
                catch { }
            }
            if (CurrentPage is not null) Walk(CurrentPage);
            var sb = new System.Text.StringBuilder();
            sb.Append($"boxes={boxes.Count} edits={edits.Count} ");
            int bi = 0;
            foreach (var b in boxes.Take(3))
            {
                TextBox? tb = FindTextBox(b);
                string hits = "";
                try
                {
                    var pt = b.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(b.ActualWidth / 2, b.ActualHeight / 2));
                    hits = string.Join("/", VisualTreeHelper.FindElementsInHostCoordinates(pt, Root).Take(8).Select(e => e.GetType().Name));
                }
                catch (Exception ex) { hits = "hitErr:" + ex.Message; }
                sb.Append($"b{bi}[en={b.IsEnabled} hit={b.IsHitTestVisible} {b.ActualWidth:F0}x{b.ActualHeight:F0} val={b.Value} tb={(tb is null ? "null" : $"ro={tb.IsReadOnly} en={tb.IsEnabled} vis={tb.Visibility} {tb.ActualWidth:F0}x{tb.ActualHeight:F0} text='{tb.Text}'")} center={hits}] ");
                if (tb is not null)
                {
                    double target = Math.Clamp(77, b.Minimum, b.Maximum);
                    string before = tb.Text;
                    tb.Focus(FocusState.Programmatic);
                    await Task.Delay(30);
                    tb.Text = target.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                    // 移焦到下一个 NumericBox 的内部 TextBox（或页面其他 TextBox），触发 LostFocus 提交。
                    TextBox? next = boxes.Count > 1 ? FindTextBox(boxes[(bi + 1) % boxes.Count]) : (edits.Count > 0 ? edits[0] : null);
                    next?.Focus(FocusState.Programmatic);
                    await Task.Delay(60);
                    bool ok = Math.Abs(b.Value - target) < 1e-6;
                    sb.Append($"edit[b{bi} old='{before}' typed='{target}' after='{tb.Text}' val={b.Value} committed={ok}] ");
                }
                bi++;
            }
            if (edits.Count > 0)
            {
                var ed = edits[0];
                ed.Focus(FocusState.Programmatic);
                await Task.Delay(30);
                string old = ed.Text;
                ed.Text = "1234";
                if (boxes.Count > 0) FindTextBox(boxes[0])?.Focus(FocusState.Programmatic);
                await Task.Delay(40);
                sb.Append($"edit0[old='{old}' new='{ed.Text}' ro={ed.IsReadOnly} en={ed.IsEnabled}] ");
            }
            AppLog.Write("selftest inputs: " + sb);
        }
        catch (Exception ex) { AppLog.Write("selftest inputs error: " + ex); }
    }

    private static TextBox? FindTextBox(DependencyObject root)
    {
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is TextBox tb && tb.Name == "InputBox") return tb;
                var r = FindTextBox(c);
                if (r is not null) return r;
            }
        }
        catch { }
        return null;
    }

    private async Task RenderOffscreenContentAsync(FrameworkElement content, int widthDip, int heightDip, string path)
    {
        var w = new Window { Content = content };
        try
        {
            WindowMessageHook.SetToolWindow(w);
            WindowMessageHook.ApplyWin11Chrome(w);
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(w);
            uint dpi = GetDpiForWindow(hwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            w.AppWindow.ResizeClient(new SizeInt32((int)Math.Round(widthDip * scale), (int)Math.Round(heightDip * scale)));
            w.AppWindow.Move(new PointInt32(-32000, -32000));
            w.Activate();
            await Task.Delay(350);
            await RenderElementToPngAsync(content, path);
        }
        finally
        {
            try { w.Close(); } catch { }
        }
    }

    private void LogI18nLeftover(string scope, DependencyObject? root)
    {
        if (!Loc.IsEnglish || root is null) return;
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Check(string? text)
        {
            if (string.IsNullOrWhiteSpace(text) || !Loc.HasCjk(text)) return;
            string t = text.Replace("\r", "").Replace("\n", "\\n");
            if (t.Length > 160) t = t[..160] + "…";
            if (seen.Add(t)) found.Add(t);
        }
        void Walk(DependencyObject o)
        {
            try
            {
                switch (o)
                {
                    case TextBlock tb: Check(tb.Text); break;
                    case TextBox tx: Check(tx.PlaceholderText); break;
                    case ContentControl cc when cc.Content is string s: Check(s); break;
                    case TabViewItem tvi when tvi.Header is string hs: Check(hs); break;
                }
                int n = VisualTreeHelper.GetChildrenCount(o);
                for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(o, i));
            }
            catch { }
        }
        Walk(root);
        AppLog.Write($"i18n leftover {scope}: count={found.Count}");
        foreach (string s in found) AppLog.Write("i18n leftover > " + s);
    }

    private Task RenderToPngAsync(string path) => RenderElementToPngAsync(Root, path);

    private async Task RenderElementToPngAsync(FrameworkElement element, string path)
    {
        var rtb = new RenderTargetBitmap();
        await rtb.RenderAsync(element);
        int w = rtb.PixelWidth, h = rtb.PixelHeight;
        if (w <= 0 || h <= 0) return;
        var buffer = await rtb.GetPixelsAsync();
        byte[] pixels = buffer.ToArray();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)w, (uint)h, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        var bytes = new byte[stream.Size];
        reader.ReadBytes(bytes);
        await File.WriteAllBytesAsync(path, bytes);
        AppLog.Write($"render {Path.GetFileName(path)} {w}x{h}");
    }
}