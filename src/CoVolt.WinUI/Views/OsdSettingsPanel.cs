using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CoVolt.App.Services;
using CoVolt.WinUI.Controls;
using CoVolt.WinUI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinColor = Windows.UI.Color;
using System.Numerics;

namespace CoVolt.WinUI.Views;

/// <summary>
/// OSD 悬浮监控设置面板，配置参考 ThinkBookToolkit：透明度、背景/文字颜色、字号、
/// 显示项勾选、刷新间隔、位置锁定穿透。所有项写入 [OSD] 配置节并即时生效。
/// </summary>
internal static class OsdSettingsPanel
{
    internal static readonly (string Key, string Zh, string En)[] Items =
    {
        ("load",  "利用率",         "Utilization"),
        ("pavg",  "性能核平均频率", "P-core avg"),
        ("eavg",  "能效核平均频率", "E-core avg"),
        ("max",   "最高频率",       "Max frequency"),
        ("temp",  "温度",           "Temperature"),
        ("power", "功耗",           "Power"),
        ("volt",  "电压",           "Voltage"),
        ("ring",  "Ring 频率",      "Ring frequency"),
    };

    internal const string DefaultItems = "load,pavg,eavg,max,temp,power";
    internal const string DefaultBg = "0E131D", DefaultTitle = "7C9CFF", DefaultLabel = "B6C2D8",
        DefaultValue = "FFFFFF", DefaultWarn = "FFD166", DefaultHot = "F87171";

    internal static FrameworkElement Build(AppState state)
    {
        var cfg = state.Config;
        var card = Ui.Card(Loc.Tr("OSD 悬浮监控"), out var body);
        // 拖动行抬升时向卡片平面投影，产生真正的“悬浮”感
        var dragShadow = new ThemeShadow();
        dragShadow.Receivers.Add(card);
        var enable = new ToggleSwitch { IsOn = cfg.GetBool("OSD", "enabled", false) };
        // 未打开 OSD 时只显示启用开关，其余相关设置全部隐藏
        var details = new StackPanel
        {
            Spacing = 0,
            Visibility = enable.IsOn ? Visibility.Visible : Visibility.Collapsed,
        };
        body.Children.Add(Row("启用 OSD 悬浮监控", "置顶小窗；隐藏到托盘时仍刷新", enable));
        details.Children.Add(Ui.Muted(Loc.Tr("桌面置顶悬浮窗；按住卡片即可拖动并自动保存位置。关闭时与原版后台占用一致，开启后仅在可见期间恢复采样。"), 12));

        // 滑块连续变化防抖：拖动过程中只更新数值文本，松手后统一重建 OSD 卡片，避免高频重建
        var debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(120);
        debounce.Tick += (_, _) => { debounce.Stop(); OsdBridge.Sync(state); };
        void ScheduleSync() { debounce.Stop(); debounce.Start(); }

        // 布局方向（横排 / 竖排）
        var orientation = new ComboBox { MinWidth = 170 };
        orientation.Items.Add(new ComboBoxItem { Content = Loc.Tr("横向"), Tag = "horizontal" });
        orientation.Items.Add(new ComboBoxItem { Content = Loc.Tr("竖向"), Tag = "vertical" });
        string curOri = (cfg.Get("OSD", "orientation", "horizontal") ?? "").Trim().ToLowerInvariant();
        orientation.SelectedIndex = curOri == "vertical" ? 1 : 0;
        orientation.SelectionChanged += (_, _) =>
        {
            if (orientation.SelectedItem is not ComboBoxItem it || it.Tag is not string tag) return;
            cfg.Set("OSD", "orientation", tag, defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        };
        details.Children.Add(LabelRow("布局方向", orientation));

        var lockPos = new ToggleSwitch { IsOn = cfg.GetBool("OSD", "lock", false) };
        details.Children.Add(Row("锁定位置（鼠标穿透）", "不可拖动、不拦截鼠标，适合全屏或游戏时使用", lockPos));
        enable.Toggled += (_, _) =>
        {
            details.Visibility = enable.IsOn ? Visibility.Visible : Visibility.Collapsed;
            cfg.Set("OSD", "enabled", enable.IsOn, defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        };
        lockPos.Toggled += (_, _) =>
        {
            cfg.Set("OSD", "lock", lockPos.IsOn, defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        };

        // 不透明度
        int opacity = Math.Clamp(cfg.GetInt("OSD", "opacity", 50), 0, 100);
        var opacitySlider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5, Value = opacity, Width = 220 };
        var opacityText = Ui.Muted(opacity + "%", 12.5);
        details.Children.Add(SliderRow("不透明度", opacitySlider, opacityText));
        opacitySlider.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(opacitySlider.Value);
            opacityText.Text = v + "%";
            cfg.Set("OSD", "opacity", v, defer: true);
            cfg.Save();
            ScheduleSync();
        };

        // 数值字号与标签字号独立可调，默认均 20px
        int fontSize = Math.Clamp(cfg.GetInt("OSD", "font_size", 20), 10, 36);
        var fontSlider = new Slider { Minimum = 10, Maximum = 36, StepFrequency = 1, Value = fontSize, Width = 220 };
        var fontText = Ui.Muted(fontSize + " px", 12.5);
        details.Children.Add(SliderRow("数值字号", fontSlider, fontText));
        fontSlider.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(fontSlider.Value);
            fontText.Text = v + " px";
            cfg.Set("OSD", "font_size", v, defer: true);
            cfg.Save();
            ScheduleSync();
        };

        int labelFontSize = Math.Clamp(cfg.GetInt("OSD", "label_font_size", 20), 10, 36);
        var labelFontSlider = new Slider { Minimum = 10, Maximum = 36, StepFrequency = 1, Value = labelFontSize, Width = 220 };
        var labelFontText = Ui.Muted(labelFontSize + " px", 12.5);
        details.Children.Add(SliderRow("标签字号", labelFontSlider, labelFontText));
        labelFontSlider.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(labelFontSlider.Value);
            labelFontText.Text = v + " px";
            cfg.Set("OSD", "label_font_size", v, defer: true);
            cfg.Save();
            ScheduleSync();
        };

