using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;
using DeskDashboard.Contracts;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Integrations;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DeskDashboard.App.Kvm;

/// <summary>
/// The agents' side of the Pi (plan/phases/phase-3-kvm.md § 3.3): token auth, <c>/api/v1/kvm/*</c> and the
/// <c>/hubs/agent</c> SignalR hub.
/// </summary>
public static class KvmApi
{
    /// <summary>Agent token only.</summary>
    public const string AgentPolicy = "Agent";

    /// <summary>Agent token or the admin cookie (switching from the admin site, the panel's tools, or an agent).</summary>
    public const string ControlPolicy = "Control";

    private const string AgentOrCookieScheme = "AgentOrCookie";

    /// <summary>Call after the admin site's <c>AddDeskDashAdmin</c> (which adds the cookie scheme).</summary>
    public static IServiceCollection AddKvmApi(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, AgentTokenHandler>(AgentTokenHandler.SchemeName, _ => { })
            // A bearer header means an agent (401 on failure); anything else is the browser (redirect to /login).
            .AddPolicyScheme(AgentOrCookieScheme, AgentOrCookieScheme, o => o.ForwardDefaultSelector = http =>
                AgentTokenHandler.BearerToken(http.Request) is null
                    ? CookieAuthenticationDefaults.AuthenticationScheme
                    : AgentTokenHandler.SchemeName);

        services.AddAuthorizationBuilder()
            .AddPolicy(AgentPolicy, p => p.AddAuthenticationSchemes(AgentTokenHandler.SchemeName).RequireClaim(AgentTokenHandler.MachineClaim))
            .AddPolicy(ControlPolicy, p => p.AddAuthenticationSchemes(AgentOrCookieScheme).RequireAuthenticatedUser());

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJsonContext.Default);
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        services.AddSignalR(o =>
        {
            o.KeepAliveInterval = TimeSpan.FromSeconds(15);
            o.ClientTimeoutInterval = TimeSpan.FromSeconds(45);
            // Toggle waits up to ConfirmSeconds for the confirming report, which often arrives on the same connection
            // (the PC that pressed the hotkey reporting its keyboard leaving). One call at a time would deadlock that.
            o.MaximumParallelInvocationsPerClient = 2;
            // Launcher icons arrive as base64 PNGs (up to IconDto.MaxBytes); the default limit is 32 KB.
            o.MaximumReceiveMessageSize = 1024 * 1024;
        }).AddJsonProtocol(o =>
        {
            o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJsonContext.Default);
            o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        services.AddHostedService<KvmStateBroadcaster>();
        return services;
    }

