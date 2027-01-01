using CoVolt.App.Services;
using CoVolt.Core.Interop;
using CoVolt.Core.Sampling;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace CoVolt.WinUI.Views;

/// <summary>页面基类（WinUI 3 Page）：由 Frame + EntranceNavigationTransitionInfo 承载，获得 Win11 原生页面刷新动效。</summary>
public abstract class PageBase : Page
{
    protected AppState State { get; }

    protected PageBase(AppState state)
    {
        State = state;
    }

    public virtual void OnFirstShow() { }
    public virtual void OnShow() { }
    public virtual void OnHide() { }
    public virtual void OnSample(Sample sample) { }
    public virtual void OnBackendChanged() { }
    public virtual void OnConfigReloaded() { }
    public virtual void OnMachineReady() { }

    private bool _attached;
    private bool _firstShown;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AttachPage();
    }

    /// <summary>
    /// 「应用」而不保存（save=false）专用：Apply*FromConfig 需要先把界面值写进共享的内存配置对象再读它写硬件，
    /// 结束后立即把配置快照还原，避免这些“未保存的应用值”被之后任意一次 Config.Save()
    /// （设置页开关、换主题/语言、重启、别处应用并保存）顺带落盘。
    /// save=true 时不做快照回滚，由调用方自行 Save() 落盘。
    /// </summary>
    protected void WithTransientConfig(bool save, Action body)
    {
        if (save) { body(); return; }
        string snapshot = State.Config.SnapshotText();
        try { body(); }
        finally { State.Config.RestoreSnapshotText(snapshot); }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        DetachPage();
    }

    /// <summary>首次显示前准备（与 WPF 版一致：OnFirstShow → OnConfigReloaded → OnBackendChanged，随后 OnShow）。</summary>
    public void PrepareFirstShow()
    {
        if (_firstShown) return;
        _firstShown = true;
        try { OnFirstShow(); }
        catch (Exception ex) { AppLog.Write($"page {GetType().Name} first-show error: {ex}"); }
    }

    /// <summary>由页面宿主（ContentControl）在内容就绪后调用；页面实例会被缓存复用。</summary>
    public void AttachPage()
    {
        if (_attached) return;
        _attached = true;
        try
        {
            PrepareFirstShow();
            OnShow();
        }
        catch (Exception ex) { AppLog.Write($"page {GetType().Name} show error: {ex}"); }
    }

    public void DetachPage()
    {
        if (!_attached) return;
        _attached = false;
        try { OnHide(); } catch { }
    }
}