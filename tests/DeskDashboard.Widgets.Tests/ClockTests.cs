using Avalonia;
using Avalonia.Headless.XUnit;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.Widgets;
using DeskDashboard.Widgets.Clock;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public class ClockFormatterTests
{
    private static readonly DateTimeOffset Morning = new(2026, 11, 24, 9, 5, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Evening = new(2026, 11, 24, 22, 42, 0, TimeSpan.Zero);

    [Fact]
    public void Twelve_hour_has_no_leading_zero_and_an_AM_PM()
    {
        Assert.Equal(new ClockText("9:05", "", "AM", "Tuesday, Nov 24"), ClockFormatter.Format(Morning, false, false, true, null));
        Assert.Equal(new ClockText("10:42", "", "PM", "Tuesday, Nov 24"), ClockFormatter.Format(Evening, false, false, true, null));
    }

    [Fact]
    public void Twenty_four_hour_has_a_leading_zero_and_no_AM_PM()
    {
        Assert.Equal(new ClockText("09:05", "", "", ""), ClockFormatter.Format(Morning, true, false, false, null));
        Assert.Equal("22:42", ClockFormatter.Format(Evening, true, false, false, null).Time);
    }

    [Fact]
    public void Seconds_are_separate_from_the_big_digits()
    {
        var text = ClockFormatter.Format(Morning, false, true, false, null);
        Assert.Equal(("9:05", "07"), (text.Time, text.Seconds));
    }

    [Fact]
    public void Uses_the_date_format_and_falls_back_when_it_is_invalid()
    {
        Assert.Equal("Tuesday, November 24", ClockFormatter.Format(Morning, false, false, true, "dddd, MMMM d").Date);
        Assert.Equal("2026-11-24", ClockFormatter.Format(Morning, false, false, true, "yyyy-MM-dd").Date);
        Assert.Equal("Tuesday, Nov 24", ClockFormatter.Format(Morning, false, false, true, "%").Date);
    }

    [Theory]
    [InlineData(15_250, false, 44_750)] // 10:42:15.250 → 10:43:00
    [InlineData(15_250, true, 750)]     // → 10:42:16
    [InlineData(0, false, 60_000)]      // exactly on the minute → the next one
    [InlineData(0, true, 1_000)]
    public void Delay_lands_on_the_next_boundary(int msIntoMinute, bool seconds, int expectedMs)
    {
        var now = new DateTimeOffset(2026, 11, 24, 10, 42, 0, TimeSpan.Zero).AddMilliseconds(msIntoMinute);
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), ClockFormatter.DelayToNextBoundary(now, seconds));
    }

    [Fact]
    public void Boundaries_are_the_same_in_a_zone_with_an_odd_offset()
    {
        // Nepal is UTC+5:45; minutes still start on whole UTC minutes.
        var now = new DateTimeOffset(2026, 11, 24, 16, 27, 30, TimeSpan.FromMinutes(345));
        Assert.Equal(TimeSpan.FromSeconds(30), ClockFormatter.DelayToNextBoundary(now, false));
    }

    [Fact]
    public void Finds_IANA_zones_and_rejects_unknown_ones()
    {
        Assert.NotNull(ClockFormatter.FindTimeZone("Europe/London"));
        Assert.Null(ClockFormatter.FindTimeZone("Nowhere/Atlantis"));
        Assert.Null(ClockFormatter.FindTimeZone(null));
    }
}

public class ClockWidgetViewModelTests
{
    [AvaloniaFact]
    public void Follows_the_global_clock_settings_and_updates_when_they_change()
    {
        var defaults = new TestMonitor<ClockSettings>(new ClockSettings { Format24h = false, DateFormat = "dddd, MMM d" });
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new FakeSync(), TimeAt(22, 42), defaults: defaults);
        Assert.Equal("10:42", vm.Time);
        Assert.True(vm.ShowAmPm);

