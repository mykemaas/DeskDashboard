using System.Text.Json;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.Weather;

namespace DeskDashboard.Core.Tests;

public class GeocodingAndZoneTests
{
    [Fact]
    public void Parses_the_recorded_geocoding_response()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "open-meteo-geocoding.json")));
        var places = GeocodingClient.Parse(doc.RootElement);

        Assert.Equal(3, places.Count);
        var berlin = places[0];
        Assert.Equal("Berlin", berlin.Name);
        Assert.Equal("Europe/Berlin", berlin.TimeZone);
        Assert.Equal(52.52437, berlin.Latitude, 4);
        Assert.Equal("Berlin, State of Berlin, Germany", berlin.Description);
        Assert.Equal("America/New_York", places[1].TimeZone);
    }

    [Fact]
    public void No_results_is_an_empty_list()
    {
        using var doc = JsonDocument.Parse("""{"generationtime_ms":0.18}""");
        Assert.Empty(GeocodingClient.Parse(doc.RootElement));
    }

    [Fact]
    public void Escapes_the_search_text()
    {
        Assert.Equal("https://geocoding-api.open-meteo.com/v1/search?name=New%20York&count=8&language=en&format=json",
            GeocodingClient.BuildUrl("  New York ", 8));
    }

    [Fact]
    public void Description_skips_missing_and_repeated_parts()
    {
        Assert.Equal("Monaco", new GeoPlace("Monaco", null, "Monaco", 43.7, 7.4, "Europe/Monaco").Description);
    }

    [Fact]
    public void Zone_ids_are_IANA()
    {
        Assert.Equal("America/New_York", TimeZoneService.ToIana("Eastern Standard Time"));
        Assert.Equal("Europe/Berlin", TimeZoneService.ToIana("Europe/Berlin"));
        var zones = new TimeZoneService().Zones;
        Assert.Contains("America/New_York", zones);
        Assert.DoesNotContain(zones, z => z.StartsWith("Etc/", StringComparison.Ordinal));
        Assert.Equal(zones.Order(StringComparer.Ordinal), zones);
    }
}
