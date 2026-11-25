using System.Text.Json;
using DeskDashboard.Contracts;

namespace DeskDashboard.Core.Tests;

public sealed class ContractsTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 25, 14, 30, 0, TimeSpan.FromHours(-5));

    private static KvmReport Report(ReportReason reason = ReportReason.Change) =>
        new("work", "Work", KeyboardPresent: true, MousePresent: false, DisplayOn: true, At, reason, "0.1.0");

    [Fact]
    public void Report_round_trips_with_camel_case_and_string_enums()
    {
        var json = JsonSerializer.Serialize(Report(ReportReason.DisplayOff), ContractsJsonContext.Default.KvmReport);

        Assert.Contains("\"machineId\":\"work\"", json);
        Assert.Contains("\"reason\":\"DisplayOff\"", json);
        Assert.DoesNotContain("inputPresent", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Report(ReportReason.DisplayOff), JsonSerializer.Deserialize(json, ContractsJsonContext.Default.KvmReport));
    }

    [Fact]
    public void Report_reads_case_insensitively()
    {
        var json = """{"MachineId":"home","DisplayName":"Home","KeyboardPresent":false,"MousePresent":true,"DisplayOn":false,"Timestamp":"2026-11-25T14:30:00-05:00","Reason":"heartbeat","AgentVersion":"1"}""";
        var report = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.KvmReport)!;

        Assert.Equal("home", report.MachineId);
        Assert.Equal(ReportReason.Heartbeat, report.Reason);
        Assert.True(report.InputPresent);
    }

    [Fact]
    public void State_round_trips()
    {
        var state = new KvmStateDto("home", SelectionConfidence.Inferred, null,
        [
            new MachineStateDto("home", "Home", "#4FC3F7", 1, true, MachinePowerState.Awake, true, true, At, ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub),
            new MachineStateDto("work", "Work", "#FFB74D", 2, false, MachinePowerState.Offline, false, false, null, null, null, AgentConnection.None),
        ], At);

        var json = JsonSerializer.Serialize(state, ContractsJsonContext.Default.KvmStateDto);
        var back = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.KvmStateDto)!;

        Assert.Contains("\"confidence\":\"Inferred\"", json);
        Assert.Equal(state.SelectedMachineId, back.SelectedMachineId);
        Assert.Equal(state.Machines, back.Machines);
    }

    [Fact]
    public void Switch_result_round_trips()
    {
        var result = new SwitchResult(SwitchOutcome.Unconfirmed, "work", 1, null, "No confirmation in 5 s");
        var json = JsonSerializer.Serialize(result, ContractsJsonContext.Default.SwitchResult);

        Assert.Contains("\"outcome\":\"Unconfirmed\"", json);
        Assert.Equal(result, JsonSerializer.Deserialize(json, ContractsJsonContext.Default.SwitchResult));
    }

    [Theory]
    [InlineData("", "MachineId is required.")]
    [InlineData("  ", "MachineId is required.")]
    [InlineData("work", null)]
    public void Validate_checks_the_machine_id(string id, string? expected) =>
        Assert.Equal(expected, (Report() with { MachineId = id }).Validate());

    [Fact]
    public void Validate_rejects_undefined_reasons() =>
        Assert.Equal("Unknown reason.", (Report() with { Reason = (ReportReason)99 }).Validate());

    [Fact]
    public void Select_route_escapes_the_id() =>
        Assert.Equal("/api/v1/kvm/select/a%20b", KvmRoutes.Select("a b"));
}
