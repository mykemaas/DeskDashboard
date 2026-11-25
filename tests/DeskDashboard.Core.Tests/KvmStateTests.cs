using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class KvmStateTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero));
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "dd-kvm-" + Guid.NewGuid().ToString("N"));
    private readonly List<KvmStateService> _services = [];

    private static KvmOptions Options() => new()
    {
        StaleAfterSeconds = 45,
        Machines =
        [
            new KvmMachine { Id = "home", DisplayName = "Home", Accent = "#4FC3F7", Port = 1 },
            new KvmMachine { Id = "work", DisplayName = "Work", Accent = "#FFB74D", Port = 2 },
        ],
    };

    private KvmStateService Create(KvmOptions? options = null, bool persist = false)
    {
        var service = new KvmStateService(new TestOptionsMonitor<KvmOptions>(options ?? Options()),
            persist ? Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataDir = _dataDir }) : null,
            time: _time);
        _services.Add(service);
        return service;
    }

    private KvmReport Report(string id, bool input, ReportReason reason = ReportReason.Heartbeat, bool displayOn = true) =>
        new(id, id, input, input, displayOn, _time.GetUtcNow(), reason, "0.1.0");

    private static MachineStateDto M(KvmStateDto s, string id) => s.Machines.Single(m => m.Id == id);

    public void Dispose()
    {
        foreach (var s in _services) s.Dispose();
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    // ---- Selection -------------------------------------------------------------------------------------------

    [Fact]
    public void Nothing_reported_is_unknown_and_everything_offline()
    {
        var s = Create().Current;

        Assert.Null(s.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Unknown, s.Confidence);
        Assert.All(s.Machines, m => Assert.Equal(MachinePowerState.Offline, m.Power));
        Assert.Equal(["home", "work"], s.Machines.Select(m => m.Id));
    }

    [Fact]
    public void One_PC_with_input_is_confirmed()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: true, ReportReason.Startup), AgentConnection.Http);
        kvm.Accept(Report("work", input: false, ReportReason.Startup), AgentConnection.Http);

        Assert.Equal("home", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Confirmed, kvm.Current.Confidence);
    }

    [Fact]
    public void Only_the_selected_PC_reporting_is_enough_to_confirm()
    {
        var kvm = Create();
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);

        Assert.Equal("work", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Confirmed, kvm.Current.Confidence);
    }

    [Fact]
    public void Both_with_input_is_ambiguous_and_the_most_recent_change_wins()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: true, ReportReason.Change), AgentConnection.Hub);
        _time.Advance(TimeSpan.FromSeconds(2));
        kvm.Accept(Report("work", input: true, ReportReason.Change), AgentConnection.Hub);

        Assert.Equal("work", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Ambiguous, kvm.Current.Confidence);

        // A heartbeat from Home doesn't count as a newer change.
        _time.Advance(TimeSpan.FromSeconds(2));
        kvm.Accept(Report("home", input: true), AgentConnection.Hub);
        Assert.Equal("work", kvm.Current.SelectedMachineId);
    }

    [Fact]
    public void Absent_on_one_and_the_other_offline_infers_the_offline_PC()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: false), AgentConnection.Hub);

        Assert.Equal("work", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Inferred, kvm.Current.Confidence);
    }

    [Fact]
    public void Absent_on_both_is_unknown_but_keeps_the_last_known_PC()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: true), AgentConnection.Hub);
        kvm.Accept(Report("work", input: false), AgentConnection.Hub);
        kvm.Accept(Report("home", input: false, ReportReason.Change), AgentConnection.Hub);

        Assert.Equal(SelectionConfidence.Unknown, kvm.Current.Confidence);
        Assert.Equal("home", kvm.Current.SelectedMachineId);
    }

    [Fact]
    public void A_switch_moves_the_confirmed_selection()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: true), AgentConnection.Hub);
        kvm.Accept(Report("work", input: false), AgentConnection.Hub);

        kvm.Accept(Report("home", input: false, ReportReason.Change), AgentConnection.Hub);
        kvm.Accept(Report("work", input: true, ReportReason.Change), AgentConnection.Hub);

        Assert.Equal("work", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Confirmed, kvm.Current.Confidence);
    }

    // ---- Power ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ReportReason.Startup, true, MachinePowerState.Awake)]
    [InlineData(ReportReason.Heartbeat, true, MachinePowerState.Awake)]
    [InlineData(ReportReason.DisplayOff, false, MachinePowerState.DisplayOff)]
    [InlineData(ReportReason.Heartbeat, false, MachinePowerState.DisplayOff)]
    [InlineData(ReportReason.DisplayOn, true, MachinePowerState.Awake)]
    [InlineData(ReportReason.Resume, true, MachinePowerState.Awake)]
    [InlineData(ReportReason.Suspend, true, MachinePowerState.Asleep)]
    [InlineData(ReportReason.Shutdown, true, MachinePowerState.Offline)]
    public void Power_state_follows_the_report(ReportReason reason, bool displayOn, MachinePowerState expected)
    {
        var kvm = Create();
        kvm.Accept(Report("work", input: false, reason, displayOn), AgentConnection.Hub);

        Assert.Equal(expected, M(kvm.Current, "work").Power);
    }

    [Fact]
    public void No_report_for_the_stale_time_is_offline()
    {
        var kvm = Create();
        kvm.Accept(Report("work", input: true), AgentConnection.Http);

        _time.Advance(TimeSpan.FromSeconds(44));
        Assert.True(M(kvm.Current, "work").Online);

        _time.Advance(TimeSpan.FromSeconds(6)); // the 5 s tick re-evaluates
        var work = M(kvm.Current, "work");
        Assert.False(work.Online);
        Assert.Equal(MachinePowerState.Offline, work.Power);
        Assert.False(work.KeyboardPresent);
        Assert.Equal(AgentConnection.None, work.Connection);
    }

    [Fact]
    public void Suspended_PC_stays_asleep_while_silent_and_wakes_on_its_next_report()
    {
        var kvm = Create();
        kvm.Accept(Report("home", input: false, ReportReason.Suspend), AgentConnection.Hub);
        kvm.AgentDisconnected("home");
        _time.Advance(TimeSpan.FromHours(3));

        var home = M(kvm.Current, "home");
        Assert.False(home.Online);
        Assert.Equal(MachinePowerState.Asleep, home.Power);

        kvm.Accept(Report("home", input: false, ReportReason.Resume), AgentConnection.Hub);
        Assert.Equal(MachinePowerState.Awake, M(kvm.Current, "home").Power);
    }

    [Fact]
    public void Asleep_selected_PC_is_inferred_from_the_other_reporting_absent()
    {
        var kvm = Create();
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        kvm.Accept(Report("home", input: false), AgentConnection.Hub);
        kvm.Accept(Report("work", input: true, ReportReason.Suspend), AgentConnection.Hub);
        kvm.AgentDisconnected("work");

        Assert.Equal("work", kvm.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Inferred, kvm.Current.Confidence);
        Assert.Equal(MachinePowerState.Asleep, M(kvm.Current, "work").Power);
    }

    // ---- Hub connections -------------------------------------------------------------------------------------

    [Fact]
    public void Hub_connection_keeps_a_PC_online_without_reports()
    {
        var kvm = Create();
        kvm.AgentConnected("work");
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.True(M(kvm.Current, "work").Online);
        Assert.Equal(AgentConnection.Hub, M(kvm.Current, "work").Connection);
    }

    [Fact]
    public void Hub_disconnect_is_offline_at_once()
    {
        var kvm = Create();
        kvm.AgentConnected("work");
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        kvm.AgentDisconnected("work");

        Assert.False(M(kvm.Current, "work").Online);
    }

    [Fact]
    public void Http_report_after_a_disconnect_is_online_again()
    {
        var kvm = Create();
        kvm.AgentConnected("work");
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        kvm.AgentDisconnected("work");
        _time.Advance(TimeSpan.FromSeconds(1));
        kvm.Accept(Report("work", input: true), AgentConnection.Http);

        Assert.True(M(kvm.Current, "work").Online);
        Assert.Equal(AgentConnection.Http, M(kvm.Current, "work").Connection);
    }

    [Fact]
    public void Overlapping_connections_are_counted()
    {
        var kvm = Create();
        kvm.AgentConnected("work");
        kvm.AgentConnected("work"); // a restarted agent connects before the old connection times out
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        kvm.AgentDisconnected("work");

        Assert.True(M(kvm.Current, "work").Online);
    }

    // ---- Validation, events, config --------------------------------------------------------------------------

    [Fact]
    public void Unknown_machines_and_bad_reports_are_rejected()
    {
        var kvm = Create();

        Assert.Equal("Unknown machine 'laptop'.", kvm.Accept(Report("laptop", input: true), AgentConnection.Http));
        Assert.NotNull(kvm.Accept(Report("", input: true), AgentConnection.Http));
        Assert.Null(kvm.Accept(Report("WORK", input: true), AgentConnection.Http)); // ids are case-insensitive
        Assert.False(kvm.IsKnown("laptop"));
    }

    [Fact]
    public void Changed_fires_for_changes_but_not_heartbeats()
    {
        var kvm = Create();
        var events = 0;
        kvm.Changed += (_, _) => events++;

        kvm.Accept(Report("home", input: true), AgentConnection.Hub);
        Assert.Equal(1, events);

        _time.Advance(TimeSpan.FromSeconds(15));
        kvm.Accept(Report("home", input: true), AgentConnection.Hub);
        Assert.Equal(1, events);

        kvm.Accept(Report("home", input: true, ReportReason.DisplayOff, displayOn: false), AgentConnection.Hub);
        Assert.Equal(2, events);
    }

    [Fact]
    public void Switching_flag_is_part_of_the_state()
    {
        var kvm = Create();
        kvm.SetSwitching("work");
        Assert.Equal("work", kvm.Current.SwitchingTo);
        kvm.SetSwitching(null);
        Assert.Null(kvm.Current.SwitchingTo);
    }

    [Fact]
    public void Duplicate_ids_are_ignored_and_config_changes_apply()
    {
        var options = Options();
        options.Machines.Add(new KvmMachine { Id = "HOME", DisplayName = "Dup" });
        var monitor = new TestOptionsMonitor<KvmOptions>(options);
        using var kvm = new KvmStateService(monitor, time: _time);

        Assert.Equal(2, kvm.Current.Machines.Count);

        var renamed = Options();
        renamed.Machines[1].DisplayName = "Laptop";
        monitor.Set(renamed);
        Assert.Equal("Laptop", M(kvm.Current, "work").DisplayName);
    }

    // ---- Persistence -----------------------------------------------------------------------------------------

    [Fact]
    public void Restart_shows_the_last_known_PC_until_fresh_reports_arrive()
    {
        var first = Create(persist: true);
        first.Accept(Report("work", input: true), AgentConnection.Hub);
        first.Accept(Report("home", input: false), AgentConnection.Hub);
        first.Dispose();

        _time.Advance(TimeSpan.FromMinutes(2));
        var second = Create(persist: true);

        Assert.Equal("work", second.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Unknown, second.Current.Confidence);
        Assert.Equal("0.1.0", M(second.Current, "work").AgentVersion);
        Assert.NotNull(M(second.Current, "work").LastReportAt);

        second.Accept(Report("home", input: true, ReportReason.Change), AgentConnection.Hub);
        Assert.Equal("home", second.Current.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Confirmed, second.Current.Confidence);
    }

    [Fact]
    public void Heartbeats_alone_dont_rewrite_the_file()
    {
        var kvm = Create(persist: true);
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);
        var path = Path.Combine(_dataDir, KvmStateService.StateFileName);
        var written = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, written.AddMinutes(-10));

        _time.Advance(TimeSpan.FromSeconds(15));
        kvm.Accept(Report("work", input: true), AgentConnection.Hub);

        Assert.Equal(written.AddMinutes(-10), File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Unreadable_state_file_is_ignored()
    {
        Directory.CreateDirectory(_dataDir);
        File.WriteAllText(Path.Combine(_dataDir, KvmStateService.StateFileName), "{ not json");

        Assert.Equal(SelectionConfidence.Unknown, Create(persist: true).Current.Confidence);
    }
}