    public static IEndpointRouteBuilder MapKvmApi(this IEndpointRouteBuilder app)
    {
        app.MapPost(KvmRoutes.Report, (KvmReport report, HttpContext http, KvmStateService kvm) =>
        {
            if (!string.Equals(report.MachineId, http.User.AgentMachineId(), StringComparison.OrdinalIgnoreCase))
                return Results.Problem("The report's machineId doesn't match the token.", statusCode: StatusCodes.Status403Forbidden);
            return kvm.Accept(report, AgentConnection.Http) is { } error
                ? Results.Problem(error, statusCode: StatusCodes.Status400BadRequest)
                : Results.Ok(kvm.Current);
        }).RequireAuthorization(AgentPolicy);

        app.MapGet(KvmRoutes.State, (IKvmState kvm) => kvm.Current).RequireAuthorization(ControlPolicy);

        // Self-update (Phase 8): what package the Pi carries, and this PC's zip (the machine comes from the token).
        app.MapGet(KvmRoutes.PackageInfo, ([Microsoft.AspNetCore.Mvc.FromServices] DeskDashboard.Admin.Kvm.AgentPackage package) =>
            package.FullVersion is { } v && package.ExeSha256() is { } hash ? Results.Ok(new AgentPackageInfo(v, hash, package.BuiltAt)) : Results.NotFound())
            .RequireAuthorization(AgentPolicy);
        app.MapGet(KvmRoutes.Package, async (HttpContext http, IOptionsMonitor<KvmOptions> kvm,
            [Microsoft.AspNetCore.Mvc.FromServices] DeskDashboard.Core.Diagnostics.ISystemStatus system,
            [Microsoft.AspNetCore.Mvc.FromServices] DeskDashboard.Admin.Kvm.AgentPackage package) =>
        {
            var machine = kvm.CurrentValue.Machines.FirstOrDefault(m => string.Equals(m.Id, http.User.AgentMachineId(), StringComparison.OrdinalIgnoreCase));
            if (machine is null) return Results.NotFound();
            if (!package.IsAvailable) return Results.NotFound();
            var s = system.Read();
            var zip = await package.BuildAsync(machine, s.IPv4 is { } ip ? $"http://{ip}" : $"http://{s.HostName}.local", http.RequestAborted);
            http.Response.RegisterForDispose(new DeleteOnDispose(zip));
            return Results.File(zip, "application/zip", DeskDashboard.Admin.Kvm.AgentPackage.FileName(machine));
        }).RequireAuthorization(AgentPolicy);

        // The agent's Settings page renames its own PC (Phase 8.3): saved like the admin KVM page does (the whole PC
        // list into settings.json), so the panel, the admin site and both agents pick it up through IOptionsMonitor.
        app.MapPut(KvmRoutes.AgentName, async (AgentNameDto body, HttpContext http, IOptionsMonitor<KvmOptions> kvm,
            [Microsoft.AspNetCore.Mvc.FromServices] DeskDashboard.Core.Settings.SettingsStore store) =>
        {
            var name = body.DisplayName?.Trim() ?? "";
            if (name.Length is 0 or > AgentNameDto.MaxLength)
                return Results.Problem($"The name must be 1–{AgentNameDto.MaxLength} characters.", statusCode: StatusCodes.Status400BadRequest);
            var id = http.User.AgentMachineId();
            var machines = kvm.CurrentValue.Machines;
            if (!machines.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))) return Results.NotFound();
            var list = machines.Select(m => new KvmMachine
            {
                Id = m.Id, Port = m.Port, Accent = m.Accent, Token = m.Token,
                DisplayName = string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase) ? name : m.DisplayName,
            }).ToList();
            var result = await store.SaveSectionAsync($"{KvmOptions.SectionName}:{nameof(KvmOptions.Machines)}", list, http.RequestAborted);
            return result.Saved ? Results.NoContent()
                : Results.Problem(string.Join(" ", result.Errors.Select(e => e.ErrorMessage)), statusCode: StatusCodes.Status400BadRequest);
        }).RequireAuthorization(AgentPolicy);

        // A PC's volume and launchers as the Pi knows them, and commands to it (Phase 4; the admin page, testing,
        // Stream Deck-style tools). "selected" as the machine id means whichever PC has the KVM.
        // Cached launcher icons (the admin PC Controls page).
        app.MapGet("/api/v1/icons/{hash}", (string hash, PcControlState pc) =>
            pc.HasIcon(hash) && pc.IconPath(hash) is { } path ? Results.File(path, "image/png") : Results.NotFound())
            .RequireAuthorization(ControlPolicy);

        var pcApi = app.MapGroup("/api/v1/pc/{machineId}").RequireAuthorization(ControlPolicy);
        pcApi.MapGet("", (string machineId, KvmStateService kvm, PcControlState pc) =>
            kvm.IsKnown(machineId) ? Results.Ok(pc.Get(machineId)) : Results.NotFound());
        // Typed results (not IResult), so .NET treats them as API endpoints: 401 rather than a login redirect.
        pcApi.MapPost("/volume/{volume:int}", (string machineId, int volume, IPcControl pc, HttpContext http) =>
            pc.SetVolumeAsync(Target(machineId), volume, http.RequestAborted));
        pcApi.MapPost("/volume/step/{delta:int}", (string machineId, int delta, IPcControl pc, HttpContext http) =>
            pc.StepVolumeAsync(Target(machineId), delta, http.RequestAborted));
        pcApi.MapPost("/mute/{mode:regex(^(on|off|toggle)$)}", (string machineId, string mode, IPcControl pc, HttpContext http) =>
            mode == "toggle" ? pc.ToggleMuteAsync(Target(machineId), http.RequestAborted)
                : pc.SetMuteAsync(Target(machineId), mode == "on", http.RequestAborted));
        pcApi.MapPost("/launch/{launcherId}", (string machineId, string launcherId, IPcControl pc, HttpContext http) =>
            pc.LaunchAsync(Target(machineId), launcherId, http.RequestAborted));

        // Context panels (Phase 5): each PC's active profile, and a button press as if tapped on the panel.
        app.MapGet("/api/v1/panels", (ContextPanelState panels) => panels.All).RequireAuthorization(ControlPolicy);
        pcApi.MapPost("/panel/{profileId}/{buttonId}", (string machineId, string profileId, string buttonId, IPcControl pc, HttpContext http) =>
            pc.InvokeButtonAsync(Target(machineId), profileId, buttonId, http.RequestAborted));

        app.MapPost(KvmRoutes.SelectTemplate, (string machineId, HttpContext http, IKvmSwitch kvm) =>
            kvm.SelectAsync(machineId, Caller(http), http.RequestAborted)).RequireAuthorization(ControlPolicy);

        app.MapPost(KvmRoutes.Toggle, (HttpContext http, IKvmSwitch kvm) =>
            kvm.ToggleAsync(Caller(http), http.RequestAborted)).RequireAuthorization(ControlPolicy);

        app.MapHub<AgentHub>(KvmRoutes.Hub);
        return app;
    }

    private static string? Target(string machineId) => machineId.Equals("selected", StringComparison.OrdinalIgnoreCase) ? null : machineId;

    /// <summary>"api (home)" for an agent's token, "api (admin)" for the admin cookie: who asked for a press, in the log.</summary>
    private static string Caller(HttpContext http) => $"api ({http.User.AgentMachineId() ?? "admin"})";
}

