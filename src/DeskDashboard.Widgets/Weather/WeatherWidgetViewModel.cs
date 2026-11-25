using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Core.Weather;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Weather;

public sealed class WeatherWidgetOptions
{
    /// <summary>The <c>Weather:Locations</c> id this tile shows.</summary>
    public string Location { get; set; } = "desk";
}

/// <summary>One day in the 3-day strip.</summary>
public sealed record WeatherDayChip(string Day, string IconKey, string TintKey, string? Rain, string High, string Low);

/// <summary>
/// The weather tile (plan/design/02-components.md § Weather tile). It only displays what <see cref="IWeatherService"/>
/// has; it never fetches. Status: Loading until the first data, Ok, Stale when the last success is older than
/// 2 × refresh, Error when there's no data at all (not set up, or every fetch failed with no cache).
/// </summary>
public sealed partial class WeatherWidgetViewModel : WidgetViewModel
{
    private readonly IWeatherService _weather;
    private readonly string _locationId;
    private readonly TimeProvider _time;
    private readonly ITimer _staleCheck;

    public WeatherWidgetViewModel(WeatherWidgetOptions options, IWeatherService weather, TimeProvider? time = null)
    {
        _weather = weather;
        _locationId = options.Location;
        _time = time ?? TimeProvider.System;
        LoadingCaption = "Loading weather…";
        _weather.Updated += OnUpdated;
        // Stale is a function of time, not just of updates: re-check every minute.
        _staleCheck = _time.CreateTimer(_ => OnUi(Refresh), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        Refresh();
    }

    [ObservableProperty] public partial string Temperature { get; private set; } = "";
    [ObservableProperty] public partial string Unit { get; private set; } = "";
    [ObservableProperty] public partial string Condition { get; private set; } = "";
    [ObservableProperty] public partial string HighLow { get; private set; } = "";
    [ObservableProperty] public partial string IconKey { get; private set; } = "IconWxCloud";
    [ObservableProperty] public partial string TintKey { get; private set; } = "CloudBrush";
    [ObservableProperty] public partial string FeelsLike { get; private set; } = "";
    [ObservableProperty] public partial string Wind { get; private set; } = "";
    [ObservableProperty] public partial string Rain { get; private set; } = "";
    [ObservableProperty] public partial string Humidity { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<WeatherDayChip> Days { get; private set; } = [];

    /// <summary>The snapshot on screen, for the detail overlay.</summary>
    public WeatherSnapshot? Snapshot { get; private set; }

    /// <summary>Tapping the tile opens the detail overlay, once there's data to show.</summary>
    public override bool HasDetailView => Snapshot is not null;

    public override WidgetViewModel? CreateDetailViewModel()
    {
        var state = _weather.Get(_locationId);
        return Snapshot is { } s ? new WeatherDetailViewModel(s, state?.LocationName ?? "", state?.LastSuccess, _time) : null;
    }

    private void OnUpdated(object? sender, string locationId)
    {
        if (string.Equals(locationId, _locationId, StringComparison.OrdinalIgnoreCase))
            OnUi(Refresh);
    }

    internal void Refresh()
    {
        var state = _weather.Get(_locationId);
        if (state is null)
        {
            ErrorTitle = "Weather not set up";
            SetError($"No weather location '{_locationId}'. Add it in the admin site.");
            return;
        }
        if (!state.IsConfigured)
        {
            ErrorTitle = "Weather not set up";
            SetError("Set the location in the admin site.");
            return;
        }
        if (state.Snapshot is not { } s)
        {
            if (state.LastError is { } err)
            {
                ErrorTitle = "Weather unavailable";
                SetError($"{err}. Retrying.");
            }
            else
            {
                Status = WidgetStatus.Loading;
            }
            return;
        }

        Snapshot = s;
        var c = s.Current;
        Temperature = Round(c.Temperature);
        Unit = s.TemperatureUnit;
        Condition = WmoCodes.Label(c.WeatherCode);
        IconKey = WmoCodes.IconKey(c.Condition, c.IsDay);
        TintKey = Tint(c.Condition);
        HighLow = s.Today is { } t ? $"H {Round(t.High)}°  ·  L {Round(t.Low)}°" : "";
        FeelsLike = $"Feels {Round(c.FeelsLike)}°";
        Wind = $"{Round(c.WindSpeed)} {s.WindUnit} {Compass(c.WindDirection)}";
        Rain = $"{s.Today?.PrecipitationProbability ?? NextHoursRain(s)}%";
        Humidity = $"Humidity {c.Humidity}%";
        Days = s.Daily.Skip(1).Take(3).Select(d => new WeatherDayChip(
            d.Date.ToString("ddd", CultureInfo.InvariantCulture),
            WmoCodes.IconKey(d.Condition, isDay: true),
            Tint(d.Condition),
            d.PrecipitationProbability is >= 30 and var p ? $"{p}%" : null,
            $"{Round(d.High)}°",
            $"{Round(d.Low)}°")).ToList();

        LastUpdated = state.LastSuccess;
        ErrorMessage = null;
        ErrorTitle = null;
        Status = state.IsStale(_time.GetUtcNow(), _weather.RefreshMinutes) ? WidgetStatus.Stale : WidgetStatus.Ok;
    }

    private static int NextHoursRain(WeatherSnapshot s) =>
        s.Hourly.Where(h => h.Time >= s.Current.Time).Take(12).Select(h => h.PrecipitationProbability ?? 0).DefaultIfEmpty(0).Max();

    internal static string Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Wind comes FROM this direction, as on any weather report: 315° → "NW".</summary>
    internal static string Compass(int degrees)
    {
        string[] points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        return points[(int)Math.Round(((degrees % 360) + 360) % 360 / 45.0) % 8];
    }

    /// <summary>Icon tint resource: sun for clear skies, rain for anything wet or icy, cloud otherwise.</summary>
    internal static string Tint(WeatherCondition condition) => condition switch
    {
        WeatherCondition.Clear or WeatherCondition.MostlyClear => "SunBrush",
        WeatherCondition.PartlyCloudy or WeatherCondition.Overcast or WeatherCondition.Fog or WeatherCondition.Unknown => "CloudBrush",
        WeatherCondition.Snow or WeatherCondition.HeavySnow or WeatherCondition.SnowGrains or WeatherCondition.SnowShowers => "TextBrush",
        _ => "RainBrush",
    };

    public override ValueTask DisposeAsync()
    {
        _weather.Updated -= OnUpdated;
        _staleCheck.Dispose();
        return base.DisposeAsync();
    }
}
