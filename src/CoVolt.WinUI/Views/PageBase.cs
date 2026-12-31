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