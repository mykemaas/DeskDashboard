using System.ComponentModel.DataAnnotations;

namespace DeskDashboard.Core.Weather;

/// <summary>The <c>Weather</c> settings section, shared by every weather widget (plan/04-widgets.md § Weather).</summary>
public sealed class WeatherOptions
{
    public const string SectionName = "Weather";

    /// <summary>Minutes between successful fetches.</summary>
    [Range(5, 180)]
    public int RefreshMinutes { get; set; } = 15;

    /// <summary><c>imperial</c> (°F, mph) or <c>metric</c> (°C, km/h).</summary>
    [RegularExpression("^(imperial|metric)$")]
    public string Units { get; set; } = "imperial";

    /// <summary>Locations by id. Weather widgets refer to one with their <c>Location</c> option.</summary>
    public Dictionary<string, WeatherLocation> Locations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsMetric => string.Equals(Units, "metric", StringComparison.OrdinalIgnoreCase);
}

public sealed class WeatherLocation
{
    [Required]
    public string Name { get; set; } = "";

    [Range(-90, 90)]
    public double Latitude { get; set; }

    [Range(-180, 180)]
    public double Longitude { get; set; }

    /// <summary>A location left at 0,0 hasn't been set up yet (the shipped default).</summary>
    public bool IsConfigured => Latitude != 0 || Longitude != 0;
}
