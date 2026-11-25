using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Weather;

/// <summary>What a weather widget needs to know about one location right now.</summary>
public sealed record WeatherState(
    string LocationId,
    string LocationName,
    WeatherSnapshot? Snapshot,
    DateTimeOffset? LastSuccess,
    string? LastError,
    bool IsConfigured)
{
    /// <summary>True when the last success is older than twice the refresh interval.</summary>
    public bool IsStale(DateTimeOffset now, int refreshMinutes) =>
        LastSuccess is { } ok && now - ok > TimeSpan.FromMinutes(2 * refreshMinutes);
}

public interface IWeatherService
{
    /// <summary>The current state of a location, or null if no such location is configured.</summary>
    WeatherState? Get(string locationId);

    /// <summary>Raised (on a background thread) with the location id whenever its state changes.</summary>
    event EventHandler<string>? Updated;

    int RefreshMinutes { get; }

    /// <summary>Fetches every location now, ignoring the schedule.</summary>
    void RefreshNow();
}

/// <summary>
/// Polls Open-Meteo for every configured location (plan/04-widgets.md § Weather): every <c>RefreshMinutes</c> after a
/// success, with jittered exponential backoff after failures. Keeps the last good response in
/// <c>weather-cache.json</c> so the tile has data after an offline reboot, and refetches as soon as the settings change.
/// </summary>
public sealed class WeatherService : BackgroundService, IWeatherService
{
    internal static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(15);
    public const string CacheFileName = "weather-cache.json";

    private readonly OpenMeteoClient _client;
    private readonly IOptionsMonitor<WeatherOptions> _options;
    private readonly ILogger<WeatherService> _logger;
    private readonly TimeProvider _time;
    private readonly string _cachePath;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly IDisposable? _onChange;
    private readonly Random _jitter;
    private string _lastSignature;

    public WeatherService(
        OpenMeteoClient client,
        IOptionsMonitor<WeatherOptions> options,
        IOptions<StorageOptions> storage,
        ILogger<WeatherService> logger,
        TimeProvider? time = null,
        Random? jitter = null)
    {
        _client = client;
        _options = options;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _jitter = jitter ?? Random.Shared;
        _cachePath = Path.Combine(storage.Value.DataDir, CacheFileName);
        Sync(options.CurrentValue);
        LoadCache();
        _lastSignature = Signature(options.CurrentValue);
        // settings.json holds every admin setting, so this fires for unrelated saves too (the admin password, say).
        // Only refetch when the weather settings themselves changed.
        _onChange = options.OnChange(o =>
        {
            var signature = Signature(o);
            if (signature == _lastSignature) return;
            _lastSignature = signature;
            _logger.LogInformation("Weather settings changed; refetching");
            Sync(o, forceRefresh: true);
            _wake.Release();
        });
    }

    public event EventHandler<string>? Updated;

    public int RefreshMinutes => _options.CurrentValue.RefreshMinutes;

    public WeatherState? Get(string locationId) => _entries.TryGetValue(locationId, out var e) ? e.State : null;

    public void RefreshNow()
    {
        foreach (var e in _entries.Values) e.NextDue = DateTimeOffset.MinValue;
        _wake.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var now = _time.GetUtcNow();
            foreach (var (id, entry) in _entries)
            {
                if (entry.NextDue > now || !entry.State.IsConfigured) continue;
                await FetchAsync(id, entry, ct);
            }

            var next = _entries.Values.Where(e => e.State.IsConfigured).Select(e => e.NextDue).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
            var delay = next == DateTimeOffset.MaxValue ? Timeout.InfiniteTimeSpan : next - _time.GetUtcNow();
            if (delay != Timeout.InfiniteTimeSpan && delay <= TimeSpan.Zero) continue;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var sleep = Task.Delay(delay, _time, cts.Token);
                var woken = _wake.WaitAsync(cts.Token);
                await Task.WhenAny(sleep, woken);
                cts.Cancel(); // release whichever didn't finish
                await Task.WhenAll(sleep.ContinueWith(_ => { }, TaskScheduler.Default), woken.ContinueWith(_ => { }, TaskScheduler.Default));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task FetchAsync(string id, Entry entry, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var location = entry.Location;
        try
        {
            var result = await _client.GetForecastAsync(location, options.IsMetric, ct);
            entry.Failures = 0;
            entry.NextDue = _time.GetUtcNow() + TimeSpan.FromMinutes(options.RefreshMinutes);
            entry.RawJson = result.RawJson;
            entry.State = entry.State with { Snapshot = result.Snapshot, LastSuccess = result.Snapshot.FetchedAt, LastError = null };
            _logger.LogInformation("Weather for {Location}: {Temp:0}{Unit}, {Condition}",
                location.Name, result.Snapshot.Current.Temperature, result.Snapshot.TemperatureUnit, WmoCodes.Label(result.Snapshot.Current.WeatherCode));
            SaveCache();
        }
        catch (Exception ex) when (ex is HttpRequestException or WeatherFetchException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            entry.Failures++;
            var retry = Backoff(entry.Failures);
            entry.NextDue = _time.GetUtcNow() + retry;
            entry.State = entry.State with { LastError = ex is TaskCanceledException ? "Open-Meteo timed out" : ex.Message };
            _logger.LogWarning("Weather for {Location} failed ({Error}); retry in {Retry:0} s", location.Name, entry.State.LastError, retry.TotalSeconds);
        }
        Updated?.Invoke(this, id);
    }

    private static string Signature(WeatherOptions o) =>
        $"{o.RefreshMinutes}|{o.Units}|" + string.Join(";", o.Locations
            .OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase)
            .Select(l => FormattableString.Invariant($"{l.Key}={l.Value.Name},{l.Value.Latitude},{l.Value.Longitude}")));

