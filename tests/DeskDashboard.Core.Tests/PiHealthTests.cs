using DeskDashboard.Core.Diagnostics;

namespace DeskDashboard.Core.Tests;

public sealed class PiHealthTests
{
    private static SystemSnapshot Snap(double? temp, int? throttle) =>
        new("deskdash", "192.168.1.132", "1.0", TimeSpan.Zero, null, temp, throttle is { } t ? new ThrottleState(t) : null, null, true);

    [Theory]
    [InlineData(55.0, 0x0, PiHealthLevel.Ok, "")]
    [InlineData(55.0, 0x50000, PiHealthLevel.Ok, "")]          // only "since boot" flags: not on the badge
    [InlineData(55.0, 0x1, PiHealthLevel.Danger, "UNDER-VOLTAGE")]
    [InlineData(82.4, 0x0, PiHealthLevel.Danger, "HOT 82 °C")]
    [InlineData(70.0, 0x8, PiHealthLevel.Warn, "THROTTLED")]   // soft temperature limit
    [InlineData(82.0, 0x1, PiHealthLevel.Danger, "UNDER-VOLTAGE")] // under-voltage wins
    public void Badge_shows_only_what_is_wrong_now(double temp, int throttle, PiHealthLevel level, string badge)
    {
        var h = PiHealth.From(Snap(temp, throttle));
        Assert.Equal(level, h.Level);
        Assert.Equal(badge, h.Badge);
    }

    [Fact]
    public void Unknown_readings_are_fine() => Assert.Equal(PiHealth.Ok, PiHealth.From(Snap(null, null)));

    [Fact]
    public void Monitor_raises_changed_only_on_a_change()
    {
        var status = new FakeStatus { Snapshot = Snap(50, 0) };
        var monitor = new PiHealthMonitor(status);
        var changes = new List<PiHealth>();
        monitor.Changed += (_, h) => changes.Add(h);
        monitor.Check();
        status.Snapshot = Snap(85, 0);
        monitor.Check();
        monitor.Check();
        status.Snapshot = Snap(50, 0);
        monitor.Check();
        Assert.Equal([PiHealthLevel.Danger, PiHealthLevel.Ok], changes.Select(c => c.Level));
    }

    private sealed class FakeStatus : ISystemStatus
    {
        public SystemSnapshot Snapshot { get; set; } = null!;
        public SystemSnapshot Read() => Snapshot;
    }
}
