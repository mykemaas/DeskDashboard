using DeskDashboard.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class AgentCoreTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero));
    private readonly FakeDetector _detector = new();
    private readonly FakeSink _sink = new();
    private readonly AgentCore _core;

    public AgentCoreTests()
    {
        var options = new AgentOptions
        {
            MachineId = "home", DisplayName = "Home", DashboardUrl = "http://pi", Token = "t",
            HeartbeatSeconds = 15, PollSeconds = 5, DebounceMilliseconds = 1000,
        };
        _core = new AgentCore(options, _detector, _sink, _time);
    }

    public async ValueTask DisposeAsync() => await _core.DisposeAsync();

    private IReadOnlyList<ReportReason> Reasons => _sink.Sent.Select(r => r.Reason).ToList();

    /// <summary>Advances fake time, letting the thread-pool work it triggers finish.</summary>
    private async Task Advance(TimeSpan by)
    {
        var step = TimeSpan.FromMilliseconds(100);
        for (var t = TimeSpan.Zero; t < by; t += step)
        {
            _time.Advance(step);
            await Task.Delay(2);
        }
        await Task.Delay(20);
    }

    [Fact]
    public async Task Startup_detects_and_reports_the_whole_state()
    {
        _detector.Present = true;
        await _core.StartAsync();

        var r = Assert.Single(_sink.Sent);
        Assert.Equal(ReportReason.Startup, r.Reason);
        Assert.Equal("home", r.MachineId);
        Assert.True(r.KeyboardPresent && r.MousePresent && r.DisplayOn);
        Assert.False(string.IsNullOrEmpty(r.AgentVersion));
    }

    [Fact]
    public async Task A_burst_of_device_notifications_gives_one_change_after_the_debounce()
    {
        await _core.StartAsync();
        _detector.Present = true;

        _core.OnDevicesChanged();
        await Advance(TimeSpan.FromMilliseconds(400));
        _core.OnDevicesChanged(); // the second notification of the burst restarts the debounce
        await Advance(TimeSpan.FromMilliseconds(900));
        Assert.Equal([ReportReason.Startup], Reasons);

        await Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal([ReportReason.Startup, ReportReason.Change], Reasons);
        Assert.True(_sink.Sent[^1].KeyboardPresent);
    }

    [Fact]
    public async Task Notifications_without_a_presence_change_send_nothing()
    {
        await _core.StartAsync();
        _core.OnDevicesChanged(); // a gamepad, say
        await Advance(TimeSpan.FromSeconds(2));

        Assert.Equal([ReportReason.Startup], Reasons);
    }

    [Fact]
    public async Task The_poll_catches_a_missed_notification()
    {
        await _core.StartAsync();
        _detector.Present = true;
        await Advance(TimeSpan.FromSeconds(5.2));

        Assert.Equal([ReportReason.Startup, ReportReason.Change], Reasons);
    }

    [Fact]
    public async Task Heartbeat_every_15_seconds()
    {
        await _core.StartAsync();
        await Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(2, Reasons.Count(r => r == ReportReason.Heartbeat));
    }

    [Fact]
    public async Task Display_off_and_on_are_reported_once_each()
    {
        await _core.StartAsync();
        await _core.OnDisplayChangedAsync(false);
        await _core.OnDisplayChangedAsync(false);
        await _core.OnDisplayChangedAsync(true);

        Assert.Equal([ReportReason.Startup, ReportReason.DisplayOff, ReportReason.DisplayOn], Reasons);
        Assert.False(_sink.Sent[1].DisplayOn);
    }

    [Fact]
    public async Task Suspend_resume_and_shutdown()
    {
        await _core.StartAsync();
        await _core.OnSuspendAsync(CancellationToken.None);
        _detector.Present = true; // switched while asleep
        await _core.OnResumeAsync();
        await _core.OnShutdownAsync(CancellationToken.None);

        Assert.Equal([ReportReason.Startup, ReportReason.Suspend, ReportReason.Resume, ReportReason.Shutdown], Reasons);
        Assert.True(_sink.Sent[2].KeyboardPresent);
    }

    [Fact]
    public async Task Failed_reports_retry_with_the_newest_state_only()
    {
        _sink.Fail = true;
        await _core.StartAsync();
        _detector.Present = true;
        _core.OnDevicesChanged();
        await Advance(TimeSpan.FromSeconds(1.2));
        Assert.True(_core.Unsent);
        Assert.Empty(_sink.Sent);

        _sink.Fail = false;
        await Advance(TimeSpan.FromSeconds(5));

        Assert.False(_core.Unsent);
        Assert.Contains(_sink.Sent, r => r.Reason == ReportReason.Change && r.KeyboardPresent);
        Assert.DoesNotContain(_sink.Sent, r => r.Reason == ReportReason.Startup); // superseded, not queued
    }

    [Fact]
    public async Task Exceptions_from_the_sink_count_as_failures()
    {
        _sink.Throw = true;
        await _core.StartAsync();

        Assert.True(_core.Unsent);
        Assert.Null(_core.LastSent);
    }

    [Fact]
    public async Task Input_arriving_raises_the_event_once_and_leaving_does_not()
    {
        var arrived = 0;
        _core.InputArrived += (_, _) => Interlocked.Increment(ref arrived);
        await _core.StartAsync();

        _detector.Present = true;
        _core.OnDevicesChanged();
        await Advance(TimeSpan.FromSeconds(1.2));
        Assert.Equal(1, arrived);

        _detector.Present = false;
        _core.OnDevicesChanged();
        await Advance(TimeSpan.FromSeconds(1.2));
        Assert.Equal(1, arrived);

        _detector.Present = true; // back while asleep
        await _core.OnResumeAsync();
        Assert.Equal(2, arrived);
    }

    [Fact]
    public async Task Nothing_is_sent_before_startup()
    {
        _core.OnDevicesChanged();
        await _core.OnDisplayChangedAsync(false);
        await _core.OnSuspendAsync(CancellationToken.None);
        await Advance(TimeSpan.FromSeconds(2));

        Assert.Empty(_sink.Sent);
    }

    private sealed class FakeDetector : IPresenceDetector
    {
        public bool Present { get; set; }

        public Task<Presence> DetectAsync(CancellationToken ct) =>
            Task.FromResult(new Presence(Present, Present, Present ? ["Hub 05E3:0610"] : []));
    }

    private sealed class FakeSink : IReportSink
    {
        private readonly Lock _gate = new();
        private readonly List<KvmReport> _sent = [];
        public bool Fail { get; set; }
        public bool Throw { get; set; }

        public List<KvmReport> Sent { get { lock (_gate) return [.. _sent]; } }

        public Task<bool> SendAsync(KvmReport report, CancellationToken ct)
        {
            if (Throw) throw new HttpRequestException("Pi unreachable");
            if (Fail) return Task.FromResult(false);
            lock (_gate) _sent.Add(report);
            return Task.FromResult(true);
        }
    }
}
