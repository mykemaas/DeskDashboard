using System.Globalization;
using DeskDashboard.Core.Weather;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Screen;

public enum NightMode
{
    /// <summary>Never automatically (the info sheet can still turn it on).</summary>
    Off,

    /// <summary>Sunset to sunrise at the weather location; the fixed times until there's weather data.</summary>
    Sun,

    /// <summary>Fixed local times.</summary>
    Schedule,
}

/// <summary>The <c>Night</c> settings section (design/01 § Night palette); the admin Screen page edits it.</summary>
public sealed class NightOptions
{
    public const string SectionName = "Night";

    public NightMode Mode { get; set; } = NightMode.Sun;

    /// <summary>Local time, "HH:mm". Also the fallback for <see cref="NightMode.Sun"/> without weather data.</summary>
    public string Start { get; set; } = "21:00";

    /// <summary>Local time, "HH:mm".</summary>
    public string End { get; set; } = "07:00";

    /// <summary>The weather location whose sunrise and sunset to use; empty = the first configured one.</summary>
    public string Location { get; set; } = "";

    public static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}

public sealed record NightStatus(bool IsNight, bool Manual, string Reason);

/// <summary>
/// Whether the night palette is on (design/01 § Night palette): automatic from sunset to sunrise or on a schedule, and
/// flipped by hand from the info sheet or the admin site until the next automatic change.
/// </summary>
public sealed class NightModeService : IDisposable
{
    private readonly IOptionsMonitor<NightOptions> _options;
    private readonly IOptionsMonitor<WeatherOptions>? _weatherOptions;
    private readonly IWeatherService? _weather;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly ITimer _timer;
    private readonly IDisposable? _onOptions;
    private bool? _manual;              // the hand-set value, until the automatic value changes
    private bool _automaticAtManual;    // the automatic value when it was set
    private NightStatus _current;

    public NightModeService(
        IOptionsMonitor<NightOptions> options,
        IWeatherService? weather = null,
        IOptionsMonitor<WeatherOptions>? weatherOptions = null,
        TimeProvider? time = null,
        ILogger<NightModeService>? logger = null)
    {
        _options = options;
        _weather = weather;
        _weatherOptions = weatherOptions;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        lock (_gate) _current = Compute();
        _onOptions = _options.OnChange(_ => Update(null));
        if (_weather is not null) _weather.Updated += OnWeather;
        _timer = _time.CreateTimer(_ => Update(null), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    public NightStatus Current
    {
        get { lock (_gate) return _current; }
    }

    public bool IsNight => Current.IsNight;

    /// <summary>Raised (on any thread) when night mode turns on or off, or its reason changes.</summary>
    public event EventHandler<NightStatus>? Changed;

    /// <summary>Night now ↔ day now, until the next automatic change (sunrise, sunset, or a scheduled time).</summary>
    public void Toggle() => Set(!IsNight);

    /// <summary>Sets night mode by hand until the next automatic change. Setting the automatic value clears the override.</summary>
    public void Set(bool night) => Update(() =>
    {
        var automatic = Automatic(out _);
        if (night == automatic) { _manual = null; return; }
        _manual = night;
        _automaticAtManual = automatic;
    });

    /// <summary>Re-evaluates now (the time zone changed, say).</summary>
    public void Refresh() => Update(null);

    private void OnWeather(object? sender, string locationId) => Update(null);

    private void Update(Action? mutate)
    {
        NightStatus? changed = null;
        lock (_gate)
        {
            mutate?.Invoke();
            var next = Compute();
            if (next != _current)
            {
                if (next.IsNight != _current.IsNight)
                    _logger.LogInformation("Night mode {State}: {Reason}", next.IsNight ? "on" : "off", next.Reason);
                changed = next;
            }
            _current = next;
        }
        if (changed is not null) Changed?.Invoke(this, changed);
    }

    private NightStatus Compute()
    {
        var automatic = Automatic(out var reason);
        if (_manual is { } manual)
        {
            if (automatic != _automaticAtManual) _manual = null; // the next automatic change ends it
            else return new NightStatus(manual, true, manual ? "Turned on by hand" : "Turned off by hand");
        }
        return new NightStatus(automatic, false, reason);
    }

    private bool Automatic(out string reason)
    {
        var o = _options.CurrentValue;
        var now = _time.GetUtcNow();
        switch (o.Mode)
        {
            case NightMode.Off:
                reason = "Night mode is off";
                return false;
            case NightMode.Sun when SunNight(now) is { } sun:
                reason = sun.Reason;
                return sun.Night;
            default:
                var night = ScheduleNight(o, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, _time.LocalTimeZone).DateTime), out var valid);
                reason = !valid ? "Night times aren't valid" :
                    o.Mode == NightMode.Sun ? $"No sunrise or sunset yet: {o.Start}–{o.End}" : $"Scheduled {o.Start}–{o.End}";
                return night;
        }
    }

    /// <summary>Night between a sunset and the next sunrise, from the weather location's daily rows. Null without data.</summary>
    private (bool Night, string Reason)? SunNight(DateTimeOffset now)
    {
        var daily = Location()?.Snapshot?.Daily;
        if (daily is null || daily.Count == 0) return null;
        var events = daily
            .SelectMany(d => new[] { (At: d.Sunrise, Sunset: false), (At: d.Sunset, Sunset: true) })
            .Where(e => e.At is not null)
            .Select(e => (At: e.At!.Value, e.Sunset))
            .OrderBy(e => e.At)
            .ToList();
        if (events.Count == 0) return null;
        var past = events.LastOrDefault(e => e.At <= now);
        var next = events.FirstOrDefault(e => e.At > now);
        if (next == default && now - past.At > TimeSpan.FromHours(24)) return null; // too old to trust
        var night = past != default ? past.Sunset : !events[0].Sunset; // before the first event: the opposite of it
        var local = (DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _time.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var reason = next != default
            ? night ? $"After sunset, until sunrise {local(next.At)}" : $"Daytime, until sunset {local(next.At)}"
            : night ? "After sunset" : "Daytime";
        return (night, reason);
    }

    private WeatherState? Location()
    {
        if (_weather is null) return null;
        var id = _options.CurrentValue.Location;
        if (string.IsNullOrWhiteSpace(id)) id = _weatherOptions?.CurrentValue.Locations.Keys.FirstOrDefault() ?? "";
        return id.Length > 0 ? _weather.Get(id) : null;
    }

    /// <summary>Start ≤ t &lt; End, wrapping past midnight when End is earlier than Start. Equal times = never.</summary>
    public static bool ScheduleNight(NightOptions o, TimeOnly t, out bool valid)
    {
        valid = NightOptions.TryParseTime(o.Start, out var start) & NightOptions.TryParseTime(o.End, out var end);
        if (!valid || start == end) return false;
        return start < end ? t >= start && t < end : t >= start || t < end;
    }

    public void Dispose()
    {
        _onOptions?.Dispose();
        if (_weather is not null) _weather.Updated -= OnWeather;
        _timer.Dispose();
    }
}
