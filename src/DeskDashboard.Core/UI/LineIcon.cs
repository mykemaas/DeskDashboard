using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskDashboard.Core.UI;

/// <summary>
/// A line icon on the design system's 24 px grid: 2 px stroke, round caps and joins (Lucide-style).
/// Geometries live in Styles/Icons.axaml (<c>Icon*</c> keys). The stroke scales with the icon's size.
/// </summary>
public sealed class LineIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<LineIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<LineIcon, IBrush?>(nameof(Foreground), Brushes.White);

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<LineIcon, double>(nameof(StrokeThickness), 2.0);

    static LineIcon()
    {
        AffectsRender<LineIcon>(DataProperty, ForegroundProperty, StrokeThicknessProperty);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>Stroke width in grid units (24 per icon). The design system drops it to 1.25–1.75 above 48 px.</summary>
    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsNaN(Width) ? 24 : Width,
        double.IsNaN(Height) ? 24 : Height);

    public override void Render(DrawingContext context)
    {
        if (Data is null || Foreground is null)
            return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24.0;
        var pen = new Pen(Foreground, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(null, pen, Data);
    }
}
