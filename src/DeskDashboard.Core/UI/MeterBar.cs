using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskDashboard.Core.UI;

/// <summary>A rounded track with a fill from 0 to <see cref="Value"/> % (plan/design/02-components.md § Meter).</summary>
public sealed class MeterBar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<MeterBar, double>(nameof(Value));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(Track));

    static MeterBar() => AffectsRender<MeterBar>(ValueProperty, FillProperty, TrackProperty);

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        var r = b.Height / 2;
        context.DrawRectangle(Track, null, new Rect(0, 0, b.Width, b.Height), r, r);
        var w = b.Width * Math.Clamp(Value, 0, 100) / 100;
        if (w > 0) context.DrawRectangle(Fill, null, new Rect(0, 0, Math.Max(w, b.Height), b.Height), r, r);
    }
}