/// <summary>The agents' persistent connection (plan/05-kvm-agent.md § Command channel).</summary>
[Authorize(Policy = KvmApi.AgentPolicy)]
public sealed class AgentHub(KvmStateService kvm, IKvmSwitch kvmSwitch, PcControlState pc, ContextPanelState panels, SlackState slack,
    ClaudeUsageState claude, AgentConnections connections, ILogger<AgentHub> logger, DeskDashboard.Core.Calendar.CalendarState? calendar = null) : Hub<IAgentClient>, IAgentHub
{
    private string MachineId => Context.User?.AgentMachineId() ?? throw new HubException("No machine.");

    public override async Task OnConnectedAsync()
    {
        kvm.AgentConnected(MachineId);
        connections.Add(MachineId, Context.ConnectionId);
        logger.LogInformation("Agent {Machine} connected ({Transport})", MachineId,
            Context.Features.Get<Microsoft.AspNetCore.Http.Connections.Features.IHttpTransportFeature>()?.TransportType);
        await Clients.Caller.State(kvm.Current);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(MachineId, Context.ConnectionId);
        kvm.AgentDisconnected(MachineId);
        if (kvm.Current.Machines.FirstOrDefault(m => string.Equals(m.Id, MachineId, StringComparison.OrdinalIgnoreCase)) is { Online: false })
        {
            pc.ClearAudio(MachineId);
            panels.Clear(MachineId);
        }
        logger.LogInformation("Agent {Machine} disconnected{Reason}", MachineId, exception is null ? "" : $": {exception.Message}");
        return base.OnDisconnectedAsync(exception);
    }

    public Task Report(KvmReport report)
    {
        if (!string.Equals(report.MachineId, MachineId, StringComparison.OrdinalIgnoreCase))
            throw new HubException("The report's machineId doesn't match the token.");
        if (kvm.Accept(report, AgentConnection.Hub) is { } error)
            throw new HubException(error);
        return Task.CompletedTask;
    }

    public Task Audio(AudioStateDto audio) => Check(pc.SetAudio(MachineId, audio));

    public Task Launchers(LauncherListDto launchers) => Check(pc.SetLaunchers(MachineId, launchers));

    public Task Icon(IconDto icon) => Check(pc.AddIcon(icon));

    public Task ActiveProfile(ActiveProfileDto active) => Check(panels.Set(MachineId, active));

    public Task SlackNotification(SlackNotificationDto notification) => Check(slack.Add(MachineId, notification));

    public Task SlackSummary(SlackSummaryDto summary) => Check(slack.SetSummary(MachineId, summary));

    public Task ClaudeUsage(ClaudeUsageDto usage) => Check(claude.Set(MachineId, usage));

    public Task Calendar(CalendarDto calendarDto) => Check(calendar?.Set(MachineId, calendarDto));

    private static Task Check(string? error) => error is null ? Task.CompletedTask : throw new HubException(error);

    public Task<SwitchResult> Toggle() => kvmSwitch.ToggleAsync($"hotkey ({MachineId})", Context.ConnectionAborted);
}

/// <summary>Pushes every KVM state change to the connected agents (their tray icons).</summary>
public sealed class KvmStateBroadcaster(IKvmState kvm, IHubContext<AgentHub, IAgentClient> hub, ILogger<KvmStateBroadcaster> logger)
    : IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        kvm.Changed += OnChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        kvm.Changed -= OnChanged;
        return Task.CompletedTask;
    }

    private async void OnChanged(object? sender, KvmStateDto state)
    {
        try
        {
            await hub.Clients.All.State(state);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't push the KVM state to the agents");
        }
    }
}

/// <summary>Deletes a temp file once the response is sent.</summary>
internal sealed class DeleteOnDispose(string path) : IDisposable
{
    public void Dispose()
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
