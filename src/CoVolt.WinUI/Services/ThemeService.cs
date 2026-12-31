using System.Globalization;
using CoVolt.Core;
using CoVolt.Core.Config;
using CoVolt.Core.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinColor = Windows.UI.Color;

namespace CoVolt.WinUI.Services;

public enum ThemeMode
{
    /// <summary>跟随 Windows 的深浅色设置。</summary>
    System,
    Light,
    Dark,
}

/// <summary>
/// WinUI 3 外观服务：亮色 / 暗色 / 跟随系统，主题色跟随系统或自定义。
/// 调色板与 WPF 版保持一致（卡片、描边、对话框、滚动条等）；原生控件通过根元素 RequestedTheme + 强调色资源跟随主题。
/// 系统主题 / 主题色变化时由 MainWindow 的窗口消息钩子调用 <see cref="RefreshFromSystem"/> 自动同步。
/// 配置项（[UI]）：theme = system|light|dark；accent_follow_system = 1|0；accent = #RRGGBB；card_opacity。
/// </summary>
public static class ThemeService
{
    public const string DefaultAccentHex = "#0078D4";
    public const string SystemAccentHexFallback = "#00B7C3";

    public static ThemeMode Mode { get; private set; } = ThemeMode.System;
    public static bool AccentFollowSystem { get; private set; } = true;
    public static string CustomAccentHex { get; private set; } = DefaultAccentHex;

    /// <summary>当前实际生效的是否为暗色（跟随系统时等于 Windows 的 AppsUseLightTheme）。</summary>
    public static bool IsDark { get; private set; } = true;
    /// <summary>Windows 当前的深浅色设置。</summary>
    public static bool SystemIsDark { get; private set; } = true;
    /// <summary>当前主题色原始值（系统主题色或自定义色）。</summary>
    public static WinColor RawAccent { get; private set; } = Color.FromArgb(255, 0x00, 0x78, 0xD4);
    /// <summary>用于文字 / 指示条 / 图标等待在窗口背景上的主题色（暗色下提亮、亮色下压暗，与 Win11 一致）。</summary>
    public static WinColor DisplayAccent { get; private set; } = Color.FromArgb(255, 0x60, 0xCD, 0xFF);
    /// <summary>Windows 当前的主题色（强调色）。</summary>
    public static WinColor SystemAccentColor { get; private set; } = Color.FromArgb(255, 0x00, 0xB7, 0xC3);
    public static int CardOpacity => _cardOpacity;
    /// <summary>主题或主题色发生变化后触发（UI 线程）。</summary>
    public static event Action? Changed;

    public static WinColor WindowSolidColor => IsDark ? Color.FromArgb(255, 0x20, 0x20, 0x20) : Color.FromArgb(255, 0xF3, 0xF3, 0xF3);

    private static bool _initialized;
    private static bool _applying;
    private static int _cardOpacity = 100;

    // 仅供测试/预览的命令行覆盖（--preview-theme= / --preview-accent= / --preview-accent-follow=），不写入配置。
    private static ThemeMode? _ovMode;
    private static bool? _ovFollow;
    private static string? _ovAccent;

    public static void Initialize(IniFile cfg)
    {
        _initialized = true;
        Apply(cfg);
    }

    /// <summary>重新从配置读取外观设置并立即应用。</summary>
    public static void Apply(IniFile? cfg)
    {
        if (cfg is not null)
        {
            Mode = ParseMode(cfg.Get("UI", "theme", "system"));
            AccentFollowSystem = cfg.GetBool("UI", "accent_follow_system", true);
            CustomAccentHex = NormalizeHex(cfg.Get("UI", "accent", ""), DefaultAccentHex);
            _cardOpacity = Math.Clamp(cfg.GetInt("UI", "card_opacity", 100), 10, 100);
        }
        if (_ovMode.HasValue) Mode = _ovMode.Value;
        if (_ovFollow.HasValue) AccentFollowSystem = _ovFollow.Value;
        if (!string.IsNullOrEmpty(_ovAccent)) CustomAccentHex = _ovAccent!;
        ApplyInternal();
    }

    /// <summary>测试 / 预览用：命令行覆盖外观（不保存到配置）。</summary>
    public static void SetPreviewOverride(string? theme, string? accentHex, bool? followSystem)
    {
        if (!string.IsNullOrWhiteSpace(theme))
            _ovMode = theme!.Trim().ToLowerInvariant() switch
            {
                "light" => ThemeMode.Light,
                "dark" => ThemeMode.Dark,
                "system" => ThemeMode.System,
                _ => _ovMode,
            };
        if (!string.IsNullOrWhiteSpace(accentHex)) _ovAccent = NormalizeHex(accentHex!, DefaultAccentHex);
        if (followSystem.HasValue) _ovFollow = followSystem.Value;
    }

