using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CoVolt.Core.Config;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CoVolt.WinUI.Services;

/// <summary>
/// 界面语言服务：支持 跟随系统 / 简体中文 / English，配置项为 [UI] language。
/// 中文文案保留为源码原文；切换 English 时由内置词典与少量动态规则在显示层翻译，
/// 切换语言不修改业务逻辑与配置文件内容。
/// </summary>
public static partial class Loc
{
    public const string ModeSystem = "system";
    public const string ModeChinese = "zh-CN";
    public const string ModeEnglish = "en-US";

    public static string Mode { get; private set; } = ModeSystem;
    public static bool IsEnglish { get; private set; }
    public static string EffectiveCode => IsEnglish ? ModeEnglish : ModeChinese;

    private static readonly ConditionalWeakTable<TextBlock, object> HookedText = new();
    [ThreadStatic] private static bool _inTextHook;

    public static void Initialize(IniFile cfg) => SetMode(cfg.Get("UI", "language", ModeSystem));

    public static void SetMode(string? raw)
    {
        Mode = NormalizeMode(raw);
        IsEnglish = ResolveEnglish(Mode);
        // 托盘通知顶部的应用名随界面语言切换（中文 MSR调校面板 / 英文 CoVolt MSR Panel）
        TrayIcon.RegisterAppIdentity(Pick("MSR调校面板", "CoVolt MSR Panel"));
    }

