using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskDashboard.Widgets.Weather;

/// <summary>
/// The next 24 hours (mockup overlays.js hourly()): a temperature line with a faint fill, labelled every 3 hours,
/// rain-chance bars along the bottom (labelled from 30 %), hour labels, and a dashed "now" marker at the left.
/// </summary>
public sealed class HourlyChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<HourPoint>?> PointsProperty =
        AvaloniaProperty.Register<HourlyChart, IReadOnlyList<HourPoint>?>(nameof(Points));

    static HourlyChart() => AffectsRender<HourlyChart>(PointsProperty);

    public IReadOnlyList<HourPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var r) && r is IBrush b ? b : fallback;

    public override void Render(DrawingContext ctx)
    {
        var pts = Points;
        if (pts is not { Count: > 1 }) return;

        var w = Bounds.Width;
        var h = Bounds.Height;
        var line = Brush("WorkBrush", Brushes.SteelBlue);
        var rain = Brush("RainBrush", Brushes.LightBlue);
        var text = Brush("TextBrush", Brushes.White);
        var text2 = Brush("Text2Brush", Brushes.Gray);
        var text3 = Brush("Text3Brush", Brushes.DimGray);
        var surface = Brush("SurfaceBrush", Brushes.Black);
        var typeface = new Typeface(FontFamily.Default);
        if (this.TryFindResource("UiFont", out var f) && f is FontFamily ff) typeface = new Typeface(ff);

        // Vertical bands, as in the mockup (h = 236): labels/line 26–150, bars 170–206, hour labels at the bottom.
        double top = h * 0.11 + 6, baseY = h * 0.64, barTop = h * 0.72, barBot = h * 0.87;
        double x0 = 12, dx = (w - 2 * x0) / (pts.Count - 1);
        var lo = pts.Min(p => p.Temperature) - 2;
        var hi = pts.Max(p => p.Temperature) + 2;
        double Y(double t) => baseY - (t - lo) / Math.Max(hi - lo, 1) * (baseY - top);
        double X(int i) => x0 + i * dx;

        // Rain bars
        for (var i = 0; i < pts.Count; i++)
        {
            var bh = Math.Max((barBot - barTop) * pts[i].RainChance / 100.0, 2);
            var bar = new Rect(X(i) - Math.Min(8, dx * 0.35), barBot - bh, Math.Min(16, dx * 0.7), bh);
            using (ctx.PushOpacity(pts[i].RainChance > 0 ? 0.9 : 0.25))
                ctx.DrawRectangle(rain, null, bar, 3, 3);
        }

        // Temperature fill and line
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(new Point(X(0), Y(pts[0].Temperature)), false);
            for (var i = 1; i < pts.Count; i++) g.LineTo(new Point(X(i), Y(pts[i].Temperature)));
            g.EndFigure(false);
        }
        var fill = new StreamGeometry();
        using (var g = fill.Open())
        {
            g.BeginFigure(new Point(X(0), baseY), true);
            for (var i = 0; i < pts.Count; i++) g.LineTo(new Point(X(i), Y(pts[i].Temperature)));
            g.LineTo(new Point(X(pts.Count - 1), baseY));
            g.EndFigure(true);
        }
        using (ctx.PushOpacity(0.10)) ctx.DrawGeometry(line, null, fill);
        ctx.DrawGeometry(null, new Pen(line, 3, lineJoin: PenLineJoin.Round), path);

        // "now" marker
        ctx.DrawLine(new Pen(text3, 1, new DashStyle([3, 4], 0)), new Point(x0, top - 10), new Point(x0, barBot));
        DrawText(ctx, "now", typeface, 12, text3, new Point(x0 + 6, top - 26), center: false);

        // Labels every 3 hours, starting one hour in (as in the mockup)
        for (var i = 1; i < pts.Count; i += 3)
        {
            var p = pts[i];
            var cx = X(i);
            var cy = Y(p.Temperature);
            DrawText(ctx, $"{Math.Round(p.Temperature, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)}°", typeface, 14, text, new Point(cx, cy - 28), center: true, bold: true);
            ctx.DrawEllipse(surface, new Pen(line, 2), new Point(cx, cy), 4, 4);
            DrawText(ctx, p.Label, typeface, 14, text2, new Point(cx, h - 20), center: true);
            if (p.RainChance >= 30)
                DrawText(ctx, $"{p.RainChance}%", typeface, 12, rain, new Point(cx, barTop - 20), center: true);
        }
    }

    private void DrawText(DrawingContext ctx, string s, Typeface face, double size, IBrush brush, Point at, bool center, bool bold = false)
    {
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? new Typeface(face.FontFamily, weight: FontWeight.SemiBold) : face, size, brush);
        ctx.DrawText(ft, center ? new Point(at.X - ft.Width / 2, at.Y) : at);
    }
}

/// <summary>A day's high–low range on the week's scale: a 6 px track with a gradient segment (mockup .wd-week .bar).</summary>
public sealed class RangeBar : Control
{
    public static readonly StyledProperty<double> TopFractionProperty =
        AvaloniaProperty.Register<RangeBar, double>(nameof(TopFraction));

    public static readonly StyledProperty<double> BottomFractionProperty =
        AvaloniaProperty.Register<RangeBar, double>(nameof(BottomFraction), 1);

    static RangeBar() => AffectsRender<RangeBar>(TopFractionProperty, BottomFractionProperty);

    public double TopFraction { get => GetValue(TopFractionProperty); set => SetValue(TopFractionProperty, value); }
    public double BottomFraction { get => GetValue(BottomFractionProperty); set => SetValue(BottomFractionProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(6, double.IsInfinity(availableSize.Height) ? 60 : availableSize.Height);

    public override void Render(DrawingContext ctx)
    {
        var h = Bounds.Height;
        var x = (Bounds.Width - 6) / 2;
        IBrush Res(string k, IBrush fb) => this.TryFindResource(k, ActualThemeVariant, out var r) && r is IBrush b ? b : fb;
        ctx.DrawRectangle(Res("Surface3Brush", Brushes.DimGray), null, new Rect(x, 0, 6, h), 3, 3);

        var y1 = Math.Clamp(TopFraction, 0, 1) * h;
        var y2 = Math.Max(Math.Clamp(BottomFraction, 0, 1) * h, y1 + 6);
        var work = Res("WorkBrush", Brushes.SteelBlue) is ISolidColorBrush w ? w.Color : Colors.SteelBlue;
        var home = Res("HomeBrush", Brushes.Orange) is ISolidColorBrush hm ? hm.Color : Colors.Orange;
        var gradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(work, 0), new GradientStop(home, 1) },
        };
        ctx.DrawRectangle(gradient, null, new Rect(x, y1, 6, y2 - y1), 3, 3);
    }
}