    public static ThemeMode EffectiveMode(ThemeMode configured) => _ovMode ?? configured;
    public static bool EffectiveFollow(bool configured) => _ovFollow ?? configured;
    public static string EffectiveAccent(string configured) => string.IsNullOrEmpty(_ovAccent) ? configured : _ovAccent!;

    /// <summary>窗口消息钩子（WM_SETTINGCHANGE / WM_DWMCOLORIZATIONCOLORCHANGED）触发：仅在系统值确实变化时重新应用。</summary>
    public static void RefreshFromSystem()
    {
        if (!_initialized || _applying) return;
        bool sysDark = ReadSystemIsDark();
        WinColor sysAccent = ReadSystemAccent();
        bool themeChanged = Mode == ThemeMode.System && sysDark != SystemIsDark;
        bool accentChanged = AccentFollowSystem && sysAccent != SystemAccentColor;
        if (!themeChanged && !accentChanged) return;
        ApplyInternal();
    }

    /// <summary>不改变深浅主题，仅按最新透明度重算卡片/侧栏画刷（设置页拖动滑块预览用）。</summary>
    public static void PreviewOpacity(int cardOpacity, int sidebarOpacity = 100)
    {
        _cardOpacity = Math.Clamp(cardOpacity, 10, 100);
        Changed?.Invoke();
    }

    public static SolidColorBrush Brush(string key) => new(ColorOf(key));

