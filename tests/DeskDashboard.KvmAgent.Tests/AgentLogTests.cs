using DeskDashboard.KvmAgent.Diagnostics;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class AgentLogTests
{
    private static readonly string[] Lines =
    [
        "2026-11-26 07:16:10.568 info KvmAgent: Hub connected",
        "2026-11-26 07:17:07.869 warn KvmAgent: Hub connection lost (closed); reconnecting, HTTP meanwhile",
        "not a log line",
        "2026-11-26 07:18:00.001 fail KvmAgent: UI error (the agent keeps running) (InvalidOperationException: already has a parent)",
        "2026-11-26 07:19:58.445 info KvmAgent: Update available: 0.1.0+265eaff (running 0.1.0+0635a9b)",
    ];

    private static List<LogEntry> Entries() => Lines.Select(AgentLog.Parse).OfType<LogEntry>().ToList();

    [Fact]
    public void Lines_are_read_and_junk_skipped()
    {
        var e = Entries();
        Assert.Equal(4, e.Count);
        Assert.Equal(new DateTime(2026, 11, 26, 7, 17, 7, 869), e[1].At);
        Assert.Equal(("WRN", "KvmAgent"), (e[1].Short, e[1].Category));
        Assert.Equal("ERR", e[2].Short);
        Assert.Equal("Update available: 0.1.0+265eaff (running 0.1.0+0635a9b)", e[3].Message);
    }

    [Fact]
    public void Newest_first_filtered_by_level_and_words()
    {
        var e = Entries();
        Assert.Equal("Update available: 0.1.0+265eaff (running 0.1.0+0635a9b)", AgentLog.Filter(e, LogLevelShown.All, null)[0].Message);
        Assert.Equal(["ERR", "WRN"], AgentLog.Filter(e, LogLevelShown.Warnings, null).Select(x => x.Short));
        Assert.Equal(["ERR"], AgentLog.Filter(e, LogLevelShown.Errors, null).Select(x => x.Short));
        Assert.Equal(2, AgentLog.Filter(e, LogLevelShown.All, "hub connect").Count);
        Assert.Single(AgentLog.Filter(e, LogLevelShown.All, "", max: 1));
    }

    [Fact]
    public void Diagnostics_never_carry_the_token()
    {
        const string token = "secret-token-0123456789";
        var options = new AgentOptions { MachineId = "home", DisplayName = "Home", DashboardUrl = "http://pi", Token = token, Devices = [new() { Role = "Hub", Vid = "05E3", Pid = "0610" }] };
        var log = Entries().Append(new LogEntry(DateTime.Now, "info", "KvmAgent", $"oops, logged {token}"));
        var text = AgentDiagnostics.Build("0.1.0+abc", null, options, @"C:\cfg\appsettings.json", "Connected", "Home (this PC) has the keyboard", "Registered", "Idle", log, DateTimeOffset.Now);
        Assert.DoesNotContain(token, text);
        Assert.Contains("Token: ••••••••6789", text);
        Assert.Contains("Devices: Hub 05E3:0610", text);
        Assert.Contains("Log (last 5 lines):", text);
    }
}
