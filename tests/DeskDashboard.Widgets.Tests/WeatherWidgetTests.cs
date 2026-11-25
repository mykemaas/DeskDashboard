using Avalonia.Headless.XUnit;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Weather;
using DeskDashboard.Core.Widgets;
using DeskDashboard.Widgets.Weather;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public class WeatherWidgetTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [AvaloniaFact]
    public void Shows_the_current_weather()
    {
        var weather = new FakeWeather(Configured(Snapshot(temp: 71.6, code: 2, isDay: true, wind: 6.4, windDir: 315)));
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));

        Assert.Equal(WidgetStatus.Ok, vm.Status);
        Assert.Equal("72", vm.Temperature);
        Assert.Equal("°F", vm.Unit);
        Assert.Equal("Partly cloudy", vm.Condition);
        Assert.Equal("IconWxPartlyDay", vm.IconKey);
        Assert.Equal("CloudBrush", vm.TintKey);
        Assert.Equal("H 78°  ·  L 61°", vm.HighLow);
        Assert.Equal("Feels 70°", vm.FeelsLike);
        Assert.Equal("6 mph NW", vm.Wind);
        Assert.Equal("40%", vm.Rain);
        Assert.Equal("Humidity 41%", vm.Humidity);
        Assert.Equal(Now.AddMinutes(-5), vm.LastUpdated);
    }

    [AvaloniaFact]
    public void The_strip_shows_the_next_three_days_with_rain_only_from_30_percent()
    {
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), new FakeWeather(Configured(Snapshot())), new FakeTimeProvider(Now));

        Assert.Equal(3, vm.Days.Count);
        Assert.Equal(new WeatherDayChip("Thu", "IconWxRain", "RainBrush", "80%", "66°", "55°"), vm.Days[0]);
        Assert.Null(vm.Days[1].Rain); // 10 %
        Assert.Equal("IconWxSun", vm.Days[2].IconKey); // day icons in the strip, even at night
    }

    [AvaloniaFact]
    public void Goes_stale_after_twice_the_refresh_interval_without_a_new_update()
    {
        var time = new FakeTimeProvider(Now);
        var weather = new FakeWeather(Configured(Snapshot()));
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, time);
        Assert.Equal(WidgetStatus.Ok, vm.Status);

        time.Advance(TimeSpan.FromMinutes(26)); // last success now 31 min ago, refresh is 15
        Assert.Equal(WidgetStatus.Stale, vm.Status);

        weather.Set(Configured(Snapshot()) with { LastSuccess = time.GetUtcNow() });
        Assert.Equal(WidgetStatus.Ok, vm.Status);
    }

    [AvaloniaFact]
    public void Loading_until_the_first_data()
    {
        var weather = new FakeWeather(new WeatherState("desk", "Home", null, null, null, true));
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));

        Assert.Equal(WidgetStatus.Loading, vm.Status);
        Assert.Equal("Loading weather…", vm.LoadingCaption);

        weather.Set(Configured(Snapshot()));
        Assert.Equal(WidgetStatus.Ok, vm.Status);
    }

    [AvaloniaFact]
    public void An_error_with_no_data_shows_the_reason()
    {
        var weather = new FakeWeather(new WeatherState("desk", "Home", null, null, "Open-Meteo timed out", true));
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));

        Assert.Equal(WidgetStatus.Error, vm.Status);
        Assert.Equal("Weather unavailable", vm.ErrorTitle);
        Assert.Equal("Open-Meteo timed out. Retrying.", vm.ErrorMessage);
    }

    [AvaloniaFact]
    public void A_location_that_is_not_set_up_points_to_the_admin_site()
    {
        var weather = new FakeWeather(new WeatherState("desk", "Home", null, null, "Set the location in the admin site", false));
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));

        Assert.Equal(WidgetStatus.Error, vm.Status);
        Assert.Equal("Weather not set up", vm.ErrorTitle);
        Assert.Equal("Set the location in the admin site.", vm.ErrorMessage);
    }

    [AvaloniaFact]
    public void A_failed_refresh_with_old_data_keeps_showing_the_data()
    {
        var weather = new FakeWeather(Configured(Snapshot()) with { LastError = "network is unreachable" });
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));

        Assert.Equal(WidgetStatus.Ok, vm.Status); // only 5 min old: not stale yet, so no badge
        Assert.Equal("72", vm.Temperature);
    }

    [Theory]
    [InlineData(0, "N")]
    [InlineData(22, "N")]
    [InlineData(23, "NE")]
    [InlineData(180, "S")]
    [InlineData(315, "NW")]
    [InlineData(359, "N")]
    [InlineData(-90, "W")]
    public void Wind_direction_as_a_compass_point(int degrees, string expected) =>
        Assert.Equal(expected, WeatherWidgetViewModel.Compass(degrees));

    [Theory]
    [InlineData(0, "Updated just now")]
    [InlineData(47, "Updated 47 min ago")]
    [InlineData(180, "Updated 3 h ago")]
    [InlineData(1500, "Updated 1 day ago")]
    [InlineData(3000, "Updated 2 days ago")]
    public void Stale_badge_text(int minutesAgo, string expected) =>
        Assert.Equal(expected, WidgetHost.FormatAge(Now.AddMinutes(-minutesAgo), Now));

    // ---------------------------------------------------------------- helpers

    private static WeatherState Configured(WeatherSnapshot s) => new("desk", "Home", s, Now.AddMinutes(-5), null, true);

    private static WeatherSnapshot Snapshot(double temp = 71.6, int code = 2, bool isDay = true, double wind = 6.4, int windDir = 315)
    {
        var offset = TimeSpan.FromHours(-5);
        var t = new DateTimeOffset(2026, 11, 25, 7, 0, 0, offset);
        DailyWeather Day(int i, double hi, double lo, int pop, int c) =>
            new(DateOnly.FromDateTime(t.Date.AddDays(i)), hi, lo, pop, c, WmoCodes.ToCondition(c), t.AddDays(i), t.AddDays(i).AddHours(10));
        return new WeatherSnapshot(
            Now.AddMinutes(-5),
            false,
            new CurrentWeather(t, temp, 70, 41, code, WmoCodes.ToCondition(code), isDay, wind, windDir),
            [new HourlyWeather(t, temp, 20, code, WmoCodes.ToCondition(code))],
            [Day(0, 78, 61, 40, code), Day(1, 66, 55, 80, 61), Day(2, 70, 52, 10, 3), Day(3, 72, 50, 0, 0)]);
    }

    private sealed class FakeWeather(WeatherState state) : IWeatherService
    {
        private WeatherState _state = state;

        public event EventHandler<string>? Updated;

        public int RefreshMinutes => 15;

        public WeatherState? Get(string locationId) => locationId == _state.LocationId ? _state : null;

        public void RefreshNow() { }

        public void Set(WeatherState state)
        {
            _state = state;
            Updated?.Invoke(this, state.LocationId);
        }
    }
}
