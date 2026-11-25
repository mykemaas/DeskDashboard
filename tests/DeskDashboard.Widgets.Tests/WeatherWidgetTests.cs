using Avalonia.Headless.XUnit;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Weather;
using DeskDashboard.Core.Widgets;
using DeskDashboard.Widgets.Clock;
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

public class WeatherDetailTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, "12a")]
    [InlineData(1, "1a")]
    [InlineData(11, "11a")]
    [InlineData(12, "12p")]
    [InlineData(14, "2p")]
    [InlineData(23, "11p")]
    public void Compact_hour_labels(int hour, string expected) =>
        Assert.Equal(expected, WeatherDetailViewModel.HourLabel(new DateTimeOffset(2026, 11, 25, hour, 0, 0, TimeSpan.Zero)));

    [AvaloniaFact]
    public void Starts_the_24_hours_at_the_current_hour_and_scales_the_week()
    {
        var offset = TimeSpan.FromHours(-5);
        var now = new DateTimeOffset(2026, 11, 25, 10, 45, 0, offset);
        var hourly = Enumerable.Range(0, 48)
            .Select(i => new HourlyWeather(new DateTimeOffset(2026, 11, 25, 0, 0, 0, offset).AddHours(i), 50 + i % 10, i % 4 * 25, 3, WeatherCondition.Overcast))
            .ToList();
        DailyWeather Day(int i, double hi, double lo) =>
            new(new DateOnly(2026, 11, 25 + i), hi, lo, i == 1 ? 80 : 10, 3, WeatherCondition.Overcast, now.AddDays(i).Date.AddHours(7), now.AddDays(i).Date.AddHours(17));
        var s = new WeatherSnapshot(Now, false,
            new CurrentWeather(now, 55, 52, 60, 3, WeatherCondition.Overcast, true, 4, 90),
            hourly,
            [Day(0, 60, 40), Day(1, 70, 50), Day(2, 65, 45)]);

        var vm = new WeatherDetailViewModel(s, "Home", Now.AddMinutes(-4), new FakeTimeProvider(Now));

        Assert.Equal(24, vm.Hours.Count);
        Assert.Equal(10, vm.Hours[0].Time.Hour); // 10:45 → the 10:00 hour
        Assert.Equal("10a", vm.Hours[0].Label);
        Assert.Equal("Overcast · Home", vm.Title);
        Assert.Equal("4 mph E", vm.Wind);
        Assert.Equal("Updated 4 min ago · Open-Meteo", vm.Updated);

        Assert.Equal(["Today", "Thu", "Fri"], vm.Week.Select(d => d.Day));
        Assert.True(vm.Week[0].IsToday);
        // Week range is 40–70: Thursday's 70 is the top (0), Today's 40 the bottom (1).
        Assert.Equal(0, vm.Week[1].BarTop, 3);
        Assert.Equal(1, vm.Week[0].BarBottom, 3);
        Assert.Equal("80%", vm.Week[1].Rain);
        Assert.Null(vm.Week[0].Rain);
    }

    [AvaloniaFact]
    public void The_tile_opens_a_detail_only_once_it_has_data()
    {
        var weather = new FakeWeatherService(new WeatherState("desk", "Home", null, null, null, true));
        var tile = new WeatherWidgetViewModel(new WeatherWidgetOptions(), weather, new FakeTimeProvider(Now));
        Assert.False(tile.HasDetailView);
        Assert.Null(tile.CreateDetailViewModel());
    }

    private sealed class FakeWeatherService(WeatherState state) : IWeatherService
    {
        public event EventHandler<string>? Updated { add { } remove { } }
        public int RefreshMinutes => 15;
        public WeatherState? Get(string locationId) => state;
        public void RefreshNow() { }
    }
}

public class OverlayServiceTests
{
    private sealed class Probe : WidgetViewModel
    {
        public bool Disposed { get; private set; }
        public override ValueTask DisposeAsync() { Disposed = true; return base.DisposeAsync(); }
    }