    public static string NormalizeMode(string? raw)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        return s switch
        {
            "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" or "chinese" or "中文" => ModeChinese,
            "en" or "en-us" or "en-gb" or "english" => ModeEnglish,
            _ => ModeSystem,
        };
    }

    public static string ModeToKey(string? raw) => NormalizeMode(raw);

    private static bool ResolveEnglish(string mode) => mode switch
    {
        ModeEnglish => true,
        ModeChinese => false,
        _ => SystemPrefersEnglish(),
    };

    /// <summary>系统首选界面语言是否为英文（非中文即回退 English）。</summary>
    public static bool SystemPrefersEnglish()
    {
        try
        {
            string name = CultureInfo.CurrentUICulture.Name;
            if (!string.IsNullOrEmpty(name))
                return !name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return false;
    }

    public static string EffectiveLanguageName => IsEnglish ? "English" : "简体中文";

    public static string SystemLanguageName => SystemPrefersEnglish() ? "English" : "简体中文";

    /// <summary>按当前语言在 中文 / English 两个字面量之间选择（用于新增文案，避免进入词典）。</summary>
    public static string Pick(string zh, string en) => IsEnglish ? en : zh;

    public static string Ordinal(int n)
    {
        int mod100 = n % 100;
        if (mod100 is >= 11 and <= 13) return n + "th";
        return (n % 10) switch { 1 => n + "st", 2 => n + "nd", 3 => n + "rd", _ => n + "th" };
    }

    /// <summary>翻译一条中文界面文本；未命中词典/规则时原样返回，避免误伤用户数据与硬件型号。</summary>
    public static string Tr(string? text)
    {
        if (string.IsNullOrEmpty(text) || !IsEnglish || !HasCjk(text)) return text ?? "";
        return TranslateEnglish(text);
    }

    private static string TranslateEnglish(string text)
    {
        if (En.TryGetValue(text, out string? exact)) return exact;

        foreach (var (rx, fmt) in Rules)
        {
            Match m = rx.Match(text);
            if (m.Success) return fmt(m);
        }

        // 动态拼接：如 "无法打开系统设置：" + ex.Message
        foreach (var kv in PrefixEntries)
        {
            if (text.StartsWith(kv.Key, StringComparison.Ordinal))
            {
                string tail = text[kv.Key.Length..];
                return kv.Value + (tail.Length > 0 ? Tr(tail) : "");
            }
        }
        return text;
    }

    public static bool HasCjk(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s)
            if (c >= 0x4E00 && c <= 0x9FFF) return true;
        return false;
    }

    /// <summary>WinUI 页面刷子/文本是静态快照：每次语言或主题切换由宿主重建页面，这里仅在原子句变化后做兜底。</summary>
    public static void Hook(TextBlock? tb)
    {
        if (tb is null || HookedText.TryGetValue(tb, out _)) return;
        HookedText.Add(tb, new object());
        try { tb.RegisterPropertyChangedCallback(TextBlock.TextProperty, OnTextBlockTextChanged); } catch { }
    }

    private static void OnTextBlockTextChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (!IsEnglish || _inTextHook || sender is not TextBlock tb) return;
        string text = tb.Text;
        if (string.IsNullOrEmpty(text) || !HasCjk(text)) return;
        string zh = TranslateEnglish(text);
        if (ReferenceEquals(zh, text) || zh == text) return;
        _inTextHook = true;
        try { tb.Text = zh; }
        finally { _inTextHook = false; }
    }

    private static Dictionary<string, string> BuildEn()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (zh, en) in Entries)
            d[zh] = en;
        return d;
    }

    private static readonly Lazy<Dictionary<string, string>> EnLazy = new(BuildEn);
    private static Dictionary<string, string> En => EnLazy.Value;

    private static readonly Lazy<List<(string Key, string Value)>> PrefixEntriesLazy = new(BuildPrefixes);
    private static List<(string Key, string Value)> PrefixEntries => PrefixEntriesLazy.Value;

    private static List<(string Key, string Value)> BuildPrefixes()
    {
        var list = new List<(string Key, string Value)>();
        foreach (var kv in En)
        {
            if (kv.Key.EndsWith('：') || kv.Key.EndsWith('…') || kv.Key.EndsWith(" - ") || kv.Key.EndsWith(": "))
                list.Add((kv.Key, kv.Value));
        }
        list.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
        return list;
    }

    private static readonly (Regex Rx, Func<Match, string> Fmt)[] Rules = BuildRules();

    private static (Regex, Func<Match, string>) Rule(string pattern, Func<Match, string> fmt, RegexOptions opts = RegexOptions.Singleline)
        => (new Regex(pattern, opts | RegexOptions.CultureInvariant), fmt);

    private static (Regex, Func<Match, string>) Rule(string pattern, string replacement, RegexOptions opts = RegexOptions.Singleline)
    {
        var rx = new Regex(pattern, opts | RegexOptions.CultureInvariant);
        return (rx, m => m.Result(replacement));
    }

    private static string G(Match m, int i) => m.Groups[i].Value;

    private static (Regex, Func<Match, string>)[] BuildRules()
    {
        var list = new List<(Regex, Func<Match, string>)>
        {
            Rule("^自动应用异常：([\\s\\S]*)$", m => "Auto-apply error: " + Tr(G(m, 1))),
            Rule("^plane(\\d+) 失败$", m => "plane" + G(m, 1) + " failed"),
            Rule("^PL 失败: ([\\s\\S]+)$", m => "PL failed: " + Tr(G(m, 1))),
            Rule("^PL4 失败: ([\\s\\S]+)$", m => "PL4 failed: " + Tr(G(m, 1))),
            Rule("^IccMax 失败: ([\\s\\S]+)$", m => "IccMax failed: " + Tr(G(m, 1))),
            Rule("^TjMax 写入失败\\(回读 ([\\s\\S]+)\\)$", m => "TjMax write failed (readback " + G(m, 1) + ")"),
            Rule("^HWP 范围失败 (\\d+) 核$", m => "HWP range failed on " + G(m, 1) + " cores"),
            Rule("^HWP 定频失败核: ([\\s\\S]+)$", m => "HWP fixed frequency failed cores: " + G(m, 1)),
            Rule("^VF\\[(\\d+),(\\d+)\\] 失败$", m => "VF[" + G(m, 1) + "," + G(m, 2) + "] failed"),
            Rule("^已应用并卸载驱动：([\\s\\S]+)$", m => "Applied and unloaded driver: " + Tr(G(m, 1))),
            Rule("^已应用，但卸载驱动失败：([\\s\\S]+)$", m => "Applied, but driver unload failed: " + Tr(G(m, 1))),
            Rule("^电压偏移 ([\\s\\S]+)$", m => "Voltage offsets: " + Tr(G(m, 1))),

            // 硬件访问页
            Rule("^当前通道：([\\s\\S]+?)（([\\s\\S]+?)）$", m => "Current backend: " + Tr(G(m, 1)) + " (" + Tr(G(m, 2)) + ")"),
            Rule("^数据通道不可用：([\\s\\S]+)$", m => "Data backend unavailable: " + Tr(G(m, 1))),
            Rule("^InpOutX64：([\\s\\S]+?) · ([\\s\\S]+)$", m => "InpOutX64: " + Tr(G(m, 1)) + " · " + Tr(G(m, 2))),
            Rule("^MSR 通道：([\\s\\S]+)$", m => "MSR backend: " + Tr(G(m, 1))),
            Rule("^已写入端口 0x([0-9A-Fa-f]+)（(\\d+) 位）= 0x([0-9A-Fa-f]+)$", m => "Wrote port 0x" + G(m, 1) + " (" + G(m, 2) + "-bit) = 0x" + G(m, 3)),
            Rule("^端口 0x([0-9A-Fa-f]+)（(\\d+) 位）读回：0x([0-9A-Fa-f]+)$", m => "Port 0x" + G(m, 1) + " (" + G(m, 2) + "-bit) read back: 0x" + G(m, 3)),
            Rule("^0x([0-9A-Fa-f]+) 读回 DWord：0x([0-9A-Fa-f]+)$", m => "0x" + G(m, 1) + " DWord readback: 0x" + G(m, 2)),
            Rule("^0x([0-9A-Fa-f]+) 起 (\\d+) 字节：\\n?([\\s\\S]*)$", m => G(m, 2) + " bytes from 0x" + G(m, 1) + ":\n" + G(m, 3)),
            Rule("^当前通道：([\\s\\S]*)$", m => "Current backend: " + Tr(G(m, 1))),
            Rule("^已切换通道：([\\s\\S]*)$", m => "Backend switched: " + Tr(G(m, 1))),
            Rule("^切换通道失败：([\\s\\S]*)$", m => "Backend switch failed: " + Tr(G(m, 1))),
            Rule("^驱动已打开 · ([\\s\\S]+)$", m => "Driver opened · " + G(m, 1)),
            Rule("^驱动未打开 · ([\\s\\S]+)$", m => "Driver closed · " + G(m, 1)),
            Rule("^未找到 InpOutx64\\.dll$", _ => "InpOutx64.dll not found"),
            Rule("^InpOutX64 驱动未运行（([\\s\\S]+)）$", _ => "InpOutX64 driver is not running (service inpoutx64 is not installed or failed to start)"),
            Rule("^InpOutX64 驱动不可用$", _ => "InpOutX64 driver unavailable"),

            // 设备信息
            Rule("^([\\s\\S]+?)（([\\s\\S]+?)，第 (\\d+) 代）$", m => Tr(G(m, 1)) + " (" + Tr(G(m, 2)) + ", Gen " + G(m, 3) + ")"),
            Rule("^(\\d+) 核 / (\\d+) 线程$", m => G(m, 1) + " cores / " + G(m, 2) + " threads"),
            Rule("^(\\d+) 核$", m => G(m, 1) == "1" ? "1 core" : G(m, 1) + " cores"),
            Rule("^能力位：([\\s\\S]*)$", m => "Capabilities: " + G(m, 1)),
            Rule("^锁定状态: (未锁定|已锁定（重启前不可修改）)$", m => "Lock state: " + (G(m, 1) == "未锁定" ? "unlocked" : "locked (cannot change until reboot)")),
            Rule("^已读取分核倍频：P (\\d+) 核(?:，E (\\d+) 核)?$", m => "Per-core ratios read: P " + G(m, 1) + " cores" + (m.Groups[2].Success ? ", E " + G(m, 2) + " cores" : "")),
            Rule("^活跃核数倍频写入完成：成功 (\\d+)，失败 (\\d+)$", m => "Active-core ratios written: " + G(m, 1) + " succeeded, " + G(m, 2) + " failed"),
            Rule("^PL(\\d) 已应用$", m => "PL" + G(m, 1) + " applied"),
            Rule("^PL(\\d) 失败：([\\s\\S]*)$", m => "PL" + G(m, 1) + " failed: " + Tr(G(m, 2))),
            Rule("^PL4 已应用：([\\s\\S]+)$", m => "PL4 applied: " + G(m, 1)),
            Rule("^PL4 失败：([\\s\\S]*)$", m => "PL4 failed: " + Tr(G(m, 1))),
            Rule("^MMIO 写入(成功|失败)：(.*)$", m => "MMIO write " + (G(m, 1) == "成功" ? "succeeded" : "failed") + ": " + Tr(G(m, 2))),
            Rule("^当前 PL4：([\\s\\S]+)$", m => "Current PL4: " + G(m, 1)),
            Rule("^PL4 已应用：([\\s\\S]+)$", m => "PL4 applied: " + G(m, 1)),
            Rule("^当前 PL4：([\\s\\S]+)$", m => "Current PL4: " + G(m, 1)),
            Rule("^V/F 写入完成：成功 (\\d+)，失败 (\\d+)(（已保存）)?$", m => "V/F write complete: " + G(m, 1) + " succeeded, " + G(m, 2) + " failed" + (m.Groups[3].Success ? " (saved)" : "")),
            Rule("^已读取 (\\d+) 个 V/F 点$", m => "Read " + G(m, 1) + " V/F points"),
            Rule("^回读 (-?\\d+) mV$", m => "Read back " + G(m, 1) + " mV"),

            // 概览
            Rule("^(\\d+) 代 ([\\s\\S]+)$", m => "Gen " + G(m, 1) + " " + Tr(G(m, 2))),
            Rule("^(-?\\d+) mV 降压$", m => G(m, 1) + " mV undervolt"),
            Rule("^\\+?(\\d+) mV 加压$", m => "+" + G(m, 1) + " mV overvolt"),

            // 功耗页
            Rule("^当前：PL1=([\\d.]+) W，PL2=([\\d.]+) W，Tau=([\\d./]+) s，(已锁定|未锁定)$",
                m => "Current: PL1=" + G(m, 1) + " W, PL2=" + G(m, 2) + " W, Tau=" + G(m, 3) + " s, " + Tr(G(m, 4))),
            Rule("^当前 PL4：([\\d.]+) W$", m => "Current PL4: " + G(m, 1) + " W"),

            // 设置页动态状态
            Rule("^数据通道已切换：([\\s\\S]+)$", m => "Backend switched: " + Tr(G(m, 1))),
            Rule("^切换到 ([\\s\\S]+?) 失败：([\\s\\S]+)$", m => "Failed to switch to " + G(m, 1) + ": " + Tr(G(m, 2))),
            Rule("^已启用：([\\s\\S]+)$", m => "Enabled: " + G(m, 1)),
            Rule("^配置文件: ([\\s\\S]+)$", m => "Config file: " + G(m, 1)),
            Rule("^当前配置文件：([\\s\\S]+)$", m => "Current profile: " + G(m, 1)),
            Rule("^正在跟随系统：Windows 当前为(.+?)模式，Co-Volt 使用(.+?)主题；在 Windows 中切换深浅色后会自动同步。$",
                m => "Following system: Windows is currently in " + Tr(G(m, 1)) + " mode; Co-Volt is using the " + Tr(G(m, 2)) + " theme. It syncs automatically when Windows changes appearance."),
            Rule("^已固定为(.+?)主题（Windows 当前为(.+?)模式，不随系统切换）。$",
                m => "Fixed to the " + Tr(G(m, 1)) + " theme (Windows is currently in " + Tr(G(m, 2)) + " mode; does not follow system changes)."),
            Rule("^主题色已设为跟随系统（([\\s\\S]+)）$", m => "Accent color now follows system (" + G(m, 1) + ")"),
            Rule("^主题色已切换为自定义色 ([\\s\\S]+)$", m => "Accent color switched to custom " + G(m, 1)),
            Rule("^当前系统主题色 ([\\s\\S]+?)（系统为(.+?)模式），Co-Volt 已自动跟随$",
                m => "Current system accent " + G(m, 1) + " (system in " + Tr(G(m, 2)) + " mode); Co-Volt is following it automatically"),
            Rule("^主题色槽位 (\\d+)：([\\s\\S]+?)（点击立即选用；选中后点“自定义颜色…”可修改该槽位）$",
                m => "Accent slot " + G(m, 1) + ": " + G(m, 2) + " (click to apply; select it then choose Custom color… to edit this slot)"),
            Rule("^主题色已切换为 ([\\s\\S]+) 并保存$", m => "Accent color switched to " + G(m, 1) + " and saved"),
            Rule("^已将第 (\\d+) 个主题色槽位改为 ([\\s\\S]+) 并立即生效$", m => "Accent slot " + G(m, 1) + " changed to " + G(m, 2) + " and applied"),
            Rule("^自启配置已切换为：([\\s\\S]+)$", m => "Autostart profile switched to: " + Tr(G(m, 1))),
            Rule("^已加载配置文件：([\\s\\S]+?)（各页面已按配置刷新，点击“应用”后生效）$",
                m => "Profile loaded: " + G(m, 1) + " (pages refreshed from config; click Apply to activate)"),
            Rule("^确定删除配置文件「([\\s\\S]+?)」吗？\\n删除后无法恢复。$",
                m => "Delete profile \"" + G(m, 1) + "\"?\nThis cannot be undone."),
            Rule("^已删除配置文件：([\\s\\S]+)$", m => "Profile deleted: " + G(m, 1)),

            // 动态状态栏与操作反馈
            Rule("^plane(\\d+) 读取失败$", m => "plane" + G(m, 1) + " read failed"),
            Rule("^plane(\\d+) 逐核同步失败 (\\d+) 核$", m => "plane" + G(m, 1) + " per-core sync failed on " + G(m, 2) + " cores"),
            Rule("^plane(\\d+) 写入失败（回读 ([\\s\\S]+)mV，目标 ([\\s\\S]+)mV，([\\s\\S]+)）$",
                m => "plane" + G(m, 1) + " write failed (readback " + G(m, 2) + " mV, target " + G(m, 3) + " mV, " + Tr(G(m, 4)) + ")"),
            Rule("^plane(\\d+) 写入失败$", m => "plane" + G(m, 1) + " write failed"),
            Rule("^有 (\\d+) 个电压域失败：([\\s\\S]*)$", m => G(m, 1) + " voltage domains failed: " + Tr(G(m, 2))),
            Rule("^P 倍频写入失败: ([\\s\\S]+)$", m => "P-core ratio write failed: " + Tr(G(m, 1))),
            Rule("^E 倍频写入失败: ([\\s\\S]+)$", m => "E-core ratio write failed: " + Tr(G(m, 1))),
            Rule("^Ring 写入失败: ([\\s\\S]+)$", m => "Ring write failed: " + Tr(G(m, 1))),
            Rule("^HWP 定频 P=([\\s\\S]+?) E=([\\s\\S]+)$", m => "HWP fixed frequency P=" + G(m, 1) + " E=" + G(m, 2)),
            Rule("^MMIO 失败: ([\\s\\S]+)$", m => "MMIO failed: " + Tr(G(m, 1))),
            Rule("^已读取物理内存 0x([0-9A-Fa-f]+)，(\\d+) 字节$", m => "Read physical memory 0x" + G(m, 1) + ", " + G(m, 2) + " bytes"),
            Rule("^已向物理地址 0x([0-9A-Fa-f]+) 写入 0x([0-9A-Fa-f]+)$", m => "Wrote 0x" + G(m, 2) + " to physical address 0x" + G(m, 1)),
            Rule("^（来源：([\\s\\S]+)）$", m => "(source: " + G(m, 1) + ")"),
            Rule("^（最近 ([\\s\\S]+)）$", m => "(last " + G(m, 1) + ")"),
            Rule("^([\\s\\S]+?) 当前：([\\s\\S]+?)\\n([\\s\\S]+?) 历史（触发过）：([\\s\\S]+)$",
                m => G(m, 1) + " current: " + G(m, 2) + "\n" + G(m, 3) + " history (triggered): " + G(m, 4)),
            Rule("^P 核 #(\\d+)$", m => "P-core #" + G(m, 1)),
            Rule("^E 核 #(\\d+)$", m => "E-core #" + G(m, 1)),
            Rule("^(\\d+) 活跃核$", m => G(m, 1) + " active cores"),
            Rule("^AVX 应用([\\s\\S]+)$", m => "AVX apply " + G(m, 1)),
            Rule("^TVB 开关应用([\\s\\S]+)$", m => "TVB switch apply " + G(m, 1)),
            Rule("^VccIN 应用成功([\\s\\S]*)$", m => "VccIN applied" + Tr(G(m, 1))),
            Rule("^VccIN 应用失败：([\\s\\S]+)$", m => "VccIN apply failed: " + Tr(G(m, 1))),
            Rule("^TVB 温度表应用成功([\\s\\S]*)$", m => "TVB temperature table applied" + Tr(G(m, 1))),
            Rule("^第 (\\d+) 项：([\\s\\S]+)$", m => "Item " + G(m, 1) + ": " + Tr(G(m, 2))),
            Rule("^降压 (-?\\d+)mV 已生效$", m => "Undervolt " + G(m, 1) + " mV applied"),
            Rule("^分核降压失败：([\\s\\S]+)$", m => "Per-core undervolt failed: " + Tr(G(m, 1))),
            Rule("^Override (-?\\d+)mV 已生效$", m => "Override " + G(m, 1) + " mV applied"),
            Rule("^正在应用并保存所有 ([PE]) 核（(\\d+) 核）…$", m => "Applying and saving all " + G(m, 1) + "-cores (" + G(m, 2) + " cores)…"),
            Rule("^已应用并保存所有 ([PE]) 核（(\\d+) 核）$", m => "Applied and saved all " + G(m, 1) + "-cores (" + G(m, 2) + " cores)"),
            Rule("^正在应用 ([PE])-Core (\\d+)…$", m => "Applying " + G(m, 1) + "-Core " + G(m, 2) + "…"),
            Rule("^([PE])-Core (\\d+) 应用失败：([\\s\\S]+)$", m => G(m, 1) + "-Core " + G(m, 2) + " apply failed: " + Tr(G(m, 3))),
            Rule("^([PE])(\\d+) 降压失败：([\\s\\S]+)$", m => G(m, 1) + G(m, 2) + " undervolt failed: " + Tr(G(m, 3))),
            Rule("^([PE])(\\d+) (Override|Voltage Mode) 写入失败$", m => G(m, 1) + G(m, 2) + " " + G(m, 3) + " write failed"),
            Rule("^槽位 (\\d+)：未读到 SPD$", m => "Slot " + G(m, 1) + ": SPD not read"),
            Rule("^XMP 必须正好 64 字节（当前 (\\d+)）$", m => "XMP must be exactly 64 bytes (currently " + G(m, 1) + ")"),
            Rule("^正在写入 XMP（slot=(\\d+), profile=(\\d+)）…$", m => "Writing XMP (slot=" + G(m, 1) + ", profile=" + G(m, 2) + ")…"),
            Rule("^速度 (\\d+) MT/秒$", m => "Speed " + G(m, 1) + " MT/s"),
            Rule("^(\\d+) 根$", m => G(m, 1) + " sticks"),
            Rule("^(\\d+) 个 GPU$", m => G(m, 1) + " GPUs"),
            Rule("^\\n原始值: 0x([0-9A-Fa-f]+)$", m => "\nRaw value: 0x" + G(m, 1)),
            Rule("^HWP：启用=([\\s\\S]+?)，EPP=([\\s\\S]+?)，Min=([\\s\\S]+?)，Max=([\\s\\S]+)$",
                m => "HWP: Enabled=" + G(m, 1) + ", EPP=" + G(m, 2) + ", Min=" + G(m, 3) + ", Max=" + G(m, 4)),
            Rule("^PL4 状态: 已锁定（bit31，当前 ([\\s\\S]+?) W）$", m => "PL4 status: Locked (bit31, currently " + G(m, 1) + " W)"),
            Rule("^PL4 状态: 未锁定（当前 ([\\s\\S]+?) W）$", m => "PL4 status: Unlocked (currently " + G(m, 1) + " W)"),
            Rule("^IccMax 已应用：成功 (\\d+) 个域([\\s\\S]*)$", m => "IccMax applied: " + G(m, 1) + " domains succeeded" + Tr(G(m, 2))),
            Rule("^倍频需在 8-([\\s\\S]+?) 之间，(\\d+) 核档已自动调整为 (\\d+)x$",
                m => "Ratio must be between 8-" + G(m, 1) + "; step " + G(m, 2) + " auto-adjusted to " + G(m, 3) + "x"),
            Rule("^(\\d+) 核档不能高于 (\\d+) 核档，已自动调整为 (\\d+)x$",
                m => "Step " + G(m, 1) + " cannot exceed step " + G(m, 2) + "; auto-adjusted to " + G(m, 3) + "x"),
            Rule("^已把全部 (\\d+) 个 P 核档位设为 (\\d+)x，点“应用倍频”写入$",
                m => "All " + G(m, 1) + " P-core steps set to " + G(m, 2) + "x; click Apply Ratio to write"),
            Rule("^P核(\\d+) X$", m => "P-core " + G(m, 1) + "X"),
            Rule("^E核(\\d+) X$", m => "E-core " + G(m, 1) + "X"),
            Rule("^TjMax: ([\\s\\S]+?) °C（可修改）$", m => "TjMax: " + G(m, 1) + " °C (editable)"),
            Rule("^已应用 EPB=(\\d+)$", m => "Applied EPB=" + G(m, 1)),
            Rule("^正在跟随系统：Windows 首选界面语言为([\\s\\S]+?)，Co-Volt 使用([\\s\\S]+?)界面([\\s\\S]*)$",
                m => "Following system: Windows prefers " + G(m, 1) + "; Co-Volt is using " + G(m, 2) + " interface" + Tr(G(m, 3))),
            Rule("^已固定为([\\s\\S]+?)界面（不随 Windows 语言切换）。$", m => "Fixed to " + G(m, 1) + " interface (does not follow Windows language)."),
            Rule("^导入配置文件失败：([\\s\\S]+)$", m => "Failed to import profile: " + Tr(G(m, 1))),
            Rule("^已保存配置文件：([\\s\\S]+)$", m => "Profile saved: " + G(m, 1)),
            Rule("^已保存全部设置到 ([\\s\\S]+)$", m => "All settings saved to " + G(m, 1)),
            Rule("^设置自启失败：([\\s\\S]+)$", m => "Failed to configure autostart: " + Tr(G(m, 1))),
            Rule("^已关闭开机自启$", m => "Autostart disabled"),

            // V/F 页
            Rule("^已读取 (\\d+) 个 V/F 点$", m => "Read " + G(m, 1) + " V/F points"),
            Rule("^回读 (-?\\d+) mV$", m => "Readback " + G(m, 1) + " mV"),
            Rule("^V/F 写入完成：成功 (\\d+)，失败 (\\d+)(.*)$",
                m => "V/F write complete: " + G(m, 1) + " succeeded, " + G(m, 2) + " failed" + Tr(G(m, 3))),

            // OC Mailbox 页
            Rule("^CPU (\\d+)（P 核）$", m => "CPU " + G(m, 1) + " (P-core)"),
            Rule("^CPU (\\d+)（E 核）$", m => "CPU " + G(m, 1) + " (E-core)"),
            Rule("^能力字：0x([0-9A-Fa-f]+)（平台支持 OC Mailbox）$", m => "Capability word: 0x" + G(m, 1) + " (platform supports OC Mailbox)"),
            Rule("^能力探测失败：cc=(\\d+)$", m => "Capability probe failed: cc=" + G(m, 1)),
            Rule("^不可用 \\(cc=(\\d+)\\)$", m => "Unavailable (cc=" + G(m, 1) + ")"),
            Rule("^CPU (\\d+) 出厂融合倍频：(-?\\d+)x$", m => "CPU " + G(m, 1) + " fused factory ratio: " + G(m, 2) + "x"),
            Rule("^CPU (\\d+) 读取出厂倍频失败$", m => "CPU " + G(m, 1) + " failed to read factory ratio"),
            Rule("^CPU (\\d+) ([EP]) 核倍频已写入 (-?\\d+)x$", m => "CPU " + G(m, 1) + " " + G(m, 2) + "-core ratio written: " + G(m, 3) + "x"),
            Rule("^写入失败：([\\s\\S]+)$", m => "Write failed: " + Tr(G(m, 1))),
            Rule("^0x([0-9A-Fa-f]+) 返回：OutData=0x([0-9A-Fa-f]+)，Status=(\\d+)$", m => "0x" + G(m, 1) + " returned: OutData=0x" + G(m, 2) + ", Status=" + G(m, 3)),
            Rule("^命令 0x([0-9A-Fa-f]+) 执行失败$", m => "Command 0x" + G(m, 1) + " failed"),

            // LimitReasons 额外
            Rule("^保留位 (\\d+)$", m => "Reserved bit " + G(m, 1)),
            Rule("^位(\\d+)$", m => "Bit " + G(m, 1)),
            Rule("^核显限制原因不可用（无核显或当前平台没有对应寄存器）$", m => "GPU limit reasons unavailable (no integrated GPU or no matching registers on this platform)"),
            Rule("^IccMax 已读取：(\\d+)/(\\d+) 个域可用$", m => "IccMax read: " + G(m, 1) + "/" + G(m, 2) + " domains available"),
            Rule("^能力位 p1=1:支持 / p1=2:支持 / p1=3:支持$", m => "Capability bits p1=1: supported / p1=2: supported / p1=3: supported"),
            Rule("^性能核 (\\d+)$", m => "P-core " + G(m, 1)),
            Rule("^能效核 (\\d+)$", m => "E-core " + G(m, 1)),
            Rule("^专业版$", m => "Pro"),
            Rule("([\\s\\S]*)专业版([\\s\\S]*)$", m => G(m, 1) + "Pro" + G(m, 2)),
        };
        return list.ToArray();
    }
}