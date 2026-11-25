using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace DeskDashboard.Core.UI;

/// <summary>
/// A single horizontal row that never wraps: children that don't fit are dropped from the right end, whole
/// (plan/design/02-components.md § Weather tile, meta row).
/// </summary>
public sealed class OverflowRow : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<OverflowRow, double>(nameof(Spacing));

    static OverflowRow() => AffectsMeasure<OverflowRow>(SpacingProperty);

    public OverflowRow() => ClipToBounds = true;

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        var first = true;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (!child.IsVisible) continue;
            var next = width + (first ? 0 : Spacing) + child.DesiredSize.Width;
            if (next > availableSize.Width) break;
            width = next;
            height = Math.Max(height, child.DesiredSize.Height);
            first = false;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        var fits = true;
        foreach (var child in Children)
        {
            if (!child.IsVisible) { child.Arrange(default); continue; }
            var w = child.DesiredSize.Width;
            fits = fits && x + w <= finalSize.Width + 0.5;
            if (!fits)
            {
                // Dropped: parked outside the row, which clips, so nothing draws.
                child.Arrange(new Rect(finalSize.Width + 1, 0, w, child.DesiredSize.Height));
                continue;
            }
            var y = child.VerticalAlignment == VerticalAlignment.Center ? (finalSize.Height - child.DesiredSize.Height) / 2 : 0;
            child.Arrange(new Rect(x, y, w, child.DesiredSize.Height));
            x += w + Spacing;
        }
        return finalSize;
    }
}
