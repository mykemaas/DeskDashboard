using System.Globalization;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Weather;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Weather;

/// <summary>One point of the 24 h chart.</summary>
public sealed record HourPoint(DateTimeOffset Time, string Label, double Temperature, int RainChance);

/// <summary>One column of the 7-day list. <see cref="BarTop"/>/<see cref="BarBottom"/> place the high–low range on the week's scale (0–1 from the top).</summary>
public sealed record WeekDay(string Day, string IconKey, string TintKey, string? Rain, string High, string Low, double BarTop, double BarBottom, bool IsToday);

/// <summary>
/// The weather detail overlay (plan/04-widgets.md § Weather, detail view; mockup DD.weatherDetail): now, the next
/// 24 hours (temperature line + rain-chance bars), and the 7-day list with each day's range on the week's scale.
/// A snapshot of the tile's data at the moment it was opened.
/// </summary>
public sealed class WeatherDetailViewModel : WidgetViewModel
{
    public WeatherDetailViewModel(WeatherSnapshot s, string locationName, DateTimeOffset? lastSuccess, TimeProvider time)
    {
        var c = s.Current;
        var culture = CultureInfo.InvariantCulture;
        Temperature = WeatherWidgetViewModel.Round(c.Temperature);
        Unit = s.TemperatureUnit;
        IconKey = WmoCodes.IconKey(c.Condition, c.IsDay);
        TintKey = WeatherWidgetViewModel.Tint(c.Condition);
        Title = $"{WmoCodes.Label(c.WeatherCode)} · {locationName}";
        FeelsAndHumidity = $"Feels {WeatherWidgetViewModel.Round(c.FeelsLike)}° · Humidity {c.Humidity}%";
        Wind = $"{WeatherWidgetViewModel.Round(c.WindSpeed)} {s.WindUnit} {WeatherWidgetViewModel.Compass(c.WindDirection)}";
        Sunrise = s.Today?.Sunrise?.ToString("h:mm tt", culture) ?? "–";
        Sunset = s.Today?.Sunset?.ToString("h:mm tt", culture) ?? "–";
        Updated = $"{WidgetHost.FormatAge(lastSuccess, time.GetUtcNow()) ?? "Not updated yet"} · Open-Meteo";

        // Next 24 hours, starting with the hour that contains "now" in the location's own time.
        var startHour = new DateTimeOffset(c.Time.Year, c.Time.Month, c.Time.Day, c.Time.Hour, 0, 0, c.Time.Offset);
        Hours = s.Hourly
            .Where(h => h.Time >= startHour)
            .Take(24)
            .Select(h => new HourPoint(h.Time, HourLabel(h.Time), h.Temperature, h.PrecipitationProbability ?? 0))
            .ToList();

        var days = s.Daily.Take(7).ToList();
        if (days.Count > 0)
        {
            var hi = days.Max(d => d.High);
            var lo = days.Min(d => d.Low);
            var span = Math.Max(hi - lo, 1);
            Week = days.Select((d, i) => new WeekDay(
                i == 0 ? "Today" : d.Date.ToString("ddd", culture),
                WmoCodes.IconKey(d.Condition, isDay: true),
                WeatherWidgetViewModel.Tint(d.Condition),
                d.PrecipitationProbability is >= 30 and var p ? $"{p}%" : null,
                $"{WeatherWidgetViewModel.Round(d.High)}°",
                $"{WeatherWidgetViewModel.Round(d.Low)}°",
                (hi - d.High) / span,
                (hi - d.Low) / span,
                i == 0)).ToList();
        }
        Status = WidgetStatus.Ok;
    }

    public string Temperature { get; }
    public string Unit { get; }
    public string IconKey { get; }
    public string TintKey { get; }
    public string Title { get; }
    public string FeelsAndHumidity { get; }
    public string Wind { get; }
    public string Sunrise { get; }
    public string Sunset { get; }
    public string Updated { get; }
    public IReadOnlyList<HourPoint> Hours { get; }
    public IReadOnlyList<WeekDay> Week { get; } = [];

    /// <summary>"11a", "2p", "12p", "12a": the mockup's compact hour labels.</summary>
    internal static string HourLabel(DateTimeOffset t)
    {
        var h = t.Hour % 12 == 0 ? 12 : t.Hour % 12;
        return $"{h}{(t.Hour < 12 ? "a" : "p")}";
    }
}
