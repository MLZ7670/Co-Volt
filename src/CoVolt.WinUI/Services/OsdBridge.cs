using System;
using System.Linq;
using System.Threading;
using CoVolt.App.Services;
using CoVolt.Core.Config;
using CoVolt.Core.Interop;
using CoVolt.Core.Sampling;
using CoVolt.Osd;
using WpfDispatcher = System.Windows.Threading.Dispatcher;

namespace CoVolt.WinUI.Services;

/// <summary>
/// WinUI 3 主程序与 WPF OSD 浮窗的桥接：在独立 STA 线程运行 WPF 窗口，
/// 互不干扰 Dispatcher，拖动与透明合成完全沿用 ThinkBookToolkit 的机制。
/// </summary>
public static class OsdBridge
{
    private static readonly object Gate = new();
    private static Thread? _thread;
    private static WpfDispatcher? _dispatcher;
    private static OsdOverlay? _overlay;
    private static AppState? _state;
    private static int _intervalMs = 1000;
    private static DateTime _lastRender;

    public static bool IsActive => _overlay is not null;

    private static OsdConfig ReadConfig(AppState state)
    {
        var cfg = state.Config;
        _intervalMs = Math.Clamp(cfg.GetInt("OSD", "interval_ms", 1000), 200, 5000);
        var allKeys = OsdLabels.Items.Select(x => x.Key).ToArray();
        string[] order = (cfg.Get("OSD", "order", string.Join(",", allKeys)) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(allKeys.Contains).ToArray();
        order = order.Concat(allKeys.Where(k => !order.Contains(k))).ToArray();
        var enabled = new HashSet<string>((cfg.Get("OSD", "items", "load,pavg,eavg,max,temp,power") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (enabled.Count == 0) enabled = new HashSet<string>(new[] { "load", "pavg", "eavg", "max", "temp", "power" });
        string[] items = order.Where(enabled.Contains).ToArray();
        double? x = cfg.Get("OSD", "x", "-1") is string sx && double.TryParse(sx, out double dx) && dx >= 0 ? dx : null;
        double? y = cfg.Get("OSD", "y", "-1") is string sy && double.TryParse(sy, out double dy) && dy >= 0 ? dy : null;
        bool vertical = (cfg.Get("OSD", "orientation", "horizontal") ?? "").Trim()
            .Equals("vertical", StringComparison.OrdinalIgnoreCase);
        return new OsdConfig(
            Math.Clamp(cfg.GetInt("OSD", "opacity", 50), 0, 100),
            Math.Clamp(cfg.GetInt("OSD", "font_size", 20), 10, 36),
            _intervalMs,
            cfg.GetBool("OSD", "lock", false),
            cfg.Get("OSD", "bg_color", OsdConfig.DefaultBg) ?? OsdConfig.DefaultBg,
            cfg.Get("OSD", "title_color", OsdConfig.DefaultTitle) ?? OsdConfig.DefaultTitle,
            cfg.Get("OSD", "label_color", OsdConfig.DefaultLabel) ?? OsdConfig.DefaultLabel,
            cfg.Get("OSD", "value_color", OsdConfig.DefaultValue) ?? OsdConfig.DefaultValue,
            cfg.Get("OSD", "warn_color", OsdConfig.DefaultWarn) ?? OsdConfig.DefaultWarn,
            cfg.Get("OSD", "hot_color", OsdConfig.DefaultHot) ?? OsdConfig.DefaultHot,
            items, x, y, vertical,
            Math.Clamp(cfg.GetInt("OSD", "label_font_size", 20), 10, 36));
    }

    public static void Sync(AppState state, bool selfTest = false)
    {
        _state = state;
        if (state.Config.GetInt("OSD", "ver", 0) < 2)
        {
            if (state.Config.GetInt("OSD", "opacity", 70) == 70) state.Config.Set("OSD", "opacity", 50, defer: true);
            state.Config.Set("OSD", "ver", 2, defer: true);
            state.Config.Save();
        }
        if (state.Config.GetInt("OSD", "ver", 0) < 3)
        {
            // 数值/标签字号独立可调，默认均为 20px；仅迁移历史默认值，不动用户已自定义的字号
            int oldFont = state.Config.GetInt("OSD", "font_size", 20);
            if (oldFont is 22 or 26) state.Config.Set("OSD", "font_size", 20, defer: true);
            if (state.Config.GetInt("OSD", "label_font_size", -1) < 0) state.Config.Set("OSD", "label_font_size", 20, defer: true);
            state.Config.Set("OSD", "ver", 3, defer: true);
            state.Config.Save();
        }
        bool enabled = !selfTest && state.Config.GetBool("OSD", "enabled", false);
        if (!enabled) { Stop(); return; }
        var cfg = ReadConfig(state);
        lock (Gate)
        {
            var disp = _dispatcher;
            var ov = _overlay;
            if (disp is not null && ov is not null)
            {
                try { disp.BeginInvoke(new Action(() => ov.ApplyConfig(cfg))); }
                catch (Exception ex) { AppLog.Write("osd update error: " + ex.Message); }
                return;
            }
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var overlay = new OsdOverlay(cfg, !Loc.IsEnglish);
                    overlay.PositionChanged += (x, y) =>
                    {
                        try
                        {
                            _state?.Config.Set("OSD", "x", (int)Math.Round(x), defer: true);
                            _state?.Config.Set("OSD", "y", (int)Math.Round(y), defer: true);
                            _state?.Config.Save();
                        }
                        catch { }
                    };
                    _overlay = overlay;
                    _dispatcher = WpfDispatcher.CurrentDispatcher;
                    overlay.Show();
                    ready.Set();
                    WpfDispatcher.Run();
                }
                catch (Exception ex)
                {
                    AppLog.Write("osd wpf error: " + ex);
                    ready.Set();
                }
                finally
                {
                    _dispatcher = null;
                    _overlay = null;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            _thread = thread;
            thread.Start();
            ready.Wait(3000);
        }
        App.MainWin?.UpdatePollingState();
    }

    public static void OnSample(Sample sample)
    {
        var disp = _dispatcher;
        var ov = _overlay;
        if (disp is null || ov is null) return;
        var now = DateTime.UtcNow;
        if (now - _lastRender < TimeSpan.FromMilliseconds(_intervalMs)) return;
        _lastRender = now;
        // 在采样线程预计算显示文本，WPF 线程只负责更新 TextBlock
        var values = OsdMetrics.Compute(sample, out int tempC);
        try { disp.BeginInvoke(new Action(() => { try { ov.Update(values, tempC); } catch { } })); }
        catch { }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            var disp = _dispatcher;
            var ov = _overlay;
            _dispatcher = null;
            _overlay = null;
            _thread = null;
            if (disp is not null && ov is not null)
            {
                try { disp.BeginInvoke(new Action(() => { try { ov.Close(); } catch { } })); }
                catch { }
            }
        }
        App.MainWin?.UpdatePollingState();
    }
}
