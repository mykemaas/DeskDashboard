using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace DeskDashboard.Core.UI;

/// <summary>
/// Looks up an application resource by key, so a view model can name an icon or brush (<c>"IconWxSun"</c>,
/// <c>"SunBrush"</c>) without referencing Avalonia resources itself.
/// </summary>
public sealed class ResourceKeyConverter : IValueConverter
{
    public static readonly ResourceKeyConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string key || Application.Current is not { } app)
            return null;
        return app.TryGetResource(key, app.ActualThemeVariant, out var resource) ? resource : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