    /// <summary>30 s, 60 s, 120 s, … capped at 15 min, each ±20 % so several clients don't retry in step.</summary>
    internal TimeSpan Backoff(int failures)
    {
        var baseDelay = FirstRetry.TotalSeconds * Math.Pow(2, Math.Min(failures - 1, 10));
        var capped = Math.Min(baseDelay, MaxRetry.TotalSeconds);
        return TimeSpan.FromSeconds(capped * (0.8 + 0.4 * _jitter.NextDouble()));
    }

    /// <summary>Matches the entries to the configured locations. A changed location or unit system drops its old data.</summary>
    private void Sync(WeatherOptions options, bool forceRefresh = false)
    {
        foreach (var id in _entries.Keys.Where(k => !options.Locations.ContainsKey(k)).ToList())
            _entries.TryRemove(id, out _);

        foreach (var (id, loc) in options.Locations)
        {
            var configured = loc.IsConfigured;
            if (_entries.TryGetValue(id, out var e) && e.Matches(loc, options.IsMetric))
            {
                e.Location = loc;
                e.State = e.State with { LocationName = loc.Name, IsConfigured = configured };
                if (forceRefresh) e.NextDue = DateTimeOffset.MinValue;
                continue;
            }
            _entries[id] = new Entry
            {
                Location = loc,
                Metric = options.IsMetric,
                State = new WeatherState(id, loc.Name, null, null, configured ? null : "Set the location in the admin site", configured),
            };
            Updated?.Invoke(this, id);
        }
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var root = JsonNode.Parse(File.ReadAllText(_cachePath))?.AsObject();
            if (root?["locations"] is not JsonObject locations) return;
            foreach (var (id, node) in locations)
            {
                if (node is null || !_entries.TryGetValue(id, out var entry)) continue;
                var lat = node["latitude"]!.GetValue<double>();
                var lon = node["longitude"]!.GetValue<double>();
                var metric = node["metric"]!.GetValue<bool>();
                if (!entry.Matches(new WeatherLocation { Latitude = lat, Longitude = lon }, metric)) continue;
                var fetchedAt = node["fetchedAt"]!.GetValue<DateTimeOffset>();
                var raw = node["response"]!.ToJsonString();
                using var doc = JsonDocument.Parse(raw);
                var snapshot = OpenMeteoClient.Parse(doc.RootElement, metric, fetchedAt);
                entry.RawJson = raw;
                entry.State = entry.State with { Snapshot = snapshot, LastSuccess = fetchedAt };
                // Fresh enough? Then wait out the rest of the interval instead of fetching at once.
                var due = fetchedAt + TimeSpan.FromMinutes(_options.CurrentValue.RefreshMinutes);
                entry.NextDue = due > _time.GetUtcNow() ? due : DateTimeOffset.MinValue;
                _logger.LogInformation("Weather for {Location} loaded from cache (fetched {FetchedAt:u})", entry.Location.Name, fetchedAt);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or NullReferenceException or WeatherFetchException or FormatException)
        {
            _logger.LogWarning(ex, "Ignoring an unreadable weather cache at {Path}", _cachePath);
        }
    }

    private void SaveCache()
    {
        try
        {
            var locations = new JsonObject();
            foreach (var (id, e) in _entries)
            {
                if (e.RawJson is null || e.State.LastSuccess is not { } at) continue;
                locations[id] = new JsonObject
                {
                    ["latitude"] = e.Location.Latitude,
                    ["longitude"] = e.Location.Longitude,
                    ["metric"] = e.Metric,
                    ["fetchedAt"] = at,
                    ["response"] = JsonNode.Parse(e.RawJson),
                };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, new JsonObject { ["locations"] = locations }.ToJsonString());
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't write the weather cache to {Path}", _cachePath);
        }
    }

    public override void Dispose()
    {
        _onChange?.Dispose();
        _wake.Dispose();
        base.Dispose();
    }

    private sealed class Entry
    {
        public required WeatherLocation Location { get; set; }
        public required bool Metric { get; init; }
        public required WeatherState State { get; set; }
        public DateTimeOffset NextDue { get; set; } = DateTimeOffset.MinValue;
        public int Failures { get; set; }
        public string? RawJson { get; set; }

        public bool Matches(WeatherLocation other, bool metric) =>
            metric == Metric &&
            Math.Abs(other.Latitude - Location.Latitude) < 1e-6 &&
            Math.Abs(other.Longitude - Location.Longitude) < 1e-6;
    }
}
