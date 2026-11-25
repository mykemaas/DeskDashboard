using DeskDashboard.Core.Diagnostics;

namespace DeskDashboard.Core.Tests;

public sealed class WatchdogTests
{
    private sealed class Notifier : IWatchdogNotifier
    {
        public int Pings;
        public bool Enabled { get; init; } = true;
        public TimeSpan Interval => TimeSpan.FromSeconds(10);
        public void Ping() => Pings++;
    }

    private sealed class Probe(Func<string?> result) : ILivenessProbe
    {
        public Task<string?> CheckAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult(result());
    }

    private sealed class Throws : ILivenessProbe
    {
        public Task<string?> CheckAsync(TimeSpan timeout, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task Pings_only_when_every_probe_passes()
    {
        var n = new Notifier();
        string? render = null;
        var w = new WatchdogService(n, [new Probe(() => null), new Probe(() => render)]);

        Assert.Empty(await w.CheckAsync(default));
        Assert.Equal(1, n.Pings);

        render = "no frame rendered within 5 s";
        Assert.Equal(["no frame rendered within 5 s"], await w.CheckAsync(default));
        Assert.Equal(1, n.Pings);
    }

    [Fact]
    public async Task A_probe_that_throws_counts_as_failing()
    {
        var n = new Notifier();
        var failures = await new WatchdogService(n, [new Throws()]).CheckAsync(default);
        Assert.Contains("boom", Assert.Single(failures));
        Assert.Equal(0, n.Pings);
    }

    [Fact]
    public async Task Does_nothing_when_not_watched()
    {
        var n = new Notifier { Enabled = false };
        using var w = new WatchdogService(n, [new Probe(() => null)]);
        await w.StartAsync(default);
        await Task.Delay(50);
        await w.StopAsync(default);
        Assert.Equal(0, n.Pings);
    }
}