        // 刷新间隔
        var interval = new ComboBox { MinWidth = 170 };
        var intervals = new[] { ("500 ms", 500), ("1000 ms（推荐）", 1000), ("1500 ms", 1500), ("2000 ms", 2000), ("3000 ms", 3000) };
        foreach (var (t, ms) in intervals) interval.Items.Add(new ComboBoxItem { Content = Loc.Tr(t), Tag = ms });
        int curMs = cfg.GetInt("OSD", "interval_ms", 1000);
        interval.SelectedIndex = 1;
        for (int i = 0; i < interval.Items.Count; i++)
            if (interval.Items[i] is ComboBoxItem it && it.Tag is int ms && ms == curMs) interval.SelectedIndex = i;
        interval.SelectionChanged += (_, _) =>
        {
            if (interval.SelectedItem is not ComboBoxItem it || it.Tag is not int ms) return;
            cfg.Set("OSD", "interval_ms", ms, defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        };
        details.Children.Add(LabelRow("OSD 刷新间隔", interval));

        // 显示项：勾选 + 手柄拖动排序（顺序即 OSD 横排显示顺序）
        var allKeys = Items.Select(it => it.Key).ToArray();
        var order = (cfg.Get("OSD", "order", string.Join(",", allKeys)) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(allKeys.Contains).ToList();
        order.AddRange(allKeys.Where(k => !order.Contains(k)));
        var selected = new HashSet<string>((cfg.Get("OSD", "items", DefaultItems) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (selected.Count == 0) selected = new HashSet<string>(DefaultItems.Split(','));
        void SaveItems()
        {
            cfg.Set("OSD", "order", string.Join(",", order), defer: true);
            cfg.Set("OSD", "items", string.Join(",", order.Where(selected.Contains)), defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        }
        var listPanel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 6) };
        string? dragKey = null;
        void Rebuild()
        {
            listPanel.Children.Clear();
            for (int i = 0; i < order.Count; i++)
            {
                string key = order[i];
                var def = Items.First(it => it.Key == key);
                bool dragging = key == dragKey;
                var handle = new TextBlock
                {
                    Text = "\u22EE\u22EE", // 竖向省略点，提示可按住拖动
                    FontFamily = Ui.AppFont,
                    FontSize = 14,
                    Foreground = ThemeService.Brush(dragging ? "AccentTextBrush" : "TextTertiaryBrush"),
                    Width = 26,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(0, 6, 0, 6),
                };
                handle.PointerPressed += (_, e) =>
                {
                    dragKey = key;
                    listPanel.CapturePointer(e.Pointer);
                    Rebuild(); // 按下即高亮当前行
                    e.Handled = true;
                };
                var cb = new CheckBox
                {
                    Content = Loc.Pick(def.Zh, def.En),
                    IsChecked = selected.Contains(key),
                    MinWidth = 160,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                cb.Checked += (_, _) => { selected.Add(key); SaveItems(); };
                cb.Unchecked += (_, _) => { selected.Remove(key); SaveItems(); };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(handle);
                row.Children.Add(cb);
                var box = new Border
                {
                    Child = row,
                    Background = dragging ? ThemeService.Brush("FlyoutBackgroundBrush") : null,
                    BorderBrush = dragging ? ThemeService.Brush("AccentFillBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = dragging ? new Thickness(1) : new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    Padding = dragging ? new Thickness(6, 4, 6, 4) : new Thickness(4, 2, 4, 2),
                    Shadow = dragging ? dragShadow : null,
                    Translation = dragging ? new Vector3(0, 2, 28) : default,
                };
                if (dragging)
                    ElementCompositionPreview.GetElementVisual(box).Scale = new Vector3(1.02f, 1.02f, 1f);
                listPanel.Children.Add(box);
            }
        }
        listPanel.PointerMoved += (_, e) =>
        {
            if (dragKey is null) return;
            double y = e.GetCurrentPoint(listPanel).Position.Y;
            double acc = 0;
            int target = order.Count - 1;
            for (int i = 0; i < listPanel.Children.Count; i++)
            {
                double h = listPanel.Children[i] is FrameworkElement fe && fe.ActualHeight > 0 ? fe.ActualHeight : 34;
                if (y < acc + h / 2) { target = i; break; }
                acc += h + 2;
            }
            int cur = order.IndexOf(dragKey);
            if (cur < 0 || cur == target) return;
            order.RemoveAt(cur);
            order.Insert(target, dragKey);
            Rebuild();
            e.Handled = true;
        };
        void EndDrag(PointerRoutedEventArgs e)
        {
            if (dragKey is null) return;
            dragKey = null;
            try { listPanel.ReleasePointerCapture(e.Pointer); } catch { }
            Rebuild(); // 松手恢复常态
            SaveItems();
        }
        listPanel.PointerReleased += (_, e) => EndDrag(e);
        listPanel.PointerCaptureLost += (_, _) => { if (dragKey is not null) { dragKey = null; Rebuild(); SaveItems(); } };
        Rebuild();
        details.Children.Add(Ui.T(Loc.Tr("显示项目（拖动排序）"), 13, "TextSecondaryBrush"));
        details.Children.Add(listPanel);

        // 颜色
        details.Children.Add(new Border { Height = 1, Background = ThemeService.Brush("DividerBrush"), Margin = new Thickness(0, 10, 0, 10) });
        details.Children.Add(Ui.T(Loc.Tr("外观颜色"), 13, "TextSecondaryBrush"));
        details.Children.Add(Ui.Muted(Loc.Tr("六位十六进制 RGB，例如 0E131D；输入后按回车或点右侧色块生效。"), 11.5));
        details.Children.Add(ColorRow("背景颜色", cfg, "bg_color", DefaultBg, state));
        details.Children.Add(ColorRow("标签颜色", cfg, "label_color", DefaultLabel, state));
        details.Children.Add(ColorRow("数值颜色", cfg, "value_color", DefaultValue, state));
        details.Children.Add(ColorRow("警告颜色", cfg, "warn_color", DefaultWarn, state));
        details.Children.Add(ColorRow("严重颜色", cfg, "hot_color", DefaultHot, state));

        body.Children.Add(details);
        return card;
    }

    private static FrameworkElement ColorRow(string title, CoVolt.Core.Config.IniFile cfg, string key, string fallback, AppState state)
    {
        string raw = (cfg.Get("OSD", key, fallback) ?? "").Trim().Replace("#", "").ToUpperInvariant();
        if (raw.Length != 6) raw = fallback;
        var swatch = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(WinColor.FromArgb(0xFF, 0x88, 0x88, 0x88)),
            Background = new SolidColorBrush(ParseHex(raw)),
        };
        var box = Ui.Edit(raw, "RRGGBB", 100);
        box.MaxLength = 7;
        void Commit()
        {
            string text = box.Text.Trim().Replace("#", "").ToUpperInvariant();
            if (text.Length != 6 || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                box.Text = raw;
                return;
            }
            raw = text;
            swatch.Background = new SolidColorBrush(ParseHex(raw));
            cfg.Set("OSD", key, raw, defer: true);
            cfg.Save();
            OsdBridge.Sync(state);
        }
        box.TextChanged += (_, _) =>
        {
            string text = box.Text.Trim().Replace("#", "").ToUpperInvariant();
            if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                swatch.Background = new SolidColorBrush(ParseHex(text));
        };
        box.LosingFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Commit(); e.Handled = true; } };
        swatch.PointerPressed += (_, _) => Commit();

        var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lab = Ui.T(Loc.Tr(title), 13, "TextSecondaryBrush");
        lab.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lab, 0); Grid.SetColumn(swatch, 1); Grid.SetColumn(box, 2);
        g.Children.Add(lab); g.Children.Add(swatch); g.Children.Add(box);
        return g;
    }

