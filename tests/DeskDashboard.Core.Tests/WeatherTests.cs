using System.Net;
using System.Text.Json;
using DeskDashboard.Core.Settings;
using DeskDashboard.Core.Weather;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class WeatherTests : IDisposable
{
    private static readonly string Fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "open-meteo-forecast.json"));
    private readonly string _dataDir = Directory.CreateTempSubdirectory("deskdash-weather-").FullName;

    public void Dispose() => Directory.Delete(_dataDir, recursive: true);

    // ---------------------------------------------------------------- parsing and mapping

    [Fact]
    public void Parses_the_recorded_Open_Meteo_response()
    {
        using var doc = JsonDocument.Parse(Fixture);
        var s = OpenMeteoClient.Parse(doc.RootElement, metric: false, fetchedAt: DateTimeOffset.UnixEpoch);

        Assert.Equal(35.2, s.Current.Temperature);
        Assert.Equal(30.1, s.Current.FeelsLike);
        Assert.Equal(83, s.Current.Humidity);
        Assert.Equal(61, s.Current.WeatherCode);
        Assert.Equal(WeatherCondition.Rain, s.Current.Condition);
        Assert.False(s.Current.IsDay);
        Assert.Equal(2.5, s.Current.WindSpeed);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 0, 45, 0, TimeSpan.FromHours(1)), s.Current.Time);

        Assert.Equal(168, s.Hourly.Count);
        Assert.Equal(WeatherCondition.Overcast, s.Hourly[0].Condition);
        Assert.Equal(7, s.Daily.Count);
        var today = s.Today!;
        Assert.Equal(new DateOnly(2026, 11, 25), today.Date);
        Assert.Equal(35.4, today.High);
        Assert.Equal(30.9, today.Low);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 7, 44, 0, TimeSpan.FromHours(1)), today.Sunrise);
        Assert.Equal("°F", s.TemperatureUnit);
        Assert.Equal("mph", s.WindUnit);
    }

    [Theory]
    [InlineData(0, WeatherCondition.Clear, "Clear")]
    [InlineData(2, WeatherCondition.PartlyCloudy, "Partly cloudy")]
    [InlineData(48, WeatherCondition.Fog, "Freezing fog")]
    [InlineData(57, WeatherCondition.FreezingDrizzle, "Freezing drizzle")]
    [InlineData(65, WeatherCondition.HeavyRain, "Heavy rain")]
    [InlineData(77, WeatherCondition.SnowGrains, "Snow grains")]
    [InlineData(82, WeatherCondition.RainShowers, "Heavy showers")]
    [InlineData(99, WeatherCondition.ThunderstormHail, "Thunderstorm, hail")]
    [InlineData(42, WeatherCondition.Unknown, "Unknown")]
    public void Maps_WMO_codes(int code, WeatherCondition condition, string label)
    {
        Assert.Equal(condition, WmoCodes.ToCondition(code));
        Assert.Equal(label, WmoCodes.Label(code));
    }

    [Fact]
    public void Every_documented_WMO_code_has_a_condition_and_an_icon()
    {
        int[] documented = [0, 1, 2, 3, 45, 48, 51, 53, 55, 56, 57, 61, 63, 65, 66, 67, 71, 73, 75, 77, 80, 81, 82, 85, 86, 95, 96, 99];
        foreach (var code in documented)
        {
            var condition = WmoCodes.ToCondition(code);
            Assert.NotEqual(WeatherCondition.Unknown, condition);
            Assert.StartsWith("IconWx", WmoCodes.IconKey(condition, isDay: true));
            Assert.NotEqual("Unknown", WmoCodes.Label(code));
        }
        Assert.Equal("IconWxSun", WmoCodes.IconKey(WeatherCondition.Clear, isDay: true));
        Assert.Equal("IconWxMoon", WmoCodes.IconKey(WeatherCondition.Clear, isDay: false));
    }

    [Fact]
    public void Builds_the_URL_for_either_unit_system()
    {
        var loc = new WeatherLocation { Name = "X", Latitude = 52.52, Longitude = -13.41 };
        var imperial = OpenMeteoClient.BuildUrl(loc, metric: false);
        var metric = OpenMeteoClient.BuildUrl(loc, metric: true);

        Assert.StartsWith("https://api.open-meteo.com/v1/forecast?latitude=52.52&longitude=-13.41&", imperial);
        Assert.Contains("temperature_unit=fahrenheit&wind_speed_unit=mph", imperial);
        Assert.Contains("temperature_unit=celsius&wind_speed_unit=kmh", metric);
        Assert.Contains("forecast_days=7", metric);
    }

    [Fact]
    public async Task An_error_body_becomes_a_readable_exception()
    {
        var client = new OpenMeteoClient(new HttpClient(new FakeHandler(_ =>
            Reply(HttpStatusCode.BadRequest, """{"reason":"Latitude must be in range of -90 to 90°. Given: 999.0.","error":true}"""))));

        var ex = await Assert.ThrowsAsync<WeatherFetchException>(() => client.GetForecastAsync(Berlin, false, CancellationToken.None));
        Assert.Equal("Open-Meteo: Latitude must be in range of -90 to 90°. Given: 999.0.", ex.Message);
    }

    [Fact]
    public async Task A_truncated_body_becomes_a_readable_exception()
    {
        var client = new OpenMeteoClient(new HttpClient(new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture[..500]))));

        var ex = await Assert.ThrowsAsync<WeatherFetchException>(() => client.GetForecastAsync(Berlin, false, CancellationToken.None));
        Assert.Contains("unreadable", ex.Message);
    }

    // ---------------------------------------------------------------- service

    [Fact]
    public async Task Fetches_raises_Updated_and_writes_the_cache()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture));
        using var service = CreateService(handler, out _, out _);
        var updated = WaitForUpdate(service, s => s.Snapshot is not null);

        await service.StartAsync(CancellationToken.None);
        var state = await updated;

        Assert.Equal(35.2, state.Snapshot!.Current.Temperature);
        Assert.Null(state.LastError);
        Assert.Equal(1, handler.Calls);
        Assert.True(File.Exists(Path.Combine(_dataDir, WeatherService.CacheFileName)));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_restart_shows_cached_data_before_any_fetch()
    {
        using (var first = CreateService(new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture)), out _, out _))
        {
            var updated = WaitForUpdate(first, s => s.Snapshot is not null);
            await first.StartAsync(CancellationToken.None);
            await updated;
            await first.StopAsync(CancellationToken.None);
        }

        // Offline now: every request fails. The cached forecast is still there, straight from the constructor.
        var offline = new FakeHandler(_ => throw new HttpRequestException("network is unreachable"));
        using var second = CreateService(offline, out _, out _);

        var state = second.Get("desk")!;
        Assert.Equal(35.2, state.Snapshot!.Current.Temperature);
        Assert.NotNull(state.LastSuccess);
        Assert.Equal(0, offline.Calls);
    }

    [Fact]
    public async Task Retries_with_backoff_after_a_failure()
    {
        var replies = new Queue<Func<HttpResponseMessage>>([
            () => throw new HttpRequestException("network is unreachable"),
            () => Reply(HttpStatusCode.OK, Fixture),
        ]);
        var handler = new FakeHandler(_ => replies.Dequeue()());
        using var service = CreateService(handler, out var time, out _);

        var failed = WaitForUpdate(service, s => s.LastError is not null);
        await service.StartAsync(CancellationToken.None);
        Assert.Equal("network is unreachable", (await failed).LastError);

        // First retry is 30 s ± 20 %: nothing at 23 s, the retry by 37 s.
        var recovered = WaitForUpdate(service, s => s.Snapshot is not null && s.LastError is null);
        time.Advance(TimeSpan.FromSeconds(23));
        await Task.Delay(50);
        Assert.Equal(1, handler.Calls);
        time.Advance(TimeSpan.FromSeconds(14));
        await recovered;
        Assert.Equal(2, handler.Calls);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void Backoff_doubles_and_caps_at_15_minutes()
    {
        using var service = CreateService(new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture)), out _, out _);
        for (var i = 0; i < 50; i++)
        {
            Assert.InRange(service.Backoff(1).TotalSeconds, 24, 36);
            Assert.InRange(service.Backoff(3).TotalSeconds, 96, 144);
            Assert.InRange(service.Backoff(12).TotalMinutes, 12, 18);
        }
    }

    [Fact]
    public async Task A_settings_change_refetches_the_new_location_at_once()
    {
        var urls = new List<string>();
        var handler = new FakeHandler(req => { urls.Add(req.RequestUri!.ToString()); return Reply(HttpStatusCode.OK, Fixture); });
        using var service = CreateService(handler, out _, out var options);
        var first = WaitForUpdate(service, s => s.Snapshot is not null);
        await service.StartAsync(CancellationToken.None);
        await first;

        var moved = WaitForUpdate(service, s => s.Snapshot is not null && s.LocationName == "Paris");
        options.Set(new WeatherOptions { Locations = { ["desk"] = new WeatherLocation { Name = "Paris", Latitude = 48.85, Longitude = 2.35 } } });
        await moved;

        Assert.Equal(2, urls.Count);
        Assert.Contains("latitude=48.85&longitude=2.35", urls[1]);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_unrelated_settings_save_does_not_refetch()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture));
        using var service = CreateService(handler, out _, out var options);
        var first = WaitForUpdate(service, s => s.Snapshot is not null);
        await service.StartAsync(CancellationToken.None);
        await first;

        // Same weather settings, new object: what IOptionsMonitor delivers when another section of settings.json changes.
        options.Set(new WeatherOptions { Locations = { ["desk"] = new WeatherLocation { Name = Berlin.Name, Latitude = Berlin.Latitude, Longitude = Berlin.Longitude } } });
        await Task.Delay(100);

        Assert.Equal(1, handler.Calls);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_unconfigured_location_says_so_and_never_calls_the_API()
    {
        var handler = new FakeHandler(_ => Reply(HttpStatusCode.OK, Fixture));
        using var service = CreateService(handler, out _, out _,
            new WeatherOptions { Locations = { ["desk"] = new WeatherLocation { Name = "Home" } } });

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(100);

        var state = service.Get("desk")!;
        Assert.False(state.IsConfigured);
        Assert.Equal("Set the location in the admin site", state.LastError);
        Assert.Equal(0, handler.Calls);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void Stale_means_older_than_twice_the_refresh_interval()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        var state = new WeatherState("desk", "Home", null, now.AddMinutes(-29), null, true);
        Assert.False(state.IsStale(now, refreshMinutes: 15));
        Assert.True((state with { LastSuccess = now.AddMinutes(-31) }).IsStale(now, refreshMinutes: 15));
    }

    // ---------------------------------------------------------------- helpers

    private static readonly WeatherLocation Berlin = new() { Name = "Berlin", Latitude = 52.52, Longitude = 13.41 };

    private WeatherService CreateService(FakeHandler handler, out FakeTimeProvider time, out TestOptionsMonitor<WeatherOptions> options, WeatherOptions? initial = null)
    {
        time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero));
        options = new TestOptionsMonitor<WeatherOptions>(initial ?? new WeatherOptions { Locations = { ["desk"] = Berlin } });
        return new WeatherService(
            new OpenMeteoClient(new HttpClient(handler), time),
            options,
            Options.Create(new StorageOptions { DataDir = _dataDir }),
            NullLogger<WeatherService>.Instance,
            time,
            new Random(42));
    }

    private static Task<WeatherState> WaitForUpdate(WeatherService service, Func<WeatherState, bool> condition)
    {
        var tcs = new TaskCompletionSource<WeatherState>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Updated += (_, id) =>
        {
            if (service.Get(id) is { } s && condition(s)) tcs.TrySetResult(s);
        };
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(reply(request));
        }
    }
}

/// <summary>An <see cref="IOptionsMonitor{T}"/> whose value a test can change.</summary>
public sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    private readonly List<Action<T, string?>> _listeners = [];

    public T CurrentValue { get; private set; } = value;

    public T Get(string? name) => CurrentValue;

    public IDisposable OnChange(Action<T, string?> listener)
    {
        _listeners.Add(listener);
        return new Unsubscribe(() => _listeners.Remove(listener));
    }

    public void Set(T value)
    {
        CurrentValue = value;
        foreach (var l in _listeners.ToList()) l(value, null);
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
