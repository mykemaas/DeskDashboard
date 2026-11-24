namespace DeskDashboard.Core.Weather;

/// <summary>
/// WMO weather interpretation codes as used by Open-Meteo (https://open-meteo.com/en/docs, "WMO Weather interpretation
/// codes"): 0, 1–3, 45/48, 51–57, 61–67, 71–77, 80–86, 95–99.
/// </summary>
public static class WmoCodes
{
    public static WeatherCondition ToCondition(int code) => code switch
    {
        0 => WeatherCondition.Clear,
        1 => WeatherCondition.MostlyClear,
        2 => WeatherCondition.PartlyCloudy,
        3 => WeatherCondition.Overcast,
        45 or 48 => WeatherCondition.Fog,
        51 or 53 or 55 => WeatherCondition.Drizzle,
        56 or 57 => WeatherCondition.FreezingDrizzle,
        61 or 63 => WeatherCondition.Rain,
        65 => WeatherCondition.HeavyRain,
        66 or 67 => WeatherCondition.FreezingRain,
        71 or 73 => WeatherCondition.Snow,
        75 => WeatherCondition.HeavySnow,
        77 => WeatherCondition.SnowGrains,
        80 or 81 or 82 => WeatherCondition.RainShowers,
        85 or 86 => WeatherCondition.SnowShowers,
        95 => WeatherCondition.Thunderstorm,
        96 or 99 => WeatherCondition.ThunderstormHail,
        _ => WeatherCondition.Unknown,
    };

    /// <summary>Short label for the tile, for example "Light rain". Uses the code for intensity where it matters.</summary>
    public static string Label(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 => "Fog",
        48 => "Freezing fog",
        51 => "Light drizzle",
        53 => "Drizzle",
        55 => "Heavy drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 => "Light showers",
        81 => "Showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm, hail",
        _ => "Unknown",
    };

    /// <summary>
    /// Icon resource key in Icons.axaml (<c>IconWx…</c>). Clear and partly-cloudy skies have day and night variants.
    /// </summary>
    public static string IconKey(WeatherCondition condition, bool isDay) => condition switch
    {
        WeatherCondition.Clear or WeatherCondition.MostlyClear => isDay ? "IconWxSun" : "IconWxMoon",
        WeatherCondition.PartlyCloudy => isDay ? "IconWxPartlyDay" : "IconWxPartlyNight",
        WeatherCondition.Overcast => "IconWxCloud",
        WeatherCondition.Fog => "IconWxFog",
        WeatherCondition.Drizzle or WeatherCondition.FreezingDrizzle => "IconWxDrizzle",
        WeatherCondition.Rain or WeatherCondition.HeavyRain or WeatherCondition.RainShowers => "IconWxRain",
        WeatherCondition.FreezingRain => "IconWxSleet",
        WeatherCondition.Snow or WeatherCondition.HeavySnow or WeatherCondition.SnowGrains or WeatherCondition.SnowShowers => "IconWxSnow",
        WeatherCondition.Thunderstorm or WeatherCondition.ThunderstormHail => "IconWxThunder",
        _ => "IconWxCloud",
    };
}