    internal static WinColor ParseHex(string hex)
    {
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            return WinColor.FromArgb(0xFF, 0x0E, 0x13, 0x1D);
        byte r = Convert.ToByte(hex[..2], 16), g = Convert.ToByte(hex[2..4], 16), b = Convert.ToByte(hex[4..6], 16);
        return WinColor.FromArgb(0xFF, r, g, b);
    }

    private static FrameworkElement Row(string title, string desc, ToggleSwitch toggle)
    {
        var outer = Ui.V(0);
        var g = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = Ui.V(1);
        sp.Children.Add(Ui.T(Loc.Tr(title), 13));
        sp.Children.Add(Ui.Muted(Loc.Tr(desc), 12));
        g.Children.Add(sp);
        toggle.OnContent = ""; toggle.OffContent = "";
        toggle.MinWidth = 0;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(toggle, 1);
        g.Children.Add(toggle);
        outer.Children.Add(g);
        return outer;
    }

    private static FrameworkElement SliderRow(string title, Slider slider, TextBlock value)
    {
        var g = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lab = Ui.T(Loc.Tr(title), 13, "TextSecondaryBrush");
        lab.VerticalAlignment = VerticalAlignment.Center;
        var wrap = Ui.H(10);
        wrap.VerticalAlignment = VerticalAlignment.Center;
        wrap.Children.Add(slider);
        wrap.Children.Add(value);
        Grid.SetColumn(lab, 0); Grid.SetColumn(wrap, 1);
        g.Children.Add(lab); g.Children.Add(wrap);
        return g;
    }

    private static FrameworkElement LabelRow(string title, FrameworkElement control)
    {
        var g = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lab = Ui.T(Loc.Tr(title), 13, "TextSecondaryBrush");
        lab.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lab, 0); Grid.SetColumn(control, 1);
        g.Children.Add(lab); g.Children.Add(control);
        return g;
    }
}
