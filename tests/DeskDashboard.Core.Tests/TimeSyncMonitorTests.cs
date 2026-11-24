using DeskDashboard.Core.Time;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Tests;

public class TimeSyncMonitorTests
{
    private sealed class ScriptedProbe(params bool?[] answers) : ITimeSyncProbe
    {
        private int _i;

        public Task<bool?> IsSynchronizedAsync(CancellationToken ct) =>
            Task.FromResult(answers[Math.Min(_i++, answers.Length - 1)]);
    }

    [Fact]
    public async Task Raises_Changed_only_when_the_state_changes()
    {
        var monitor = new TimeSyncMonitor(new ScriptedProbe(false, true, true, null, false), NullLogger<TimeSyncMonitor>.Instance);
        var changes = new List<bool>();
        monitor.Changed += (_, _) => changes.Add(monitor.IsSynchronized);

        for (int i = 0; i < 5; i++)
            await monitor.CheckAsync(CancellationToken.None);

        // Starts unsynced; false → no change; true → change; true → none; null (unknown) → ignored; false → change.
        Assert.Equal([true, false], changes);
    }
}
