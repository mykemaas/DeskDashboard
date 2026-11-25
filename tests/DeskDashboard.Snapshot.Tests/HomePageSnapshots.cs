using Avalonia.Headless.XUnit;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.Weather;
using DeskDashboard.Widgets.Clock;
using DeskDashboard.Widgets.Kvm;
using DeskDashboard.Widgets.Weather;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Snapshot.Tests;

/// <summary>The Home page's widgets at their panel widths (Clock 400, Weather 672, KVM 360), day and night.</summary>
public sealed class HomePageSnapshots
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-5);
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 14, 32, 0, Offset);

    private static FakeTimeProvider Time()
    {
        var t = new FakeTimeProvider(Now.ToUniversalTime());
        t.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test-5", Offset, "Test-5", "Test-5"));
        return t;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clock(bool night)
    {
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new Synced(), Time());
        Snapshot.Match($"clock-{(night ? "night" : "day")}", vm, 400, night);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Weather(bool night)
    {
        var vm = new WeatherWidgetViewModel(new WeatherWidgetOptions(), new FixedWeather(), Time());
        Snapshot.Match($"weather-{(night ? "night" : "day")}", vm, 672, night);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Kvm(bool night)
    {
        var state = new KvmStateDto("home", SelectionConfidence.Confirmed, null,
            [Machine("home", "Home", 1, MachinePowerState.Awake, true), Machine("work", "Work", 2, MachinePowerState.Asleep, false)], Now);
        var vm = new KvmWidgetViewModel(new KvmWidgetOptions(), new FixedKvm(state), time: Time());
        Snapshot.Match($"kvm-{(night ? "night" : "day")}", vm, 360, night, Core.Widgets.WidgetChrome.None);
    }

    private static MachineStateDto Machine(string id, string name, int port, MachinePowerState power, bool input) =>
        new(id, name, port == 1 ? "#4FC3F7" : "#FFB74D", port, power != MachinePowerState.Offline, power, input, input,
            Now.AddSeconds(-4), ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub);

    private sealed class Synced : ITimeSyncStatus
    {
        public bool IsSynchronized => true;
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class FixedKvm(KvmStateDto s) : IKvmState
    {
        public KvmStateDto Current { get; } = s;
        public event EventHandler<KvmStateDto>? Changed { add { } remove { } }
    }

    private sealed class FixedWeather : IWeatherService
    {
        public event EventHandler<string>? Updated { add { } remove { } }
        public int RefreshMinutes => 15;
        public void RefreshNow() { }

        public WeatherState? Get(string locationId)
        {
            var t = new DateTimeOffset(2026, 11, 25, 7, 0, 0, Offset);
            DailyWeather Day(int i, double hi, double lo, int pop, int c) =>
                new(DateOnly.FromDateTime(t.Date.AddDays(i)), hi, lo, pop, c, WmoCodes.ToCondition(c), t.AddDays(i), t.AddDays(i).AddHours(10));
            var snapshot = new WeatherSnapshot(Now.AddMinutes(-5), false,
                new CurrentWeather(t, 64, 62, 41, 2, WmoCodes.ToCondition(2), true, 12, 270),
                [new HourlyWeather(t, 64, 20, 2, WmoCodes.ToCondition(2))],
                [Day(0, 66, 52, 20, 2), Day(1, 58, 49, 80, 61), Day(2, 61, 45, 10, 3), Day(3, 63, 44, 0, 0)]);
            return new WeatherState(locationId, "Home", snapshot, Now.AddMinutes(-5), null, true);
        }
    }
}
