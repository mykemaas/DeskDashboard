using Avalonia;
using Avalonia.Controls;

namespace DeskDashboard.Core.UI;

/// <summary>
/// One row whose children share the width equally and take the full height (plan/design/02-components.md § Context
/// panel: "tiles share the width equally, 12 px gaps"). <see cref="MaxChildWidth"/> caps a lone tile's width.
/// </summary>
public sealed class EqualRow : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<EqualRow, double>(nameof(Spacing));

    public static readonly StyledProperty<double> MaxChildWidthProperty =
        AvaloniaProperty.Register<EqualRow, double>(nameof(MaxChildWidth), 320);

    static EqualRow() => AffectsMeasure<EqualRow>(SpacingProperty, MaxChildWidthProperty);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double MaxChildWidth
    {
        get => GetValue(MaxChildWidthProperty);
        set => SetValue(MaxChildWidthProperty, value);
    }

    private double ChildWidth(double width)
    {
        var n = Children.Count;
        if (n == 0 || double.IsInfinity(width)) return MaxChildWidth;
        return Math.Max(0, Math.Min(MaxChildWidth, (width - Spacing * (n - 1)) / n));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = ChildWidth(availableSize.Width);
        var h = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        double maxH = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(w, double.IsInfinity(availableSize.Height) ? double.PositiveInfinity : availableSize.Height));
            maxH = Math.Max(maxH, child.DesiredSize.Height);
        }
        var total = Children.Count == 0 ? 0 : w * Children.Count + Spacing * (Children.Count - 1);
        return new Size(double.IsInfinity(availableSize.Width) ? total : availableSize.Width, Math.Max(h, maxH));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var w = ChildWidth(finalSize.Width);
        double x = 0;
        foreach (var child in Children)
        {
            child.Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w + Spacing;
        }
        return finalSize;
    }
}