    [Fact]
    public void One_overlay_at_a_time_and_closed_ones_are_disposed()
    {
        var overlay = new OverlayService();
        var changes = 0;
        overlay.Changed += (_, _) => changes++;
        var first = new Probe();
        var second = new Probe();

        overlay.Show(first);
        Assert.Same(first, overlay.Current);

        overlay.Show(second);
        Assert.Same(second, overlay.Current);
        Assert.True(first.Disposed);

        overlay.Close();
        Assert.Null(overlay.Current);
        Assert.True(second.Disposed);

        overlay.Close(); // closing nothing does nothing
        Assert.Equal(3, changes);
    }
}

public class InfoSheetTests
{
    private static readonly SystemSnapshot Pi = new(
        "deskdash", "192.168.1.132", "0.1.0", TimeSpan.FromMinutes(5), TimeSpan.FromHours(30.5), 52.4,
        new ThrottleState(0x0), -58, true);

    [AvaloniaFact]
    public void Shows_the_admin_address_and_status()
    {
        var vm = new InfoSheetViewModel(Pi, null, new FakeTimeProvider());

        Assert.Equal("http://192.168.1.132/", vm.AdminUrl);
        Assert.Equal("deskdash.local", vm.HostName);
        Assert.Equal("http://192.168.1.132", vm.Address);
        Assert.Equal("1 d 6 h", vm.Uptime);
        Assert.Equal("52 °C · not throttled", vm.CpuTemp);
        Assert.Equal("-58 dBm", vm.Wifi);
        Assert.Equal("NTP synced", vm.TimeSync);
    }

    [AvaloniaFact]
    public void Restart_needs_a_second_tap_within_3_seconds()
    {
        var time = new FakeTimeProvider();
        var app = new CountingAppControl();
        var vm = new InfoSheetViewModel(Pi, app, time);

        vm.RestartCommand.Execute(null);
        Assert.True(vm.IsRestartArmed);
        Assert.Equal(0, app.Restarts);

        time.Advance(TimeSpan.FromSeconds(3.1)); // too slow: disarms
        Assert.False(vm.IsRestartArmed);
        Assert.Equal("Restart dashboard", vm.RestartLabel);

        vm.RestartCommand.Execute(null);
        vm.RestartCommand.Execute(null);
        Assert.Equal(1, app.Restarts);
        Assert.Equal("Restarting…", vm.RestartLabel);
    }

    [Fact]
    public void The_QR_code_encodes_the_URL_with_a_quiet_zone()
    {
        var m = QrCode.Encode("http://192.168.1.132/")!;
        var n = m.GetLength(0);
        Assert.InRange(n, 21 + 8, 33 + 8); // version 1–3 plus 4 modules of quiet zone on each side
        for (var i = 0; i < n; i++)
            Assert.False(m[i, 0] || m[0, i]); // quiet zone is white
        Assert.True(m[4, 4]); // top-left finder pattern starts right after the quiet zone
        Assert.Null(QrCode.Encode(""));
    }

    [Theory]
    [InlineData(0.5, "0 min")]
    [InlineData(12, "12 min")]
    [InlineData(252, "4 h 12 min")]
    [InlineData(8880, "6 d 4 h")]
    public void Uptime_text(double minutes, string expected) =>
        Assert.Equal(expected, InfoSheetViewModel.FormatUptime(TimeSpan.FromMinutes(minutes)));

    [Theory]
    [InlineData("throttled=0x0", "not throttled")]
    [InlineData("throttled=0xe0008", "throttled now")]
    [InlineData("throttled=0x80000", "throttled since boot")]
    [InlineData("throttled=0x50005", "under-voltage now")]
    [InlineData("throttled=0x10000", "under-voltage since boot")]
    public void Decodes_get_throttled(string output, string summary) =>
        Assert.Equal(summary, ThrottleState.Parse(output)!.Summary);

    [Fact]
    public void Reads_the_Wi_Fi_signal_from_proc_net_wireless()
    {
        const string proc = """
            Inter-| sta-|   Quality        |   Discarded packets               | Missed | WE
             face | tus | link level noise |  nwid  crypt   frag  retry   misc | beacon | 22
             wlan0: 0000   52.  -58.  -256        0      0      0      0     12        0
            """;
        Assert.Equal(-58, SystemStatus.WifiSignal(proc));
        Assert.Null(SystemStatus.WifiSignal("no wireless here"));
    }

    private sealed class CountingAppControl : IAppControl
    {
        public int Restarts { get; private set; }
        public void RestartApp() => Restarts++;
    }
}
