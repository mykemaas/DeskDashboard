using System.Globalization;

namespace DeskDashboard.Core.Layout;

/// <summary>
/// A widget's column width in layout config: fixed pixels (<c>"400"</c>) or star sizing (<c>"*"</c>, <c>"2*"</c>).
/// Maps straight onto a Grid column.
/// </summary>
public readonly record struct WidgetWidth(double Value, bool IsStar)
{
    public static WidgetWidth Star => new(1, true);

    public static WidgetWidth Pixels(double px) => new(px, false);

    public static bool TryParse(string? text, out WidgetWidth width)
    {
        width = Star;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var s = text.Trim();
        if (s.EndsWith('*'))
        {
            var factor = s[..^1].Trim();
            if (factor.Length == 0)
                return true;
            if (double.TryParse(factor, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0)
            {
                width = new WidgetWidth(f, true);
                return true;
            }
            return false;
        }

        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            s = s[..^2].Trim();
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) && px > 0)
        {
            width = Pixels(px);
            return true;
        }
        return false;
    }

    public override string ToString() => IsStar
        ? (Value == 1 ? "*" : Value.ToString(CultureInfo.InvariantCulture) + "*")
        : Value.ToString(CultureInfo.InvariantCulture);
}
