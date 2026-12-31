using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace CoVolt.WinUI.Controls;

/// <summary>WinUI 3 没有内置 WrapPanel，这里实现一个按行折行、行高自适应的轻量换行面板（动态布局用）。</summary>
public sealed class WrapPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 8;
    public double VerticalSpacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width);
        double lineW = 0, lineH = 0, totalH = 0, widest = 0;
        bool any = false;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var d = child.DesiredSize;
            if (any && lineW > 0 && lineW + HorizontalSpacing + d.Width > maxWidth)
            {
                widest = Math.Max(widest, lineW);
                totalH += lineH + VerticalSpacing;
                lineW = d.Width;
                lineH = d.Height;
            }
            else
            {
                lineW = any && lineW > 0 ? lineW + HorizontalSpacing + d.Width : d.Width;
                lineH = Math.Max(lineH, d.Height);
            }
            any = true;
        }
        if (any)
        {
            widest = Math.Max(widest, lineW);
            totalH += lineH;
        }
        return new Size(double.IsInfinity(maxWidth) ? widest : Math.Min(widest, maxWidth), totalH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double maxWidth = Math.Max(0, finalSize.Width);
        double x = 0, y = 0, lineH = 0;
        bool started = false;
        foreach (UIElement child in Children)
        {
            var d = child.DesiredSize;
            if (started && x > 0 && x + HorizontalSpacing + d.Width > maxWidth)
            {
                x = 0;
                y += lineH + VerticalSpacing;
                lineH = 0;
            }
            else if (started && x > 0)
            {
                x += HorizontalSpacing;
            }
            child.Arrange(new Rect(x, y, d.Width, d.Height));
            x += d.Width;
            lineH = Math.Max(lineH, d.Height);
            started = true;
        }
        return finalSize;
    }
}