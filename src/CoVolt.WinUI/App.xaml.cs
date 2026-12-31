using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CoVolt.App.Services;
using CoVolt.Core;
using CoVolt.Core.Config;
using CoVolt.Core.Interop;
using CoVolt.WinUI.Services;
using CoVolt.WinUI.Views;
using Microsoft.UI.Xaml;

namespace CoVolt.WinUI;

public partial class App : Application
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static AppState? State { get; private set; }
    public static MainWindow? MainWin { get; private set; }

    private SingleInstance? _instance;
    private bool _cleanedUp;
    private bool _selfTestMode;
    internal static bool IsSelfTest => Current is App a && a._selfTestMode;
    private readonly ConcurrentQueue<string> _earlyCommands = new();

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Write("UnhandledException: " + e.Exception);
            e.Handled = true;
            // 对应 WPF 版 Win11Dialog 错误弹窗；离屏自检时不弹窗
            try
            {
                if (!_selfTestMode && MainWin is not null)
                {
                    string detail = e.Exception?.Message ?? Loc.Tr("未知异常");
                    MainWin.DispatcherQueue.TryEnqueue(() =>
                        _ = Dialogs.InfoAsync(MainWin, Loc.Tr("Co-Volt 发生错误"),
                            detail + Loc.Tr("\n\n异常详情已记录到 logs\\Co-Volt-startup.log。"), Loc.Tr("确定"), Dialogs.Win11DialogKind.Error));
                }
            }
            catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write("DomainUnhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Write("TaskException: " + e.Exception.GetBaseException().Message); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        AppLog.Init(AppContext.BaseDirectory);
        AppLog.Write("winui start " + string.Join(" ", argv));
        AppLog.Write("startup t0: OnLaunched begin");
        try { SetCurrentProcessExplicitAppUserModelID(SingleInstance.AppId); } catch { }

        StartupOptions o = ParseArgs(argv);
        _selfTestMode = o.SelfTest;
        var bootCfg = new IniFile(AppConfig.DefaultConfigPath());
        o.BootCfg = bootCfg;

        // 界面语言：在创建任何窗口前初始化，保证首屏即为配置/系统对应语言
        Loc.Initialize(bootCfg);

        // 主题：必须在任何窗口创建前应用，保证首屏就是正确亮/暗外观
        string pvTheme = ArgValue(argv, "--preview-theme=");
        string pvAccent = ArgValue(argv, "--preview-accent=");
        string pvFollow = ArgValue(argv, "--preview-accent-follow=");
        bool? follow = pvFollow is "1" or "true" or "on" ? true : pvFollow is "0" or "false" or "off" ? false : null;
        if (pvTheme.Length > 0 || pvAccent.Length > 0 || follow.HasValue) ThemeService.SetPreviewOverride(pvTheme, pvAccent, follow);
        ThemeService.Initialize(bootCfg);

        // 单实例（自检模式不抢占互斥量、不监听转发管道，允许在用户已打开应用时离屏自检）
        _instance = new SingleInstance();
        string forward = o.Command.Length > 0 ? o.Command : ((o.ApplyOnStart || o.StartMin) ? "ping" : "show");
        // COVOLT_NO_SINGLE_INSTANCE=1 仅供实机并行验证，普通启动行为不变
        bool standalone = Environment.GetEnvironmentVariable("COVOLT_NO_SINGLE_INSTANCE") == "1";
        if (!o.SelfTest && !standalone && !_instance.Acquire())
        {
            bool sent = false;
            for (int attempt = 0; attempt < 10 && !sent; attempt++)
            {
                sent = _instance.Send(forward, 300);
                if (!sent) Thread.Sleep(250);
            }
            AppLog.Write($"already running, sent={sent} forward={forward}");
            if (!sent && forward == "show")
            {
                MessageBoxW(IntPtr.Zero,
                    Loc.Tr("检测到 Co-Volt 已在运行，但暂时无法把窗口唤到前台。\n\n请稍等几秒后再试；若仍无窗口，请先右键任务栏右下角的 ^ 折叠区里找到 Co-Volt 图标，或结束 Co-Volt 进程后重新启动。"),
                    "Co-Volt", 0x30);
            }
            Exit();
            return;
        }
        if (!o.SelfTest)
        {
            _instance.CommandReceived += cmd =>
            {
                AppLog.Write("early command: " + cmd);
                _earlyCommands.Enqueue(cmd);
            };
            _instance.Listen();
        }

        bool interactive = !(o.ApplyOnStart || o.StartMin) && !o.SelfTest;
        bool firstRun = !bootCfg.GetBool("UI", "risk_ack", false);
        o.FirstRunRisk = firstRun;
        o.RiskNeeded = interactive && !o.NoRisk && (firstRun || bootCfg.GetBool("UI", "risk_tip", true));
        o.FirstRunGuide = interactive && !o.NoRisk && !bootCfg.GetBool("UI", "readme_ack", false);

        State = new AppState(o.Profile.Length > 0 ? o.Profile : null);
        AppLog.Write("startup: AppState created");
        var win = new MainWindow(State, o.PageIndex, o.Command);
        AppLog.Write("startup: MainWindow constructed");
        MainWin = win;
        _instance.CommandReceived += cmd => win.DispatcherQueue.TryEnqueue(() => win.HandleInstanceCommand(cmd));
        while (_earlyCommands.TryDequeue(out string? early))
            win.DispatcherQueue.TryEnqueue(() => win.HandleInstanceCommand(early));

        _ = win.RunStartupAsync(o);

        _ = Task.Delay(2600).ContinueWith(_ =>
        {
            bool ok = false;
            try { ok = JumpList.SetDefaultTasks(); } catch { }
            AppLog.Write($"jump list: {ok}");
        });
    }

    /// <summary>仅释放单实例锁/管道（重启应用时先释放，让新实例可以正常启动）。</summary>
    public void ReleaseInstance()
    {
        try { _instance?.Dispose(); } catch { }
        _instance = null;
    }

    /// <summary>退出前统一清理（对应 WPF App.OnExit）：保存配置、停轮询、释放后端与单实例。</summary>
    public void CleanupOnExit()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        try { State?.Config.Save(); } catch { }
        try { State?.StopPolling(); } catch { }
        try { State?.Backend?.Dispose(); } catch { }
        try { _instance?.Dispose(); } catch { }
        _instance = null;
    }

    private static StartupOptions ParseArgs(string[] argv)
    {
        var o = new StartupOptions();
        o.ApplyOnStart = argv.Contains("--apply") || argv.Contains("--apply-unload");
        o.StartMin = argv.Contains("--minimized");
        o.NoRisk = argv.Contains("--no-risk");
        o.SelfTest = argv.Contains("--selftest");
        o.ProbeTvb = argv.Contains("--probe-tvb");
        o.TraySmoke = argv.Contains("--tray-smoke");
        if (argv.Contains("--apply-unload")) o.Command = "apply-unload";
        o.RenderDir = ArgValue(argv, "--render=");
        o.CompatDir = ArgValue(argv, "--compat=");
        o.DialogAnim = argv.Contains("--dialog-anim");
        string sizeArg = ArgValue(argv, "--render-size=");
        if (!string.IsNullOrWhiteSpace(sizeArg))
        {
            string[] parts = sizeArg.ToLowerInvariant().Split('x');
            if (parts.Length == 2 && double.TryParse(parts[0], out double rw) && double.TryParse(parts[1], out double rh))
            {
                o.RenderW = Math.Clamp(rw, 360, 4000);
                o.RenderH = Math.Clamp(rh, 480, 3000);
            }
        }
        string tab = ArgValue(argv, "--tab=");
        if (int.TryParse(tab, out int idx)) o.PageIndex = Math.Clamp(idx, 0, 9);
        for (int i = 0; i < argv.Length; i++)
        {
            if (argv[i] == "--profile" && i + 1 < argv.Length) o.Profile = argv[i + 1];
            else if (argv[i].StartsWith("--profile=", StringComparison.OrdinalIgnoreCase)) o.Profile = argv[i]["--profile=".Length..];
        }
        return o;
    }

    private static string ArgValue(string[] args, string prefix) =>
        args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Substring(prefix.Length) ?? "";
}