    public static SolidColorBrush BrushWithAlpha(string key, double opacity)
    {
        var c = ColorOf(key);
        return new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((int)Math.Round(opacity * 255), 0, 255), c.R, c.G, c.B));
    }

    public static WinColor ColorOf(string key)
    {
        bool d = IsDark;
        WinColor disp = DisplayAccent;
        WinColor raw = RawAccent;
        double cardOp = _cardOpacity / 100.0;
        return key switch
        {
            // 文字（TextFillColorPrimary / Secondary / Tertiary）
            "TextPrimaryBrush" => d ? C(0xFF, 0xFF, 0xFF) : C(0x1A, 0x1A, 0x1A),
            "TextSecondaryBrush" => d ? C(0xC5, 0xFF, 0xFF, 0xFF) : C(0x5D, 0x5D, 0x5D),
            "TextTertiaryBrush" => d ? C(0x87, 0xFF, 0xFF, 0xFF) : C(0x8A, 0x8A, 0x8A),

            // 卡片 / 描边 / 分隔线
            "CardBrush" => d ? A(0x14, 0xFF, 0xFF, 0xFF, cardOp) : A(0xE6, 0xFF, 0xFF, 0xFF, cardOp),
            "CardBrushStrong" => d ? A(0x1F, 0xFF, 0xFF, 0xFF, cardOp) : A(0xF2, 0xFF, 0xFF, 0xFF, cardOp),
            "CardStrokeBrush" => d ? C(0x1F, 0xFF, 0xFF, 0xFF) : C(0x14, 0x00, 0x00, 0x00),
            "StrokeBrush" => d ? C(0x1F, 0xFF, 0xFF, 0xFF) : C(0x14, 0x00, 0x00, 0x00),
            "RowSeparatorBrush" => d ? C(0x1A, 0xFF, 0xFF, 0xFF) : C(0x14, 0x00, 0x00, 0x00),
            "DividerBrush" => d ? C(0x1A, 0xFF, 0xFF, 0xFF) : C(0x14, 0x00, 0x00, 0x00),
            "SubtleFillBrush" => d ? C(0x0F, 0xFF, 0xFF, 0xFF) : C(0x0A, 0x00, 0x00, 0x00),
            "ControlFillBrush" => d ? C(0x17, 0xFF, 0xFF, 0xFF) : C(0xB3, 0xFF, 0xFF, 0xFF),
            "ControlStrokeBrush" => d ? C(0x26, 0xFF, 0xFF, 0xFF) : C(0x1A, 0x00, 0x00, 0x00),
            "TrackBrush" => d ? C(0x1F, 0xFF, 0xFF, 0xFF) : C(0x1A, 0x00, 0x00, 0x00),

            // NavigationView 内容层背景
            "ContentPaneBrush" => d ? C(0x37, 0x37, 0x37) : C(0xFD, 0xFD, 0xFD),

            // 左侧导航
            "SidebarBrush" => d ? C(0x08, 0xFF, 0xFF, 0xFF) : C(0x59, 0xFF, 0xFF, 0xFF),
            "NavHoverBrush" => d ? C(0x0A, 0xFF, 0xFF, 0xFF) : C(0x08, 0x00, 0x00, 0x00),
            "NavSelectedBrush" => d ? C(0x16, 0xFF, 0xFF, 0xFF) : C(0x0F, 0x00, 0x00, 0x00),
            "NavPressedBrush" => d ? C(0x0F, 0xFF, 0xFF, 0xFF) : C(0x0D, 0x00, 0x00, 0x00),

            // 主题色
            "AccentBrush" => raw,
            "AccentTextBrush" => disp,
            "AccentBrush2" => disp,
            "AccentSubtleBrush" => Color.FromArgb(0x26, raw.R, raw.G, raw.B),
            "AccentSubtle2Brush" => Color.FromArgb(0x3D, raw.R, raw.G, raw.B),
            "AccentContrastBrush" => IsLightColor(raw) ? C(0x00, 0x00, 0x00) : C(0xFF, 0xFF, 0xFF),
            "AccentFillBrush" => raw,
            "OnAccentBrush" => ChooseForeground(raw),

            // 状态色
            "GoodBrush" => d ? C(0x6C, 0xCB, 0x5F) : C(0x0F, 0x7B, 0x0F),
            "WarnBrush" => d ? C(0xFC, 0xE1, 0x00) : C(0x9D, 0x5D, 0x00),
            "PendingFillBrush" => d ? C(0x2E, 0xFC, 0xE1, 0x00) : C(0x26, 0x9D, 0x5D, 0x00),
            "BadBrush" => d ? C(0xFF, 0x99, 0xA4) : C(0xC4, 0x2B, 0x1C),

            // 对话框 / 浮出层 / 纯色窗口底
            "DialogBackgroundBrush" => d ? C(0x2B, 0x2B, 0x2B) : C(0xF9, 0xF9, 0xF9),
            "DialogBorderBrush" => d ? C(0x26, 0xFF, 0xFF, 0xFF) : C(0x14, 0x00, 0x00, 0x00),
            "WindowSolidBrush" => WindowSolidColor,
            "FlyoutBackgroundBrush" => d ? C(0x2C, 0x2C, 0x2C) : C(0xF9, 0xF9, 0xF9),
            "FlyoutBorderBrush" => d ? C(0x2E, 0xFF, 0xFF, 0xFF) : C(0x17, 0x00, 0x00, 0x00),
            // WinUI MenuFlyoutItem 的悬停 / 按下填充（SubtleFillColorSecondary / Tertiary）
            "MenuFlyoutItemHoverBrush" => d ? C(0x14, 0xFF, 0xFF, 0xFF) : C(0x0A, 0x00, 0x00, 0x00),
            "MenuFlyoutItemPressedBrush" => d ? C(0x0A, 0xFF, 0xFF, 0xFF) : C(0x06, 0x00, 0x00, 0x00),

            // 滑块
            "SliderTrackBrush" => d ? C(0x3D, 0xFF, 0xFF, 0xFF) : C(0x33, 0x00, 0x00, 0x00),
            "SliderThumbInnerBrush" => C(0xFF, 0xFF, 0xFF),

            // Win11 细滚动条
            "ScrollThumbBrush" => d ? C(0x66, 0xFF, 0xFF, 0xFF) : C(0x66, 0x00, 0x00, 0x00),
            "ScrollThumbHoverBrush" => d ? C(0x8C, 0xFF, 0xFF, 0xFF) : C(0x8C, 0x00, 0x00, 0x00),
            "ScrollThumbPressedBrush" => d ? C(0xAA, 0xFF, 0xFF, 0xFF) : C(0xAA, 0x00, 0x00, 0x00),

            // 最小模式浮层导航的轻遮罩
            "PaneScrimBrush" => d ? C(0x4D, 0x00, 0x00, 0x00) : C(0x33, 0x00, 0x00, 0x00),

            _ => d ? C(0xFF, 0xFF, 0xFF) : C(0x1A, 0x1A, 0x1A),
        };
    }

    // ---------------- 内部实现 ----------------

    private static void ApplyInternal()
    {
        if (!_initialized) return;
        _applying = true;
        try
        {
            SystemIsDark = ReadSystemIsDark();
            SystemAccentColor = ReadSystemAccent();
            IsDark = Mode switch
            {
                ThemeMode.Dark => true,
                ThemeMode.Light => false,
                _ => SystemIsDark,
            };
            // 注意：WinUI 3 非打包桌面程序在运行期设置 Application.Current.RequestedTheme 会抛
            // COMException(0x80131515)，并中断后续强调色资源写入；弹窗/浮出层主题由
            // Root.RequestedTheme 与 ContentDialog.RequestedTheme 显式锁定，不在此处设置应用级主题。
            RawAccent = AccentFollowSystem ? SystemAccentColor : ParseHex(CustomAccentHex, Color.FromArgb(255, 0x00, 0x78, 0xD4));
            DisplayAccent = ToDisplayAccent(RawAccent, IsDark);
            ApplyAccentResources(RawAccent);
            AppLog.Write($"theme applied: mode={Mode.ToString().ToLowerInvariant()} dark={IsDark} systemDark={SystemIsDark} " +
                         $"accent={Hex(RawAccent)} followSystem={AccentFollowSystem} display={Hex(DisplayAccent)}");
        }
        catch (Exception ex)
        {
            AppLog.Write("theme apply error: " + ex);
        }
        finally
        {
            _applying = false;
        }
        try { Changed?.Invoke(); } catch (Exception ex) { AppLog.Write("theme Changed handler error: " + ex); }
    }

    // WinUI 3 的 ToggleSwitchFillOn / CheckBoxCheckBackgroundFillChecked / SliderTrackValueFill 等
    // 都是 StaticResource 指向 AccentFillColor*Brush，控件模板加载时会缓存画刷对象实例；
    // 因此同 key 的画刷必须全程复用、只原地改 Color/Opacity，不能每次 new 一个替换。
    // 同时严格按 Microsoft.UI.Themes/generic.xaml 的官方派生规则设置填充/文字画刷：
    // 暗色 AccentFillColorDefaultBrush = SystemAccentColorLight2，亮色 = SystemAccentColorDark1，
    // 派生色与 WinUI 自身主题字典完全一致，跟随系统时不再出现两套冲突的主题色。
    private static readonly Dictionary<string, SolidColorBrush> _accentBrushes = new();

    private static void SetAccentBrush(string key, WinColor color, double opacity = 1.0)
    {
        var res = Application.Current?.Resources;
        if (res is null) return;
        if (_accentBrushes.TryGetValue(key, out var brush))
        {
            brush.Color = color;
            brush.Opacity = opacity;
            return;
        }
        brush = new SolidColorBrush(color) { Opacity = opacity };
        _accentBrushes[key] = brush;
        res[key] = brush;
    }

    private static void ApplyAccentResources(WinColor raw)
    {
        var res = Application.Current?.Resources;
        if (res is null) return;
        res["SystemAccentColor"] = raw;
        WinColor light1 = Lighten(raw, 0.12), light2 = Lighten(raw, 0.24), light3 = Lighten(raw, 0.36);
        WinColor dark1 = Darken(raw, 0.12), dark2 = Darken(raw, 0.24), dark3 = Darken(raw, 0.36);
        res["SystemAccentColorLight1"] = light1;
        res["SystemAccentColorLight2"] = light2;
        res["SystemAccentColorLight3"] = light3;
        res["SystemAccentColorDark1"] = dark1;
        res["SystemAccentColorDark2"] = dark2;
        res["SystemAccentColorDark3"] = dark3;

        if (IsDark)
        {
            // generic.xaml line 2080-2082 / 2049-2051
            SetAccentBrush("AccentFillColorDefaultBrush", light2);
            SetAccentBrush("AccentFillColorSecondaryBrush", light2, 0.9);
            SetAccentBrush("AccentFillColorTertiaryBrush", light2, 0.8);
            SetAccentBrush("AccentTextFillColorPrimaryBrush", light3);
            SetAccentBrush("AccentTextFillColorSecondaryBrush", light3);
            SetAccentBrush("AccentTextFillColorTertiaryBrush", light2);
        }
        else
        {
            // generic.xaml line 7673-7675 / 7642-7644
            SetAccentBrush("AccentFillColorDefaultBrush", dark1);
            SetAccentBrush("AccentFillColorSecondaryBrush", dark1, 0.9);
            SetAccentBrush("AccentFillColorTertiaryBrush", dark1, 0.8);
            SetAccentBrush("AccentTextFillColorPrimaryBrush", dark2);
            SetAccentBrush("AccentTextFillColorSecondaryBrush", dark3);
            SetAccentBrush("AccentTextFillColorTertiaryBrush", dark1);
        }
    }

    /// <summary>始终返回显式 Dark/Light，避免 Default 在系统与显式主题之间产生弹窗浅色歧义。</summary>
    public static ElementTheme ElementTheme => IsDark ? ElementTheme.Dark : ElementTheme.Light;

    // ---------------- 系统主题 / 主题色读取 ----------------

    private static bool ReadSystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        try
        {
            var bg = new UISettings().GetColorValue(UIColorType.Background);
            return (bg.R + bg.G + bg.B) < 384;
        }
        catch { }
        return true;
    }

    private static WinColor ReadSystemAccent()
    {
        // 1) 注册表 DWM\AccentColor（0xAABBGGRR）：Windows“个性化 → 颜色”的当前强调色
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int v && v != 0)
                return Color.FromArgb(255, (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
        }
        catch { }
        // 2) 资源管理器强调色
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (key?.GetValue("AccentColorMenu") is int v && v != 0)
                return Color.FromArgb(255, (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
        }
        catch { }
        // 3) UISettings 兜底
        try
        {
            var c = new UISettings().GetColorValue(UIColorType.Accent);
            if (c.R + c.G + c.B > 0) return Color.FromArgb(255, c.R, c.G, c.B);
        }
        catch { }
        return ParseHex(DefaultAccentHex, Color.FromArgb(255, 0x00, 0x78, 0xD4));
    }

    // ---------------- 颜色工具 ----------------

    public static ThemeMode ParseMode(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "light" => ThemeMode.Light,
        "dark" => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    public static string ModeToKey(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "light",
        ThemeMode.Dark => "dark",
        _ => "system",
    };

    public static string NormalizeHex(string? raw, string fallback)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 0) return fallback;
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length == 4)
            s = $"#{s[1]}{s[1]}{s[2]}{s[2]}{s[3]}{s[3]}";
        if (s.Length != 7) return fallback;
        try
        {
            _ = byte.Parse(s.AsSpan(1, 2), NumberStyles.HexNumber);
            _ = byte.Parse(s.AsSpan(3, 2), NumberStyles.HexNumber);
            _ = byte.Parse(s.AsSpan(5, 2), NumberStyles.HexNumber);
            return s.ToUpperInvariant();
        }
        catch { return fallback; }
    }

    public static WinColor ParseHex(string? hex, WinColor fallback)
    {
        string s = NormalizeHex(hex, "");
        if (s.Length != 7) return fallback;
        try
        {
            byte r = byte.Parse(s.AsSpan(1, 2), NumberStyles.HexNumber);
            byte g = byte.Parse(s.AsSpan(3, 2), NumberStyles.HexNumber);
            byte b = byte.Parse(s.AsSpan(5, 2), NumberStyles.HexNumber);
            return Color.FromArgb(255, r, g, b);
        }
        catch { return fallback; }
    }

    public static string Hex(WinColor c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    public static string ToHex(WinColor c) => Hex(c);

    /// <summary>与 Win11 一致：暗色主题下把主题色提亮用于文字/图标，亮色主题下压暗，保证在窗口背景上的可读性。</summary>
    public static WinColor ToDisplayAccent(WinColor c, bool dark)
    {
        RgbToHsl(c, out double h, out double s, out double l);
        l = dark ? Math.Clamp(Math.Max(l, 0.68), 0.0, 0.86) : Math.Clamp(Math.Min(l, 0.38), 0.22, 1.0);
        return HslToRgb(h, s, l);
    }

    /// <summary>按背景亮度选择黑/白前景文字。</summary>
    public static bool IsLightColor(WinColor c)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        double lum = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        return lum > 0.42;
    }

    public static WinColor Lighten(WinColor c, double amount) => Mix(c, Color.FromArgb(255, 255, 255, 255), amount);
    public static WinColor Darken(WinColor c, double amount) => Mix(c, Color.FromArgb(255, 0, 0, 0), amount);

    private static WinColor Mix(WinColor a, WinColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static void RgbToHsl(WinColor c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        l = (max + min) / 2.0;
        if (d <= 1e-9) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = 60.0 * (((g - b) / d) % 6.0);
        else if (max == g) h = 60.0 * ((b - r) / d + 2.0);
        else h = 60.0 * ((r - g) / d + 4.0);
        if (h < 0) h += 360.0;
    }

    private static WinColor HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;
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

    private static WinColor WithAlpha(WinColor c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static WinColor ChooseForeground(WinColor bg) =>
        IsLightColor(bg) ? Color.FromArgb(255, 0x00, 0x00, 0x00) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    private static WinColor C(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
    private static WinColor C(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
    private static WinColor A(byte alpha, byte r, byte g, byte b, double factor) =>
        Color.FromArgb((byte)Math.Clamp((int)Math.Round(alpha * Math.Clamp(factor, 0.1, 1.0)), 0, 255), r, g, b);
}