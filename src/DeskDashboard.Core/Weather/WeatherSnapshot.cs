namespace DeskDashboard.Core.Weather;

/// <summary>What the sky is doing, independent of the WMO code details.</summary>
public enum WeatherCondition
{
    Unknown,
    Clear,
    MostlyClear,
    PartlyCloudy,
    Overcast,
    Fog,
    Drizzle,
    FreezingDrizzle,
    Rain,
    HeavyRain,
    FreezingRain,
    Snow,
    HeavySnow,
    SnowGrains,
    RainShowers,
    SnowShowers,
    Thunderstorm,
    ThunderstormHail,
}

/// <summary>One fetch of a location's forecast. Times carry the location's own UTC offset.</summary>
public sealed record WeatherSnapshot(
    DateTimeOffset FetchedAt,
    bool IsMetric,
    CurrentWeather Current,
    IReadOnlyList<HourlyWeather> Hourly,
    IReadOnlyList<DailyWeather> Daily)
{
    public string TemperatureUnit => IsMetric ? "°C" : "°F";
    public string WindUnit => IsMetric ? "km/h" : "mph";

    /// <summary>Today's entry (the first daily row), if any.</summary>
    public DailyWeather? Today => Daily.Count > 0 ? Daily[0] : null;
}

public sealed record CurrentWeather(
    DateTimeOffset Time,
    double Temperature,
    double FeelsLike,
    int Humidity,
    int WeatherCode,
    WeatherCondition Condition,
    bool IsDay,
    double WindSpeed,
    int WindDirection);

public sealed record HourlyWeather(DateTimeOffset Time, double Temperature, int? PrecipitationProbability, int WeatherCode, WeatherCondition Condition);

public sealed record DailyWeather(
    DateOnly Date,
    double High,
    double Low,
    int? PrecipitationProbability,
    int WeatherCode,
    WeatherCondition Condition,
    DateTimeOffset? Sunrise,
    DateTimeOffset? Sunset);
