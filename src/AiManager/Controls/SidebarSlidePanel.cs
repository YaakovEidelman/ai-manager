using Avalonia;
using Avalonia.Controls;

namespace AiManager.Controls;

public sealed class SidebarSlidePanel : Decorator
{
    public static readonly StyledProperty<double> PanelWidthProperty =
        AvaloniaProperty.Register<SidebarSlidePanel, double>(nameof(PanelWidth), 252.0);

    public static readonly StyledProperty<double> RevealProgressProperty =
        AvaloniaProperty.Register<SidebarSlidePanel, double>(nameof(RevealProgress), 1.0);

    public static readonly StyledProperty<bool> SlideFromRightProperty =
        AvaloniaProperty.Register<SidebarSlidePanel, bool>(nameof(SlideFromRight), false);

    static SidebarSlidePanel()
    {
        AffectsMeasure<SidebarSlidePanel>(PanelWidthProperty, RevealProgressProperty);
        AffectsArrange<SidebarSlidePanel>(PanelWidthProperty, RevealProgressProperty, SlideFromRightProperty);
    }

    public SidebarSlidePanel()
    {
        ClipToBounds = true;
    }

    public double PanelWidth
    {
        get => GetValue(PanelWidthProperty);
        set => SetValue(PanelWidthProperty, value);
    }

    public double RevealProgress
    {
        get => GetValue(RevealProgressProperty);
        set => SetValue(RevealProgressProperty, value);
    }

    public bool SlideFromRight
    {
        get => GetValue(SlideFromRightProperty);
        set => SetValue(SlideFromRightProperty, value);
    }

    public static double EaseOutCubic(double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        var inv = 1.0 - clamped;
        return 1.0 - (inv * inv * inv);
    }

    public static double ComputeSlideOpacity(double progress)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        return clamped <= 0.001 ? 0.0 : 0.25 + (0.75 * clamped);
    }

    public static double ComputeWorkspaceLeftMargin(double progress)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        return 10.0 - (6.0 * clamped);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var fullWidth = double.IsNaN(PanelWidth) || double.IsInfinity(PanelWidth) || PanelWidth < 0.0
            ? 0.0
            : PanelWidth;
        var progress = Math.Clamp(RevealProgress, 0.0, 1.0);
        var visibleWidth = fullWidth * progress;

        if (Child is null)
        {
            return new Size(visibleWidth, 0.0);
        }

        Child.Measure(new Size(fullWidth, availableSize.Height));
        return new Size(visibleWidth, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var fullWidth = double.IsNaN(PanelWidth) || double.IsInfinity(PanelWidth) || PanelWidth < 0.0
            ? 0.0
            : PanelWidth;
        var progress = Math.Clamp(RevealProgress, 0.0, 1.0);
        var visibleWidth = fullWidth * progress;

        var childX = SlideFromRight ? 0.0 : visibleWidth - fullWidth;
        Child?.Arrange(new Rect(childX, 0.0, fullWidth, finalSize.Height));
        return new Size(visibleWidth, finalSize.Height);
    }
}
