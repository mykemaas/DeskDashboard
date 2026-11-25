using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskDashboard.App.Kvm;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.App.Tests;

public sealed class KvmApiTests : IAsyncLifetime
{
    private const string HomeToken = "home-token-0123456789abcdefghijklmnopqrstuv";
    private const string WorkToken = "work-token-0123456789abcdefghijklmnopqrstuv";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "dd-kvmapi-" + Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private TestServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kvm:Machines:0:Id"] = "home", ["Kvm:Machines:0:DisplayName"] = "Home", ["Kvm:Machines:0:Port"] = "1", ["Kvm:Machines:0:Token"] = HomeToken,
            ["Kvm:Switch:ConfirmSeconds"] = "2",
            ["Kvm:Machines:1:Id"] = "work", ["Kvm:Machines:1:DisplayName"] = "Work", ["Kvm:Machines:1:Port"] = "2", ["Kvm:Machines:1:Token"] = WorkToken,
        });
        builder.Services.Configure<DeskDashboard.Core.Settings.StorageOptions>(o => o.DataDir = _dataDir);
        builder.Services.AddOptions<KvmOptions>().Bind(builder.Configuration.GetSection(KvmOptions.SectionName));
        builder.Services.AddSingleton<KvmStateService>();
        builder.Services.AddSingleton<IKvmState>(sp => sp.GetRequiredService<KvmStateService>());
        builder.Services.AddSingleton<IKvmSwitchDriver>(sp => new FakeKvmSwitchDriver());
        builder.Services.AddSingleton<IKvmSwitch, KvmSwitchService>();
        builder.Services.AddSingleton<DeskDashboard.Core.PcControl.PcControlState>();
        builder.Services.AddSingleton<AgentConnections>();
        builder.Services.AddSingleton<DeskDashboard.Core.ContextPanels.ContextPanelState>();
        builder.Services.AddSingleton<DeskDashboard.Core.Integrations.SlackState>();
        builder.Services.AddSingleton<DeskDashboard.Core.Integrations.ClaudeUsageState>();
        builder.Services.AddSingleton<DeskDashboard.Core.PcControl.IPcControl>(sp => new PcControlService(
            sp.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<AgentHub, IAgentClient>>(), sp.GetRequiredService<AgentConnections>(),
            sp.GetRequiredService<IKvmState>(), sp.GetRequiredService<DeskDashboard.Core.PcControl.PcControlState>(),
            sp.GetRequiredService<ILogger<PcControlService>>()) { Timeout = TimeSpan.FromSeconds(1) });
        // As the admin site sets it up: cookie by default, redirecting to /login.
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o => o.LoginPath = "/login");
        builder.Services.AddAuthorization();
        builder.Services.AddKvmApi();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapKvmApi();
        _app.MapGet("/test-login", async (HttpContext http) =>
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], CookieAuthenticationDefaults.AuthenticationScheme))));
        await _app.StartAsync();
        _server = _app.GetTestServer();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        // The KVM state service may still be writing kvm-state.json as the host stops (seen in Linux CI): best effort.
        for (var i = 0; i < 5 && Directory.Exists(_dataDir); i++)
        {
            try { Directory.Delete(_dataDir, recursive: true); }
            catch (IOException) { await Task.Delay(100); }
        }
    }

    private HttpClient Client(string? token = null)
    {
        var client = _server.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static KvmReport Report(string id, bool input = true, ReportReason reason = ReportReason.Change) =>
        new(id, id, input, input, true, DateTimeOffset.UtcNow, reason, "0.1.0");

    private KvmStateService Kvm => _app.Services.GetRequiredService<KvmStateService>();

    [Fact]
    public async Task Report_without_a_token_is_401()
    {
        var response = await Client().PostAsJsonAsync(KvmRoutes.Report, Report("home"), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Report_with_a_wrong_token_is_401_not_a_login_redirect()
    {
        var response = await Client("nope").PostAsJsonAsync(KvmRoutes.Report, Report("home"), Json);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Report_for_the_other_machine_is_403()
    {
        var response = await Client(HomeToken).PostAsJsonAsync(KvmRoutes.Report, Report("work"), Json);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(Kvm.Current.Machines.Single(m => m.Id == "work").Online);
    }

    [Fact]
    public async Task Report_updates_the_state_and_returns_it()
    {
        var response = await Client(WorkToken).PostAsJsonAsync(KvmRoutes.Report, Report("work"), Json);
        response.EnsureSuccessStatusCode();
        var state = await response.Content.ReadFromJsonAsync<KvmStateDto>(Json);

        Assert.Equal("work", state!.SelectedMachineId);
        Assert.Equal(SelectionConfidence.Confirmed, Kvm.Current.Confidence);
        Assert.Equal(AgentConnection.Http, Kvm.Current.Machines.Single(m => m.Id == "work").Connection);
    }

    [Fact]
    public async Task Report_json_uses_string_enums()
    {
        var body = new StringContent(
            """{"machineId":"home","displayName":"Home","keyboardPresent":true,"mousePresent":true,"displayOn":false,"timestamp":"2026-11-25T15:00:00Z","reason":"DisplayOff","agentVersion":"0.1.0"}""",
            System.Text.Encoding.UTF8, "application/json");
        var response = await Client(HomeToken).PostAsync(KvmRoutes.Report, body);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"power\":\"DisplayOff\"", text);
    }

    [Fact]
    public async Task State_accepts_an_agent_token_or_the_admin_cookie()
    {
        Assert.Equal(HttpStatusCode.OK, (await Client(HomeToken).GetAsync(KvmRoutes.State)).StatusCode);

        var anonymous = await Client().GetAsync(KvmRoutes.State);
        // .NET 10's cookie handler answers API endpoints with 401 rather than a redirect to /login.
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var browser = Client();
        var login = await browser.GetAsync("/test-login");
        var cookie = login.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        var request = new HttpRequestMessage(HttpMethod.Get, KvmRoutes.State);
        request.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await browser.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Machines_without_a_token_never_authenticate()
    {
        var options = new KvmOptions { Machines = [new KvmMachine { Id = "home", Token = "" }] };
        Assert.Null(AgentTokenHandler.Match(options, ""));
        Assert.Equal("work", AgentTokenHandler.Match(new KvmOptions { Machines = [new KvmMachine { Id = "work", Token = WorkToken }] }, WorkToken)?.Id);
        await Task.CompletedTask;
    }

    [Fact]
    public void New_tokens_are_long_and_url_safe()
    {
        var token = KvmMachine.NewToken();
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain('+', token);
        Assert.DoesNotContain('/', token);
        Assert.NotEqual(token, KvmMachine.NewToken());
    }

    // ---- Hub ----------------------------------------------------------------------------------------------

    private HubConnection Hub(string token) => new HubConnectionBuilder()
        .WithUrl(new Uri(_server.BaseAddress, KvmRoutes.Hub.TrimStart('/')), o =>
        {
            o.HttpMessageHandlerFactory = _ => _server.CreateHandler();
            o.Transports = HttpTransportType.LongPolling;
            o.AccessTokenProvider = () => Task.FromResult<string?>(token);
        })
        .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
        .Build();

    [Fact]
    public async Task Hub_rejects_a_wrong_token()
    {
        await using var hub = Hub("nope");
        await Assert.ThrowsAnyAsync<Exception>(() => hub.StartAsync());
    }

    [Fact]
    public async Task Hub_connect_report_and_disconnect_drive_online_state()
    {
        await using var hub = Hub(WorkToken);
        var pushed = new TaskCompletionSource<KvmStateDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<KvmStateDto>(nameof(IAgentClient.State), s => { if (s.SelectedMachineId == "work") pushed.TrySetResult(s); });

        await hub.StartAsync();
        await hub.InvokeAsync(nameof(IAgentHub.Report), Report("work"));

        var state = await pushed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SelectionConfidence.Confirmed, state.Confidence);
        Assert.Equal(AgentConnection.Hub, Kvm.Current.Machines.Single(m => m.Id == "work").Connection);

        await hub.StopAsync();
        await WaitUntil(() => !Kvm.Current.Machines.Single(m => m.Id == "work").Online);
    }

    [Fact]
    public async Task Hub_rejects_a_report_for_the_other_machine()
    {
        await using var hub = Hub(HomeToken);
        await hub.StartAsync();

        var ex = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync(nameof(IAgentHub.Report), Report("work")));
        Assert.Contains("doesn't match", ex.Message);
    }

    [Fact]
    public async Task Hub_toggle_presses_the_button()
    {
        await using var hub = Hub(HomeToken);
        await hub.StartAsync();

        // No agent confirms (fake driver, no simulation), so it's unconfirmed after the 2 s window, with one press.
        var result = await hub.InvokeAsync<SwitchResult>(nameof(IAgentHub.Toggle));
        Assert.Equal(SwitchOutcome.Unconfirmed, result.Outcome);
        Assert.Equal(1, result.Pulses);
    }

    [Fact]
    public async Task Hub_toggle_is_confirmed_by_a_report_on_the_same_connection()
    {
        await using var hub = Hub(HomeToken);
        await hub.StartAsync();
        await hub.InvokeAsync(nameof(IAgentHub.Report), Report("home", input: true, ReportReason.Startup));

        // The hotkey on Home: toggle, and while it waits, Home reports the keyboard leaving (as the real agent does).
        var toggle = hub.InvokeAsync<SwitchResult>(nameof(IAgentHub.Toggle));
        await Task.Delay(300);
        await hub.InvokeAsync(nameof(IAgentHub.Report), Report("home", input: false)).WaitAsync(TimeSpan.FromSeconds(1));

        var result = await toggle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal("work", result.MachineId);
    }

    [Fact]
    public async Task Hub_takes_audio_launchers_and_large_icons()
    {
        await using var hub = Hub(WorkToken);
        await hub.StartAsync();
        var pc = _app.Services.GetRequiredService<DeskDashboard.Core.PcControl.PcControlState>();

        await hub.InvokeAsync(nameof(IAgentHub.Audio), new AudioStateDto(42, false, "Speakers"));
        await hub.InvokeAsync(nameof(IAgentHub.Launchers), new LauncherListDto([new LauncherDto("zoom", "Zoom", "0123456789abcdef", true)]));
        var png = new byte[100 * 1024]; // well over SignalR's default 32 KB message limit once base64-encoded
        new byte[] { 0x89, 0x50, 0x4E, 0x47 }.CopyTo(png, 0);
        await hub.InvokeAsync(nameof(IAgentHub.Icon), new IconDto("0123456789abcdef", png));

        Assert.Equal(42, pc.Get("work").Audio!.Volume);
        Assert.Equal("zoom", Assert.Single(pc.Get("work").Launchers).Id);
        Assert.True(pc.HasIcon("0123456789abcdef"));

        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync(nameof(IAgentHub.Audio), new AudioStateDto(150, false, null)));

        await hub.StopAsync();
        await WaitUntil(() => pc.Get("work").Audio is null); // offline: volume unknown, launchers kept
        Assert.Single(pc.Get("work").Launchers);
    }

    /// <summary>A fake agent on the hub that answers the Pi's commands and records them.</summary>
    private async Task<(HubConnection Hub, List<string> Got)> FakeAgent(string token, string id, bool input, TimeSpan? delay = null)
    {
        var hub = Hub(token);
        var got = new List<string>();
        async Task<CommandResult> Answer(string what, CommandResult result)
        {
            lock (got) got.Add(what);
            if (delay is { } d) await Task.Delay(d);
            return result;
        }
        hub.On<int, CommandResult>(nameof(IAgentClient.SetVolume), v => Answer($"volume {v}", CommandResult.Done));
        hub.On<int, CommandResult>(nameof(IAgentClient.StepVolume), d => Answer($"step {d}", CommandResult.Done));
        hub.On<bool, CommandResult>(nameof(IAgentClient.SetMute), m => Answer($"mute {m}", CommandResult.Done));
        hub.On<CommandResult>(nameof(IAgentClient.ToggleMute), () => Answer("toggle", CommandResult.Done));
        hub.On<string, CommandResult>(nameof(IAgentClient.Launch), l =>
            Answer($"launch {l}", l == "zoom" ? CommandResult.Done : new CommandResult(CommandOutcome.NotFound, $"No launcher '{l}' on this PC.")));
        hub.On<string?, CommandResult>(nameof(IAgentClient.OpenSlack), id => Answer($"open slack {id}", CommandResult.Done));
        hub.On(nameof(IAgentClient.SlackSeen), () => { lock (got) got.Add("slack seen"); });
        hub.On<string, string, CommandResult>(nameof(IAgentClient.InvokeButton), (p, b) =>
            Answer($"panel {p}/{b}", p == "zoom-meeting" ? CommandResult.Done : new CommandResult(CommandOutcome.NotActive, "Not active.")));
        await hub.StartAsync();
        await hub.InvokeAsync(nameof(IAgentHub.Report), Report(id, input, ReportReason.Startup));
        return (hub, got);
    }

    private DeskDashboard.Core.PcControl.IPcControl Pc => _app.Services.GetRequiredService<DeskDashboard.Core.PcControl.IPcControl>();

    [Fact]
    public async Task Commands_go_to_the_selected_PC_unless_one_is_named()
    {
        var (work, workGot) = await FakeAgent(WorkToken, "work", input: true);
        var (home, homeGot) = await FakeAgent(HomeToken, "home", input: false);
        await using var _w = work;
        await using var _h = home;

        Assert.Equal("work", Pc.DefaultTarget);
        Assert.True((await Pc.SetVolumeAsync(null, 42)).Ok);
        Assert.True((await Pc.ToggleMuteAsync(null)).Ok);
        Assert.True((await Pc.StepVolumeAsync("home", -5)).Ok); // the widget's long-press: the other PC

        Assert.Equal(["volume 42", "toggle"], workGot);
        Assert.Equal(["step -5"], homeGot);
    }

    [Fact]
    public async Task The_PCs_own_answer_comes_back()
    {
        var (work, _) = await FakeAgent(WorkToken, "work", input: true);
        await using var _w = work;

        Assert.True((await Pc.LaunchAsync(null, "zoom")).Ok);
        var refused = await Pc.LaunchAsync(null, "evil");
        Assert.Equal(CommandOutcome.NotFound, refused.Outcome);
        Assert.Contains("evil", refused.Message);
    }

    [Fact]
    public async Task Offline_and_unselected_fail_at_once()
    {
        var (work, _) = await FakeAgent(WorkToken, "work", input: true);
        await using var _w = work;

        var offline = await Pc.SetVolumeAsync("home", 10);
        Assert.Equal(CommandOutcome.Offline, offline.Outcome);
        Assert.Contains("Home", offline.Message);

        await work.StopAsync();
        await WaitUntil(() => Pc.DefaultTarget is null);
        Assert.Equal(CommandOutcome.Offline, (await Pc.SetVolumeAsync(null, 10)).Outcome);
        Assert.Equal(CommandOutcome.Refused, (await Pc.SetVolumeAsync("laptop", 10)).Outcome);
    }

    [Fact]
    public async Task A_PC_that_doesnt_answer_times_out()
    {
        var (work, _) = await FakeAgent(WorkToken, "work", input: true, delay: TimeSpan.FromSeconds(3));
        await using var _w = work;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Pc.SetVolumeAsync(null, 10);
        Assert.Equal(CommandOutcome.Timeout, r.Outcome);
        Assert.InRange(sw.Elapsed.TotalSeconds, 0.9, 2.5);
    }

    [Fact]
    public async Task Http_commands_with_selected_as_the_target()
    {
        var (work, got) = await FakeAgent(WorkToken, "work", input: true);
        await using var _w = work;

        var r = await (await Client(HomeToken).PostAsync("/api/v1/pc/selected/volume/30", null)).Content.ReadFromJsonAsync<CommandResult>(Json);
        Assert.Equal(CommandOutcome.Ok, r!.Outcome);
        await Client(HomeToken).PostAsync("/api/v1/pc/work/mute/on", null);
        await Client(HomeToken).PostAsync("/api/v1/pc/work/launch/zoom", null);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(HomeToken).PostAsync("/api/v1/pc/work/mute/loud", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().PostAsync("/api/v1/pc/work/volume/30", null)).StatusCode);

        Assert.Equal(["volume 30", "mute True", "launch zoom"], got);
    }

    [Fact]
    public async Task Active_profiles_arrive_and_buttons_route_to_the_PC()
    {
        var (work, got) = await FakeAgent(WorkToken, "work", input: true);
        await using var _w = work;
        var panels = _app.Services.GetRequiredService<DeskDashboard.Core.ContextPanels.ContextPanelState>();
        var zoom = new PanelProfileDto("zoom-meeting", "Zoom", [new PanelGroupDto("", [new PanelButtonDto("mute", "Mute", "mic-off")])]);

        await work.InvokeAsync(nameof(IAgentHub.ActiveProfile), new ActiveProfileDto(zoom));
        Assert.Equal("zoom-meeting", panels.Get("work")!.Id);
        await Assert.ThrowsAsync<HubException>(() => work.InvokeAsync(nameof(IAgentHub.ActiveProfile),
            new ActiveProfileDto(zoom with { Id = "bad id" })));

        Assert.True((await Pc.InvokeButtonAsync(null, "zoom-meeting", "mute")).Ok);
        var http = await (await Client(HomeToken).PostAsync("/api/v1/pc/work/panel/sc2/win", null)).Content.ReadFromJsonAsync<CommandResult>(Json);
        Assert.Equal(CommandOutcome.NotActive, http!.Outcome);
        Assert.Equal(["panel zoom-meeting/mute", "panel sc2/win"], got);

        await work.StopAsync();
        await WaitUntil(() => panels.Get("work") is null); // offline: no profile
    }

    [Fact]
    public async Task Slack_and_Claude_usage_arrive_and_slack_commands_reach_the_PC()
    {
        var (work, got) = await FakeAgent(WorkToken, "work", input: true);
        await using var _w = work;
        var slack = _app.Services.GetRequiredService<DeskDashboard.Core.Integrations.SlackState>();
        var claude = _app.Services.GetRequiredService<DeskDashboard.Core.Integrations.ClaudeUsageState>();

        await work.InvokeAsync(nameof(IAgentHub.SlackNotification),
            new SlackNotificationDto("42", "Acme", "Direct message", "Alex", null, SlackKind.DirectMessage, DateTimeOffset.UtcNow, true));
        await work.InvokeAsync(nameof(IAgentHub.SlackSummary), new SlackSummaryDto(1, 1));
        await work.InvokeAsync(nameof(IAgentHub.ClaudeUsage), new ClaudeUsageDto(ClaudeMode.ApiSpend, null, DateTimeOffset.UtcNow, null, null,
            new SpendReading(3.5m, 50m, "2026-11", true, "budget"), [], "otel"));
        await Assert.ThrowsAsync<HubException>(() => work.InvokeAsync(nameof(IAgentHub.SlackSummary), new SlackSummaryDto(1, 5)));

        Assert.Equal("Alex", Assert.Single(slack.Feed()).Notification.Sender);
        Assert.Equal(1, slack.Summary("work").UnseenMentionsAndDms);
        Assert.Equal(3.5m, claude.Get("work")!.Spend!.UsedUsd);

        Assert.True((await Pc.OpenSlackAsync("work", "42")).Ok);
        await Pc.SlackSeenAsync();
        await WaitUntil(() => { lock (got) return got.Contains("slack seen"); });
        Assert.Contains("open slack 42", got);
    }

    [Fact]
    public async Task Select_endpoint_needs_auth_and_reports_the_outcome()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().PostAsync(KvmRoutes.Select("work"), null)).StatusCode);

        await Client(HomeToken).PostAsJsonAsync(KvmRoutes.Report, Report("home"), Json);
        var response = await Client(HomeToken).PostAsync(KvmRoutes.Select("home"), null);
        var result = await response.Content.ReadFromJsonAsync<SwitchResult>(Json);
        Assert.Equal(SwitchOutcome.AlreadySelected, result!.Outcome);

        var unknown = await (await Client(HomeToken).PostAsync(KvmRoutes.Select("laptop"), null)).Content.ReadFromJsonAsync<SwitchResult>(Json);
        Assert.Equal(SwitchOutcome.Refused, unknown!.Outcome);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition not met in 10 s.");
            await Task.Delay(20);
        }
    }
}
