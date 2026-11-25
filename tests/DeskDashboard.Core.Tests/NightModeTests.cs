using DeskDashboard.Core.Screen;
using DeskDashboard.Core.Weather;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class NightModeTests : IDisposable
{
    // Local time is UTC−5; the clock starts at midnight on 2026-11-25 and only moves forward.
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-5);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 0, 0, 0, Offset));
    private readonly TestOptionsMonitor<NightOptions> _options = new(new NightOptions());
    private readonly FakeWeather _weather = new();
    private NightModeService? _service;

    public NightModeTests() =>
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test-5", Offset, "Test-5", "Test-5"));

    public void Dispose() => _service?.Dispose();

    private NightModeService Create(NightOptions? options = null, bool weather = true)
    {
        if (options is not null) _options.Set(options);
        _service = new NightModeService(_options, weather ? _weather : null,
            new TestOptionsMonitor<WeatherOptions>(new WeatherOptions { Locations = { ["desk"] = new WeatherLocation { Name = "Desk" } } }), _time);
        return _service;
    }

    private void At(int hour, int minute = 0, int day = 25) =>
        _time.SetUtcNow(new DateTimeOffset(2026, 11, day, hour, minute, 0, Offset).ToUniversalTime());

    private static DateTimeOffset Local(int day, int hour, int minute) => new(2026, 11, day, hour, minute, 0, Offset);

    private void SunData() => _weather.Publish(
        new DailyWeather(new DateOnly(2026, 11, 25), 0, 0, null, 0, WeatherCondition.Clear, Local(25, 7, 10), Local(25, 16, 40)),
        new DailyWeather(new DateOnly(2026, 11, 26), 0, 0, null, 0, WeatherCondition.Clear, Local(26, 7, 11), Local(26, 16, 40)));

    [Theory]
    [InlineData("21:00", "07:00", 22, 0, true)]
    [InlineData("21:00", "07:00", 6, 59, true)]
    [InlineData("21:00", "07:00", 7, 0, false)]
    [InlineData("21:00", "07:00", 20, 59, false)]
    [InlineData("01:00", "05:00", 3, 0, true)]
    [InlineData("01:00", "05:00", 5, 0, false)]
    [InlineData("21:00", "21:00", 22, 0, false)]
    public void Schedule_wraps_past_midnight(string start, string end, int h, int m, bool night) =>
        Assert.Equal(night, NightModeService.ScheduleNight(new NightOptions { Start = start, End = end }, new TimeOnly(h, m), out _));

    [Fact]
    public void Invalid_times_are_never_night()
    {
        Assert.False(NightModeService.ScheduleNight(new NightOptions { Start = "9pm", End = "07:00" }, new TimeOnly(23, 0), out var valid));
        Assert.False(valid);
    }

    [Fact]
    public void Schedule_mode_follows_local_time()
    {
        At(20, 59);
        var s = Create(new NightOptions { Mode = NightMode.Schedule });
        Assert.False(s.IsNight);
        var changes = new List<bool>();
        s.Changed += (_, e) => changes.Add(e.IsNight);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(s.IsNight);
        Assert.Equal("Scheduled 21:00–07:00", s.Current.Reason);
        Assert.Equal([true], changes);
    }

    [Fact]
    public void Sun_mode_uses_sunset_and_sunrise()
    {
        SunData();
        At(16, 39);
        var s = Create();
        Assert.False(s.IsNight);
        Assert.Equal("Daytime, until sunset 16:40", s.Current.Reason);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(s.IsNight);
        Assert.Equal("After sunset, until sunrise 07:11", s.Current.Reason);
    }

    [Fact]
    public void Sun_mode_before_the_first_sunrise_is_night()
    {
        SunData();
        At(5, 0);
        Assert.True(Create().IsNight);
    }

    [Fact]
    public void Sun_mode_without_weather_uses_the_fixed_times()
    {
        At(22, 0);
        var s = Create(weather: false);
        Assert.True(s.IsNight);
        Assert.Equal("No sunrise or sunset yet: 21:00–07:00", s.Current.Reason);
    }

    [Fact]
    public void Sun_mode_switches_when_weather_arrives()
    {
        At(18, 0); // after sunset, but before the fixed 21:00
        var s = Create();
        Assert.False(s.IsNight);
        SunData();
        Assert.True(s.IsNight);
    }

    [Fact]
    public void Off_mode_is_never_night_but_can_be_set_by_hand()
    {
        At(23, 0);
        var s = Create(new NightOptions { Mode = NightMode.Off });
        Assert.False(s.IsNight);
        s.Toggle();
        Assert.True(s.IsNight);
        Assert.True(s.Current.Manual);
    }

    [Fact]
    public void A_manual_flip_lasts_until_the_next_automatic_change()
    {
        At(12, 0);
        var s = Create(new NightOptions { Mode = NightMode.Schedule });
        s.Toggle();
        Assert.True(s.IsNight);
        Assert.Equal("Turned on by hand", s.Current.Reason);

        At(20, 0);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(s.IsNight); // still by hand

        At(21, 0);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(s.IsNight);
        Assert.False(s.Current.Manual); // the schedule took over at 21:00

        At(23, 0);
        s.Toggle();
        Assert.False(s.IsNight);
        At(7, 0, day: 26);
        _time.Advance(TimeSpan.FromSeconds(30)); // next day 07:00: day anyway, override gone
        Assert.False(s.Current.Manual);
    }

    [Fact]
    public void Setting_the_automatic_value_clears_the_override()
    {
        At(12, 0);
        var s = Create(new NightOptions { Mode = NightMode.Schedule });
        s.Set(true);
        s.Set(false);
        Assert.False(s.Current.Manual);
    }

    private sealed class FakeWeather : IWeatherService
    {
        private WeatherState? _state;
        public event EventHandler<string>? Updated;
        public int RefreshMinutes => 15;
        public WeatherState? Get(string locationId) => locationId == "desk" ? _state : null;
        public void RefreshNow() { }

        public void Publish(params DailyWeather[] daily)
        {
            var current = new CurrentWeather(DateTimeOffset.UnixEpoch, 0, 0, 0, 0, WeatherCondition.Clear, true, 0, 0);
            _state = new WeatherState("desk", "Desk", new WeatherSnapshot(DateTimeOffset.UnixEpoch, false, current, [], daily),
                DateTimeOffset.UnixEpoch, null, true);
            Updated?.Invoke(this, "desk");
        }
    }
}
