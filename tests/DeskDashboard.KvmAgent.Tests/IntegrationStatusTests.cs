using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Integrations;
using DeskDashboard.KvmAgent.Ui;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class IntegrationStatusTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("kvmagent-claude-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ClaudeUsageDto Usage(ClaudeMode mode, UsageWindow? session = null, UsageWindow? week = null, SpendReading? spend = null) =>
        new(mode, null, Now, session, week, spend, [], "test");

    [Fact]
    public void Slack_says_what_its_doing()
    {
        var on = new SlackSettings();
        Assert.Equal("Off", IntegrationStatus.Slack(on with { Enabled = false }, null, null, null, Now).Pill);

        var reading = IntegrationStatus.Slack(on, new SlackSummaryDto(2, 1), null, Now.AddMinutes(-3), Now);
        Assert.Equal("Reading the notifications Slack shows on this PC · last one 3 min ago", reading.Subtitle);
        Assert.Equal("2 unread · 1 DM or mention", reading.Pill);
        Assert.Null(reading.Problem);

        var broken = IntegrationStatus.Slack(on, null, "database is locked", null, Now);
        Assert.Equal(("Can't read", StatusTone.Bad), (broken.Pill, broken.Tone));
        Assert.Contains("database is locked", broken.Problem);

        Assert.Equal("Nothing chosen", IntegrationStatus.Slack(on with { Kinds = [] }, null, null, null, Now).Pill);
    }

    [Fact]
    public void Claude_leads_with_limits_and_says_problems_plainly()
    {
        var connected = new ClaudeSettings { Connected = true };
        var limits = IntegrationStatus.Claude(connected, Usage(ClaudeMode.Subscription, new UsageWindow(42, Now.AddHours(2)), new UsageWindow(18, Now.AddDays(3))), false, null, true, Now);
        Assert.Equal("Session 42% · week 18%", limits.Pill);
        Assert.Equal("Connected · Claude subscription (detected)", limits.Subtitle);
        Assert.Equal(StatusTone.Ok, limits.Tone);
        Assert.Equal(StatusTone.Bad, IntegrationStatus.Claude(connected, Usage(ClaudeMode.Subscription, new UsageWindow(97, Now)), false, null, true, Now).Tone);

        var noLimits = IntegrationStatus.Claude(connected, Usage(ClaudeMode.Subscription, spend: new SpendReading(47.27m, null, "2026-11", true, "none")), false, null, true, Now);
        Assert.Equal("No limits yet", noLimits.Pill);
        Assert.Contains("hasn't run the status line", noLimits.ProblemTitle);
        Assert.Contains("terminal session", noLimits.Problem);
        Assert.Contains("$47.27 this month (est.)", noLimits.Problem);

        var spendOnly = Usage(ClaudeMode.Subscription, spend: new SpendReading(1m, null, "2026-11", true, "none"));
        Assert.Contains("wasn't listening", IntegrationStatus.Claude(connected, spendOnly, false, null, true, Now, new RelayRun(Now.AddMinutes(-1), false, false)).ProblemTitle);
        Assert.Contains("without limits", IntegrationStatus.Claude(connected, spendOnly, false, null, true, Now, new RelayRun(Now.AddMinutes(-1), true, false)).ProblemTitle);
        Assert.Contains("next reply", IntegrationStatus.Claude(connected, spendOnly, false, null, true, Now, new RelayRun(Now.AddMinutes(-1), true, true)).ProblemTitle);

        var api = IntegrationStatus.Claude(connected with { Mode = ClaudeMode.ApiSpend }, Usage(ClaudeMode.Subscription, spend: new SpendReading(90m, 100m, "2026-11", false, "budget")), false, null, true, Now);
        Assert.Equal("$90.00 of $100 this month", api.Pill);
        Assert.Equal(StatusTone.Warn, api.Tone);
        Assert.Equal("Connected · API key", api.Subtitle); // chosen, not detected

        Assert.Equal("Managed", IntegrationStatus.Claude(connected, null, true, null, true, Now).Pill);
        Assert.Equal("Not connected", IntegrationStatus.Claude(new ClaudeSettings(), null, false, null, true, Now).Pill);
        Assert.Equal("Relay missing", IntegrationStatus.Claude(connected, null, false, null, false, Now).Pill);
        Assert.Equal("Cost events off", IntegrationStatus.Claude(connected, null, false, "Port 4318 is in use", true, Now).Pill);
    }

    [Fact]
    public void The_relays_note_is_read_back()
    {
        var run = RelayRun.Parse("2026-11-26T08:59:00.0000000+00:00\ndelivered\nlimits\n");
        Assert.Equal(new RelayRun(Now.AddMinutes(-1), true, true), run);
        Assert.Equal("Last ran 1 min ago · delivered · with limits", run!.Describe(Now));
        Assert.False(RelayRun.Parse("2026-11-26T08:59:00Z\nno agent\nno limits")!.Delivered);
        Assert.Null(RelayRun.Parse("garbage"));
        Assert.Null(RelayRun.Parse(null));
    }

    [Fact]
    public void Projects_with_their_own_status_line_get_the_relay_in_front_and_back_on_disconnect()
    {
        var claudeDir = Directory.CreateDirectory(Path.Combine(_dir, ".claude")).FullName;
        var withLocal = Directory.CreateDirectory(Path.Combine(_dir, "repoA", ".claude")).Parent!.FullName;
        var withShared = Directory.CreateDirectory(Path.Combine(_dir, "repoB", ".claude")).Parent!.FullName;
        var plain = Directory.CreateDirectory(Path.Combine(_dir, "repoC")).FullName;
        File.WriteAllText(Path.Combine(withLocal, ".claude", "settings.local.json"), """{ "permissions": { "allow": ["Bash(ls)"] }, "statusLine": { "type": "command", "command": "node trail.cjs" } }""");
        var shared = """{ "statusLine": { "type": "command", "command": "bash team.sh", "padding": 1 } }""";
        File.WriteAllText(Path.Combine(withShared, ".claude", "settings.json"), shared);
        var claudeJson = Path.Combine(_dir, ".claude.json");
        File.WriteAllText(claudeJson, new JsonObject { ["projects"] = new JsonObject
        {
            [withLocal.Replace('\\', '/')] = new JsonObject(), [withLocal.Replace('\\', '/').ToUpperInvariant()] = new JsonObject(), // the same folder twice, as Claude Code does
            [withShared.Replace('\\', '/')] = new JsonObject(), [plain.Replace('\\', '/')] = new JsonObject(), ["C:/gone/away"] = new JsonObject(),
        } }.ToJsonString());
        var relay = Path.Combine(_dir, "ddstatus.exe");
        File.WriteAllText(relay, "");
        var connector = new ClaudeConnector(claudeDir, managedPaths: [], claudeJson: claudeJson);

        var found = connector.ProjectStatusLines();
        Assert.Equal(["repoA", "repoB"], found.Select(p => p.Name).Order());
        Assert.All(found, p => Assert.False(p.HasRelay));

        var r = connector.ConnectProjects(new ClaudeSettings { Connected = true }, relay, found.Select(p => p.Dir));
        Assert.True(r.Ok);
        var localA = JsonNode.Parse(File.ReadAllText(Path.Combine(withLocal, ".claude", "settings.local.json")))!;
        Assert.Equal(ClaudeConnector.Command(relay, "node trail.cjs"), (string?)localA["statusLine"]!["command"]);
        Assert.Equal("Bash(ls)", (string?)localA["permissions"]!["allow"]![0]); // the rest kept
        var localB = JsonNode.Parse(File.ReadAllText(Path.Combine(withShared, ".claude", "settings.local.json")))!;
        Assert.Equal(ClaudeConnector.Command(relay, "bash team.sh"), (string?)localB["statusLine"]!["command"]);
        Assert.Equal(1, (int)localB["statusLine"]!["padding"]!);
        Assert.Equal(shared, File.ReadAllText(Path.Combine(withShared, ".claude", "settings.json"))); // the shared file untouched
        Assert.All(connector.ProjectStatusLines(), p => Assert.True(p.HasRelay));

        var d = connector.Disconnect(r.Settings);
        Assert.True(d.Ok);
        Assert.Equal("node trail.cjs", (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(withLocal, ".claude", "settings.local.json")))!["statusLine"]!["command"]);
        Assert.Null(JsonNode.Parse(File.ReadAllText(Path.Combine(withShared, ".claude", "settings.local.json")))!["statusLine"]);
        Assert.Null(d.Settings.Projects);
    }

    [Fact]
    public void The_budget_only_applies_to_pay_per_use()
    {
        Assert.True(IntegrationStatus.BudgetApplies(ClaudeMode.ApiSpend));
        Assert.True(IntegrationStatus.BudgetApplies(ClaudeMode.CloudSpend));
        Assert.False(IntegrationStatus.BudgetApplies(ClaudeMode.Subscription));
        Assert.False(IntegrationStatus.BudgetApplies(null));
    }

    [Fact]
    public void Cost_events_switch_live_while_connected_and_leave_other_settings_alone()
    {
        var settingsPath = Path.Combine(_dir, "settings.json");
        File.WriteAllText(settingsPath, """{ "model": "opus", "env": { "MY_VAR": "1" } }""");
        var connector = new ClaudeConnector(_dir, managedPaths: []);
        var connected = new ClaudeSettings { Connected = true, Telemetry = false };

        var on = connector.SetTelemetry(connected, on: true);
        Assert.True(on.Ok);
        var env = JsonNode.Parse(File.ReadAllText(settingsPath))!["env"]!.AsObject();
        Assert.Equal("1", (string?)env["MY_VAR"]);
        Assert.All(ClaudeConnector.TelemetryEnv, kv => Assert.Equal(kv.Value, (string?)env[kv.Key]));
        Assert.Equal(ClaudeConnector.TelemetryEnv.Keys.Order(), on.Settings.AddedEnv!.Order());

        var off = connector.SetTelemetry(on.Settings, on: false);
        var after = JsonNode.Parse(File.ReadAllText(settingsPath))!;
        Assert.Equal("""{"MY_VAR":"1"}""", after["env"]!.ToJsonString());
        Assert.Equal("opus", (string?)after["model"]);
        Assert.False(off.Settings.Telemetry);
        Assert.Empty(off.Settings.AddedEnv!);

        var notConnected = connector.SetTelemetry(new ClaudeSettings { Telemetry = false }, on: true);
        Assert.True(notConnected.Settings.Telemetry);
        Assert.Contains("when you connect", notConnected.Message);
        Assert.Equal("""{"MY_VAR":"1"}""", JsonNode.Parse(File.ReadAllText(settingsPath))!["env"]!.ToJsonString()); // nothing written
    }
}
