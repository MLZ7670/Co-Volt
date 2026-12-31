using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace CoVolt.WinUI.Services;

/// <summary>
/// 跟随应用内深浅色主题的 Mica 背景（MicaBackdrop 自身只按系统深浅色绘制，切换应用内主题时不会变色）。
/// 通过 SystemBackdropConfiguration.Theme 显式指定 Dark / Light，主题切换时立即更新 Mica 底色。
/// </summary>
public sealed class ThemeMicaBackdrop : SystemBackdrop
{
    private MicaController? _controller;
    private SystemBackdropConfiguration? _config;
    private ElementTheme _theme = ElementTheme.Default;

    public ElementTheme Theme
    {
        get => _theme;
        set
        {
            if (_theme == value) return;
            _theme = value;
            ApplyTheme();
        }
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        try
        {
            _config = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
            ApplyTheme();
            _controller = new MicaController { Kind = MicaKind.BaseAlt };
            _controller.AddSystemBackdropTarget(target);
            _controller.SetSystemBackdropConfiguration(_config);
        }
        catch
        {
            _controller?.Dispose();
            _controller = null;
            _config = null;
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        try { _controller?.Dispose(); } catch { }
        _controller = null;
        _config = null;
        base.OnTargetDisconnected(target);
    }

    // 基类默认实现会抛出 ArgumentException，这里只同步主题，不调用 base
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        if (_config is null) return;
        try
        {
            _config.Theme = _theme switch
            {
                ElementTheme.Dark => SystemBackdropTheme.Dark,
                ElementTheme.Light => SystemBackdropTheme.Light,
                _ => SystemBackdropTheme.Default,
            };
        }
        catch { }
    }
}