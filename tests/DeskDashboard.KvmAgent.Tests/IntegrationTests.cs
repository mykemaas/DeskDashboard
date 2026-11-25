using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Integrations;
using DeskDashboard.KvmAgent.Panels;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class IntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dd-integrations-" + Guid.NewGuid().ToString("N"));

    public IntegrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---- Slack toasts (synthetic, in the shape Slack uses) ----------------------------------------------------

    private static string Toast(string conv, string first, string second, string workspace = "Acme", string extra = "") =>
        $"""<toast launch="slack://channel?id={conv}&amp;message=1.2&amp;team=T1&amp;origin=abc{extra}"><header id="T1|x|y" title="{workspace}" arguments="slack://open?team=T1"/><visual><binding template="ToastGeneric"><text>{first}</text><text>{second}</text></binding></visual></toast>""";

    [Fact]
    public void Direct_messages_channels_mentions_and_threads_are_told_apart()
    {
        var dm = SlackToastParser.Parse(Toast("D123", "Alex K", "lunch?"))!;
        Assert.Equal((SlackKind.DirectMessage, "Alex K", "Direct message", "lunch?", "Acme"), (dm.Kind, dm.Sender, dm.Conversation, dm.Text, dm.Workspace));
        Assert.StartsWith("slack://channel?id=D123", dm.DeepLink);

        var mention = SlackToastParser.Parse(Toast("C9", "#build", "Sam: @mike the deploy is red"))!;
        Assert.Equal((SlackKind.Mention, "Sam", "#build", "@mike the deploy is red"), (mention.Kind, mention.Sender, mention.Conversation, mention.Text));

        Assert.Equal(SlackKind.Keyword, SlackToastParser.Parse(Toast("C9", "#build", "Sam: the deploy is red"))!.Kind);
        Assert.Equal(SlackKind.Thread, SlackToastParser.Parse(Toast("C9", "#build", "Sam: done", extra: "&amp;thread_ts=1.1"))!.Kind);
        Assert.Null(SlackToastParser.Parse("<toast><visual/></toast>"));
        Assert.Null(SlackToastParser.Parse("not xml"));
    }

    private sealed class FakeSource : ISlackToastSource
    {
        public List<RawToast> Toasts { get; } = [];
        public Exception? Fail { get; set; }
        public IReadOnlyList<RawToast> ReadAfter(long afterOrder, int limit) => Fail is { } f ? throw f : Toasts.Where(t => t.Order > afterOrder).Take(limit).ToList();
        public long LatestOrder() => Fail is { } f ? throw f : Toasts.Count == 0 ? 0 : Toasts.Max(t => t.Order);
    }

    private sealed class FakeWindows : IWindowSystem
    {
        public string Front { get; set; } = "Code.exe";
        public (IReadOnlyList<WindowInfo> Windows, WindowInfo? Foreground) Scan() => ([], new WindowInfo(1, 1, Front, ""));
        public nint Foreground() => 1;
        public bool IsMinimized(nint window) => false;
        public bool Focus(nint window) => true;
        public void Minimize(nint window) { }
    }

    private (SlackCollector Collector, FakeSource Source, FakeWindows Windows, List<object> Pushed, List<string> Opened, IntegrationSettingsStore Settings) Slack()
    {
        var settings = new IntegrationSettingsStore(_dir, watch: false);
        var source = new FakeSource();
        var windows = new FakeWindows();
        var pushed = new List<object>();
        var opened = new List<string>();
        var c = new SlackCollector(settings, source, windows, (_, p) => { lock (pushed) pushed.Add(p); return Task.CompletedTask; },
            url => { opened.Add(url); return true; });
        return (c, source, windows, pushed, opened, settings);
    }

    [Fact]
    public async Task Only_new_toasts_count_previews_stay_home_and_looking_at_Slack_clears_the_count()
    {
        var (c, source, windows, pushed, _, _) = Slack();
        source.Toasts.Add(new RawToast(5, Toast("D1", "Old", "before the agent started"), DateTimeOffset.Now));
        await c.PollAsync();
        Assert.Empty(pushed.OfType<SlackNotificationDto>());

        source.Toasts.Add(new RawToast(6, Toast("D1", "Alex K", "secret text"), DateTimeOffset.Now));
        source.Toasts.Add(new RawToast(7, Toast("C1", "#general", "Sam: release notes"), DateTimeOffset.Now));
        await c.PollAsync();
        var sent = pushed.OfType<SlackNotificationDto>().ToList();
        Assert.Equal(["Alex K", "Sam"], sent.Select(n => n.Sender));
        Assert.All(sent, n => Assert.Null(n.Preview)); // previews off by default
        Assert.Equal(new SlackSummaryDto(2, 1), c.Summary);

        windows.Front = "slack.exe";
        await c.PollAsync();
        Assert.Equal(new SlackSummaryDto(0, 0), c.Summary);
        Assert.Equal(new SlackSummaryDto(0, 0), pushed.OfType<SlackSummaryDto>().Last());
    }

    [Fact]
    public async Task Previews_kinds_and_open_follow_this_PCs_settings()
    {
        var (c, source, _, pushed, opened, settings) = Slack();
        settings.Save(new IntegrationSettings { Slack = new SlackSettings { ShowPreview = true, Kinds = [SlackKind.DirectMessage] } });
        await c.PollAsync();
        source.Toasts.Add(new RawToast(1, Toast("D1", "Alex K", new string('x', 300)), DateTimeOffset.Now));
        source.Toasts.Add(new RawToast(2, Toast("C1", "#general", "Sam: not a DM"), DateTimeOffset.Now));
        await c.PollAsync();

        var n = Assert.Single(pushed.OfType<SlackNotificationDto>());
        Assert.Equal(SlackNotificationDto.MaxPreview, n.Preview!.Length);
        Assert.True(n.CanOpen);
        Assert.True(c.Open(n.Id).Ok);
        Assert.True(c.Open("unknown").Ok);
        Assert.Equal(["slack://channel?id=D1&message=1.2&team=T1&origin=abc", "slack://open"], opened);
    }

    [Fact]
    public async Task Turning_previews_on_resends_recent_ones_and_textless_toasts_say_so()
    {
        var (c, source, _, pushed, _, settings) = Slack();
        await c.PollAsync();
        source.Toasts.Add(new RawToast(1, Toast("D1", "Alex K", "lunch?"), DateTimeOffset.Now));
        source.Toasts.Add(new RawToast(2, Toast("D2", "Sam R", ""), DateTimeOffset.Now));
        await c.PollAsync();
        Assert.All(pushed.OfType<SlackNotificationDto>(), n => Assert.Null(n.Preview));

        pushed.Clear();
        settings.Save(new IntegrationSettings { Slack = new SlackSettings { ShowPreview = true } }); // Changed → resend
        await Task.Delay(50);
        var resent = pushed.OfType<SlackNotificationDto>().ToList();
        Assert.Equal(["lunch?", ""], resent.Select(n => n.Preview));
    }

    [Fact]
    public async Task An_unreadable_database_is_reported_not_hidden()
    {
        var (c, source, _, pushed, _, _) = Slack();
        source.Fail = new IOException("locked");
        await c.PollAsync();
        Assert.Contains("locked", pushed.OfType<SlackSummaryDto>().Last().Status);
    }

    // ---- Claude Code status line --------------------------------------------------------------------------

    private const string StatusJson = """
        { "session_id": "abc-123", "session_name": "fix tests", "model": { "id": "claude-opus-5-5", "display_name": "Opus 5.5" },
          "cost": { "total_cost_usd": 1.25 }, "context_window": { "used_percentage": 42.5 },
          "rate_limits": { "five_hour": { "used_percentage": 37, "resets_at": 1764090000 }, "seven_day": { "used_percentage": 12.5, "resets_at": 1764500000 } } }
        """;

    [Fact]
    public void Status_line_json_is_read_defensively_and_the_session_id_hashed()
    {
        var r = StatusReading.Parse(Encoding.UTF8.GetBytes(StatusJson), DateTimeOffset.UnixEpoch)!;
        Assert.Equal(StatusReading.Key("abc-123"), r.SessionKey);
        Assert.DoesNotContain("abc", r.SessionKey);
        Assert.Equal(("fix tests", "Opus 5.5", 42.5, 1.25m), (r.Name, r.Model, r.ContextPercent, r.CostUsd));
        Assert.Equal(new LimitWindow(37, DateTimeOffset.FromUnixTimeSeconds(1764090000)), r.FiveHour);
        Assert.Equal(12.5, r.SevenDay!.UsedPercent);

        var bare = StatusReading.Parse("""{ "session_id": "x", "rate_limits": { "five_hour": { "used_percentage": "lots" } } }"""u8, DateTimeOffset.UnixEpoch)!;
        Assert.Null(bare.FiveHour);
        Assert.Null(StatusReading.Parse("""{ "no": "session" }"""u8, DateTimeOffset.UnixEpoch));
        Assert.Null(StatusReading.Parse("garbage"u8, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task Every_relay_message_reaches_the_agents_pipe()
    {
        Assert.Equal(StatusPipeServer.PipeName, DeskDashboard.StatusRelay.Program.PipeName);
        // Its own pipe: an installed agent on this PC owns the real one (and would receive these readings).
        var name = "DeskDashboard.ClaudeStatus.test-" + Guid.NewGuid().ToString("N");
        var got = 0;
        using var server = new StatusPipeServer(_ => Interlocked.Increment(ref got), pipeName: name);
        server.Start();
        for (var i = 0; i < 250 && !File.Exists(@"\\.\pipe\" + name); i++) await Task.Delay(20); // listening (slow under a full test run)
        await Task.Delay(100); // and all four instances up
        for (var i = 0; i < 20; i++)
            Assert.True(DeskDashboard.StatusRelay.Program.Send(Encoding.UTF8.GetBytes(StatusJson), TimeSpan.FromMilliseconds(500), name), $"message {i}");
        for (var i = 0; i < 50 && Volatile.Read(ref got) < 20; i++) await Task.Delay(20);
        Assert.Equal(20, got);
    }

    // ---- Connect / Disconnect -----------------------------------------------------------------------------

    private (ClaudeConnector Connector, string Relay) Connector(string? settings, string? managed = null)
    {
        var claudeDir = Path.Combine(_dir, ".claude");
        Directory.CreateDirectory(claudeDir);
        if (settings is not null) File.WriteAllText(Path.Combine(claudeDir, "settings.json"), settings);
        var managedPath = Path.Combine(_dir, "managed-settings.json");
        if (managed is not null) File.WriteAllText(managedPath, managed);
        var relay = Path.Combine(_dir, "Programs", ClaudeConnector.RelayFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(relay)!);
        File.WriteAllText(relay, "");
        return (new ClaudeConnector(claudeDir, [managedPath]), relay);
    }

    [Fact]
    public void Connect_wraps_the_users_status_line_and_disconnect_restores_everything()
    {
        const string original = """{ "hooks": { "Stop": [] }, "statusLine": { "type": "command", "command": "node ~/my-line.js", "padding": 1 }, "env": { "FOO": "bar" } }""";
        var (connector, relay) = Connector(original);

        var on = connector.Connect(new ClaudeSettings(), relay);
        Assert.True(on.Ok, on.Message);
        var s = JsonNode.Parse(File.ReadAllText(connector.SettingsPath))!;
        Assert.Equal($"\"{relay.Replace('\\', '/')}\" --tee | (node ~/my-line.js)", s["statusLine"]!["command"]!.ToString());
        Assert.Equal(1, s["statusLine"]!["padding"]!.GetValue<int>());
        Assert.Equal(ClaudeConnector.OtlpEndpoint, s["env"]!["OTEL_EXPORTER_OTLP_ENDPOINT"]!.ToString());
        Assert.NotNull(s["hooks"]); // untouched
        Assert.Equal(original, File.ReadAllText(connector.BackupPath));

        // Connecting again keeps the user's original, not our own command.
        var again = connector.Connect(on.Settings, relay);
        Assert.Equal("node ~/my-line.js", again.Settings.PreviousStatusLine!["command"]!.ToString());

        var off = connector.Disconnect(again.Settings);
        Assert.True(off.Ok, off.Message);
        var back = JsonNode.Parse(File.ReadAllText(connector.SettingsPath))!;
        Assert.Equal("node ~/my-line.js", back["statusLine"]!["command"]!.ToString());
        Assert.Equal("bar", back["env"]!["FOO"]!.ToString());
        Assert.Null(back["env"]!["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        Assert.False(off.Settings.Connected);
    }

    [Fact]
    public void No_status_line_before_means_none_after_and_managed_settings_win()
    {
        var (connector, relay) = Connector("""{ "autoUpdatesChannel": "latest" }""");
        var on = connector.Connect(new ClaudeSettings { Telemetry = false }, relay);
        var s = JsonNode.Parse(File.ReadAllText(connector.SettingsPath))!;
        Assert.Equal($"\"{relay.Replace('\\', '/')}\"", s["statusLine"]!["command"]!.ToString());
        Assert.Null(s["env"]);
        connector.Disconnect(on.Settings);
        Assert.Null(JsonNode.Parse(File.ReadAllText(connector.SettingsPath))!["statusLine"]);

        var (managed, relay2) = Connector("{}", managed: """{ "statusLine": { "type": "command", "command": "corp-line" } }""");
        var refused = managed.Connect(new ClaudeSettings(), relay2);
        Assert.False(refused.Ok);
        Assert.Contains("managed", refused.Message);
    }

    [Fact]
    public void Telemetry_already_pointed_elsewhere_is_left_alone()
    {
        var (connector, relay) = Connector("""{ "env": { "OTEL_EXPORTER_OTLP_ENDPOINT": "https://collector.corp:4318" } }""");
        var on = connector.Connect(new ClaudeSettings(), relay);
        Assert.Contains("elsewhere", on.Message);
        Assert.Equal("https://collector.corp:4318", JsonNode.Parse(File.ReadAllText(connector.SettingsPath))!["env"]!["OTEL_EXPORTER_OTLP_ENDPOINT"]!.ToString());
    }

    // ---- OTLP ------------------------------------------------------------------------------------------------

    private const string OtlpJson = """
        { "resourceLogs": [ { "scopeLogs": [ { "logRecords": [
          { "timeUnixNano": "1764072000000000000", "body": { "stringValue": "claude_code.api_request" },
            "attributes": [ { "key": "event.name", "value": { "stringValue": "api_request" } }, { "key": "cost_usd", "value": { "doubleValue": 0.0125 } },
                            { "key": "session.id", "value": { "stringValue": "abc-123" } }, { "key": "user.email", "value": { "stringValue": "me@example.com" } } ] },
          { "body": { "stringValue": "claude_code.user_prompt" }, "attributes": [ { "key": "prompt", "value": { "stringValue": "secret" } } ] }
        ] } ] } ] }
        """;

    [Fact]
    public void Otlp_logs_yield_api_request_costs_only()
    {
        var c = Assert.Single(OtlpLogs.Parse(Encoding.UTF8.GetBytes(OtlpJson)));
        Assert.Equal(0.0125m, c.CostUsd);
        Assert.Equal(StatusReading.Key("abc-123"), c.SessionKey);
    }

    [Fact]
    public async Task The_receiver_answers_http_posts_and_reads_logs()
    {
        var got = new TaskCompletionSource<IReadOnlyList<ApiRequestCost>>();
        using var receiver = new OtlpReceiver(c => got.TrySetResult(c), port: 0);
        receiver.Start();
        Assert.Null(receiver.Problem);
        using var http = new HttpClient();
        var metrics = await http.PostAsync($"http://127.0.0.1:{receiver.Port}/v1/metrics", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.True(metrics.IsSuccessStatusCode);
        var logs = await http.PostAsync($"http://127.0.0.1:{receiver.Port}/v1/logs", new StringContent(OtlpJson, Encoding.UTF8, "application/json"));
        Assert.True(logs.IsSuccessStatusCode);
        Assert.Equal(0.0125m, Assert.Single(await got.Task.WaitAsync(TimeSpan.FromSeconds(5))).CostUsd);
    }

    // ---- Usage collector ------------------------------------------------------------------------------------

    private sealed class FakeAuth(string? method) : IClaudeAuthProbe
    {
        public string? Method { get; set; } = method;
        public Task<string?> AuthMethodAsync(CancellationToken ct) => Task.FromResult(Method);
    }

    [Fact]
    public async Task Subscription_shows_windows_api_key_shows_spend_against_the_budget()
    {
        var settings = new IntegrationSettingsStore(_dir, watch: false);
        settings.Save(new IntegrationSettings { Claude = new ClaudeSettings { Connected = true, MonthlyBudgetUsd = 50 } });
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero));
        var auth = new FakeAuth("claude.ai");
        using var c = new ClaudeUsageCollector(settings, auth, (_, _) => Task.CompletedTask, time);
        await c.RefreshAuthAsync();
        c.OnStatusLine(Encoding.UTF8.GetBytes(StatusJson));

        var sub = c.Current();
        Assert.Equal(ClaudeMode.Subscription, sub.Mode);
        Assert.Equal(37, sub.Session!.UsedPercent);
        Assert.Null(sub.Spend);
        Assert.Equal("fix tests", Assert.Single(sub.ActiveSessions).Name);
        Assert.Null(sub.Validate());

        auth.Method = "api_key";
        await c.RefreshAuthAsync();
        var api = c.Current();
        Assert.Equal(ClaudeMode.ApiSpend, api.Mode);
        Assert.Equal((1.25m, 50m, "budget", true), (api.Spend!.UsedUsd, api.Spend.LimitUsd, api.Spend.LimitSource, api.Spend.IsEstimate)); // status line cost

        c.OnApiRequests([new ApiRequestCost(2.5m, "k", null, time.GetUtcNow())]);
        Assert.Equal(2.5m, c.Current().Spend!.UsedUsd); // telemetry wins once it arrives
        Assert.Equal("statusline+otel", c.Current().Sources);

        time.Advance(ClaudeUsageCollector.ActiveFor + TimeSpan.FromMinutes(1));
        Assert.Empty(c.Current().ActiveSessions);
    }

    [Fact]
    public async Task Without_a_status_line_a_subscription_shows_telemetry_sessions_and_value()
    {
        var settings = new IntegrationSettingsStore(_dir, watch: false);
        settings.Save(new IntegrationSettings { Claude = new ClaudeSettings { Connected = true } });
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var c = new ClaudeUsageCollector(settings, new FakeAuth("claude.ai"), (_, _) => Task.CompletedTask, time);
        await c.RefreshAuthAsync();
        Assert.Contains("terminal", c.Current().Status);
        Assert.Null(c.Current().Spend);

        c.OnApiRequests([new ApiRequestCost(0.5m, "s1", "claude-opus-5-5", time.GetUtcNow()), new ApiRequestCost(0.25m, "s1", null, time.GetUtcNow())]);
        var dto = c.Current();
        Assert.Equal(ClaudeMode.Subscription, dto.Mode);
        Assert.Equal((0.75m, "api-value"), (dto.Spend!.UsedUsd, dto.Spend.LimitSource));
        var session = Assert.Single(dto.ActiveSessions);
        Assert.Equal(("claude-opus-5-5", 0.75m), (session.Model, session.CostUsd));

        c.OnStatusLine(Encoding.UTF8.GetBytes(StatusJson)); // a terminal session: real limits replace the guide
        Assert.Null(c.Current().Spend);
        Assert.Null(c.Current().Status);
    }

    [Theory]
    [InlineData("claude.ai", ClaudeMode.Subscription)]
    [InlineData("oauth_token", ClaudeMode.Subscription)]
    [InlineData("api_key_helper", ClaudeMode.ApiSpend)]
    [InlineData("third_party", ClaudeMode.CloudSpend)]
    [InlineData("none", ClaudeMode.NotSignedIn)]
    public void Auth_methods_map_to_modes(string method, ClaudeMode mode) => Assert.Equal(mode, ClaudeUsageCollector.MapAuth(method, null));

    [Fact]
    public async Task Not_connected_says_what_to_do()
    {
        var settings = new IntegrationSettingsStore(_dir, watch: false);
        using var c = new ClaudeUsageCollector(settings, new FakeAuth("claude.ai"), (_, _) => Task.CompletedTask);
        await c.RefreshAuthAsync();
        var dto = c.Current();
        Assert.Equal(ClaudeMode.NotConnected, dto.Mode);
        Assert.Contains("Connect", dto.Status);
    }
}
