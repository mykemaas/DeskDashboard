using System.Globalization;
using System.Text.Json;

namespace DeskDashboard.Core.Weather;

/// <summary>Thrown when Open-Meteo answers but the forecast can't be used (an error body, or a malformed response).</summary>
public sealed class WeatherFetchException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A parsed forecast plus the raw response it came from (the disk cache stores the raw JSON).</summary>
public sealed record WeatherFetchResult(WeatherSnapshot Snapshot, string RawJson);

/// <summary>Fetches and parses forecasts from the Open-Meteo API (no key needed).</summary>
public sealed class OpenMeteoClient(HttpClient http, TimeProvider? time = null)
{
    public const string BaseUrl = "https://api.open-meteo.com/v1/forecast";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static string BuildUrl(WeatherLocation location, bool metric) =>
        FormattableString.Invariant($"{BaseUrl}?latitude={location.Latitude:0.####}&longitude={location.Longitude:0.####}") +
        "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,wind_direction_10m,is_day" +
        "&hourly=temperature_2m,precipitation_probability,weather_code" +
        "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset" +
        (metric ? "&temperature_unit=celsius&wind_speed_unit=kmh" : "&temperature_unit=fahrenheit&wind_speed_unit=mph") +
        "&timezone=auto&forecast_days=7";

    public async Task<WeatherFetchResult> GetForecastAsync(WeatherLocation location, bool metric, CancellationToken ct)
    {
        using var response = await http.GetAsync(BuildUrl(location, metric), HttpCompletionOption.ResponseHeadersRead, ct);
        JsonDocument doc;
        try
        {
            doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException ex)
        {
            throw new WeatherFetchException($"Open-Meteo returned unreadable data (HTTP {(int)response.StatusCode})", ex);
        }
        using (doc)
        {
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True)
            {
                var reason = doc.RootElement.TryGetProperty("reason", out var r) ? r.GetString() : null;
                throw new WeatherFetchException($"Open-Meteo: {reason ?? "error"}");
            }
            if (!response.IsSuccessStatusCode)
                throw new WeatherFetchException($"Open-Meteo returned HTTP {(int)response.StatusCode}");
            return new WeatherFetchResult(Parse(doc.RootElement, metric, _time.GetUtcNow()), doc.RootElement.GetRawText());
        }
    }

    /// <summary>Parses a forecast response. Public so tests (and the cache) can use it without HTTP.</summary>
    public static WeatherSnapshot Parse(JsonElement root, bool metric, DateTimeOffset fetchedAt)
    {
        try
        {
            var offset = TimeSpan.FromSeconds(root.GetProperty("utc_offset_seconds").GetInt32());
            DateTimeOffset Local(string s) => new(DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None), offset);

            var c = root.GetProperty("current");
            var code = c.GetProperty("weather_code").GetInt32();
            var current = new CurrentWeather(
                Local(c.GetProperty("time").GetString()!),
                c.GetProperty("temperature_2m").GetDouble(),
                c.GetProperty("apparent_temperature").GetDouble(),
                c.GetProperty("relative_humidity_2m").GetInt32(),
                code,
                WmoCodes.ToCondition(code),
                c.GetProperty("is_day").GetInt32() == 1,
                c.GetProperty("wind_speed_10m").GetDouble(),
                c.GetProperty("wind_direction_10m").GetInt32());

            var h = root.GetProperty("hourly");
            var hTime = h.GetProperty("time");
            var hTemp = h.GetProperty("temperature_2m");
            var hPop = h.GetProperty("precipitation_probability");
            var hCode = h.GetProperty("weather_code");
            var hourly = new List<HourlyWeather>(hTime.GetArrayLength());
            for (var i = 0; i < hTime.GetArrayLength(); i++)
            {
                if (hTemp[i].ValueKind != JsonValueKind.Number) continue; // Open-Meteo pads missing values with null
                var hc = NumberOr(hCode[i]) ?? -1;
                hourly.Add(new HourlyWeather(Local(hTime[i].GetString()!), hTemp[i].GetDouble(), NumberOr(hPop[i]), hc, WmoCodes.ToCondition(hc)));
            }

            var d = root.GetProperty("daily");
            var dTime = d.GetProperty("time");
            var daily = new List<DailyWeather>(dTime.GetArrayLength());
            for (var i = 0; i < dTime.GetArrayLength(); i++)
            {
                var max = d.GetProperty("temperature_2m_max")[i];
                var min = d.GetProperty("temperature_2m_min")[i];
                if (max.ValueKind != JsonValueKind.Number || min.ValueKind != JsonValueKind.Number) continue;
                var dc = NumberOr(d.GetProperty("weather_code")[i]) ?? -1;
                daily.Add(new DailyWeather(
                    DateOnly.Parse(dTime[i].GetString()!, CultureInfo.InvariantCulture),
                    max.GetDouble(),
                    min.GetDouble(),
                    NumberOr(d.GetProperty("precipitation_probability_max")[i]),
                    dc,
                    WmoCodes.ToCondition(dc),
                    d.GetProperty("sunrise")[i].GetString() is { } sr ? Local(sr) : null,
                    d.GetProperty("sunset")[i].GetString() is { } ss ? Local(ss) : null));
            }

            return new WeatherSnapshot(fetchedAt, metric, current, hourly, daily);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw new WeatherFetchException("Open-Meteo's response is missing expected fields", ex);
        }
    }

    private static int? NumberOr(JsonElement e) => e.ValueKind == JsonValueKind.Number ? (int)Math.Round(e.GetDouble()) : null;
}
