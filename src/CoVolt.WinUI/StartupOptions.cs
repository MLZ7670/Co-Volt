using CoVolt.Core.Config;

namespace CoVolt.WinUI;

/// <summary>启动参数与一次性提示状态（由 App 解析后传给 MainWindow）。</summary>
public sealed class StartupOptions
{
    public bool ApplyOnStart;
    public bool StartMin;
    public bool NoRisk;
    public bool SelfTest;
    public bool ProbeTvb;
    public bool TraySmoke;
    public bool RiskNeeded;
    public bool FirstRunRisk;
    public bool FirstRunGuide;
    public string Command = "";
    public string Profile = "";
    public string RenderDir = "";
    public string CompatDir = "";
    public bool DialogAnim;
    public string Forward = "";
    public int PageIndex;
    public double RenderW = 1220;
    public double RenderH = 800;
    public IniFile BootCfg = null!;
}