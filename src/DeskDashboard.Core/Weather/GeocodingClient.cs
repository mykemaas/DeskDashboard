using System.Globalization;
using System.Text.Json;

namespace DeskDashboard.Core.Weather;

/// <summary>A place found by name or postal code.</summary>
public sealed record GeoPlace(string Name, string? Region, string? Country, double Latitude, double Longitude, string? TimeZone)
{
    /// <summary>"Berlin, State of Berlin, Germany" (parts that exist, no repeats).</summary>
    public string Description => string.Join(", ", new[] { Name, Region, Country }
        .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase));
}

/// <summary>The Open-Meteo Geocoding API (no key): city name or postal code → places (plan/10-web-admin.md § Location &amp; Time).</summary>
public sealed class GeocodingClient(HttpClient http)
{
    public const string BaseUrl = "https://geocoding-api.open-meteo.com/v1/search";

    public static string BuildUrl(string query, int count) =>
        $"{BaseUrl}?name={Uri.EscapeDataString(query.Trim())}&count={count.ToString(CultureInfo.InvariantCulture)}&language=en&format=json";

    public async Task<IReadOnlyList<GeoPlace>> SearchAsync(string query, int count = 8, CancellationToken ct = default)
    {
        if (query.Trim().Length < 2) return [];
        using var response = await http.GetAsync(BuildUrl(query, count), ct);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Parse(doc.RootElement);
    }

    public static IReadOnlyList<GeoPlace> Parse(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return [];
        static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return results.EnumerateArray()
            .Where(r => r.TryGetProperty("latitude", out _) && r.TryGetProperty("longitude", out _))
            .Select(r => new GeoPlace(
                Str(r, "name") ?? "?",
                Str(r, "admin1"),
                Str(r, "country"),
                r.GetProperty("latitude").GetDouble(),
                r.GetProperty("longitude").GetDouble(),
                Str(r, "timezone")))
            .ToList();
    }
}