        defaults.Set(new ClockSettings { Format24h = true, DateFormat = "yyyy-MM-dd" });
        Assert.Equal("22:42", vm.Time);
        Assert.False(vm.ShowAmPm);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", vm.Date);
    }

    [AvaloniaFact]
    public void An_instance_setting_overrides_the_global_one()
    {
        var defaults = new TestMonitor<ClockSettings>(new ClockSettings { Format24h = true });
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions { Format24h = false }, new FakeSync(), TimeAt(22, 42), defaults: defaults);
        Assert.Equal("10:42", vm.Time);
    }

    private sealed class TestMonitor<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        private readonly List<Action<T, string?>> _listeners = [];
        public T CurrentValue { get; private set; } = value;
        public T Get(string? name) => CurrentValue;
        public IDisposable OnChange(Action<T, string?> listener) { _listeners.Add(listener); return new Nothing(); }
        public void Set(T value) { CurrentValue = value; foreach (var l in _listeners) l(value, null); }
        private sealed class Nothing : IDisposable { public void Dispose() { } }
    }

    private sealed class FakeSync : ITimeSyncStatus
    {
        public bool IsSynchronized { get; set; } = true;

        public event EventHandler? Changed;

        public void Set(bool synced)
        {
            IsSynchronized = synced;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static FakeTimeProvider TimeAt(int hour, int minute, int second = 0, int ms = 0)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, hour, minute, second, ms, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        return time;
    }

    [AvaloniaFact]
    public void Shows_the_time_straight_away_and_is_ok()
    {
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new FakeSync(), TimeAt(10, 42, 15));
        Assert.Equal(("10:42", "AM", "Tuesday, Nov 24"), (vm.Time, vm.AmPm, vm.Date));
        Assert.Equal(WidgetStatus.Ok, vm.Status);
        Assert.False(vm.IsNotSynced);
    }

    [AvaloniaFact]
    public void Ticks_on_each_minute_and_rearms_itself()
    {
        var time = TimeAt(10, 42, 15, 250);
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new FakeSync(), time);

        time.Advance(TimeSpan.FromSeconds(44)); // 10:42:59.250: not yet
        Assert.Equal("10:42", vm.Time);
        time.Advance(TimeSpan.FromSeconds(1)); // past 10:43:00 (+15 ms slack)
        Assert.Equal("10:43", vm.Time);
        time.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal("10:46", vm.Time);
    }

    [AvaloniaFact]
    public void Tap_toggles_seconds_and_then_ticks_every_second()
    {
        var time = TimeAt(10, 42, 15);
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new FakeSync(), time);
        Assert.Equal("", vm.Seconds);

        vm.OnTap(new Point(10, 10));
        Assert.True(vm.ShowSeconds);
        Assert.Equal("15", vm.Seconds);
        time.Advance(TimeSpan.FromMilliseconds(1_020)); // the timer fires 15 ms after the boundary
        Assert.Equal("16", vm.Seconds);

        vm.OnTap(new Point(10, 10));
        Assert.False(vm.ShowSeconds);
        Assert.Equal("", vm.Seconds);
    }

    [AvaloniaFact]
    public void Tap_does_nothing_when_disabled()
    {
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions { TapTogglesSeconds = false }, new FakeSync(), TimeAt(10, 42));
        vm.OnTap(default);
        Assert.False(vm.ShowSeconds);
    }

    [AvaloniaFact]
    public void Uses_the_configured_time_zone_and_label()
    {
        // 10:42 UTC on 24 Nov is 10:42 GMT in London and 19:42 in Tokyo.
        var vm = new ClockWidgetViewModel(
            new ClockWidgetOptions { TimeZone = "Asia/Tokyo", Format24h = true, Label = "Tokyo" }, new FakeSync(), TimeAt(10, 42));
        Assert.Equal("19:42", vm.Time);
        Assert.Equal("TOKYO", vm.Label);
        Assert.True(vm.HasLabel);
        Assert.False(vm.ShowAmPm);
    }

    [AvaloniaFact]
    public void An_unknown_zone_falls_back_to_local_time_and_says_so()
    {
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions { TimeZone = "Nowhere/Atlantis" }, new FakeSync(), TimeAt(10, 42));
        Assert.Equal("10:42", vm.Time);
        Assert.Contains("UNKNOWN ZONE", vm.Label);
    }

    [AvaloniaFact]
    public void Shows_not_synced_until_NTP_syncs_then_redraws_with_the_jumped_time()
    {
        var sync = new FakeSync { IsSynchronized = false };
        var time = TimeAt(0, 0, 5); // a Pi with no RTC boots with a wrong clock
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), sync, time);
        Assert.True(vm.IsNotSynced);

        time.AdjustTime(new DateTimeOffset(2026, 11, 24, 10, 42, 30, TimeSpan.Zero)); // NTP jumps the clock
        sync.Set(true);
        Assert.False(vm.IsNotSynced);
        Assert.Equal("10:42", vm.Time);

        time.Advance(TimeSpan.FromSeconds(31)); // re-aligned to the new clock
        Assert.Equal("10:43", vm.Time);
    }

    [AvaloniaFact]
    public async Task Stops_ticking_after_dispose()
    {
        var sync = new FakeSync();
        var time = TimeAt(10, 42);
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), sync, time);
        await vm.DisposeAsync();

        time.Advance(TimeSpan.FromMinutes(5));
        sync.Set(false);
        Assert.Equal("10:42", vm.Time);
        Assert.False(vm.IsNotSynced);
    }
}
