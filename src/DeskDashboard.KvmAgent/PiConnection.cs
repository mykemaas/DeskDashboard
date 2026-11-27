using System.Text.Json.Serialization;
using DeskDashboard.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// The agent's link to the Pi (plan/05-kvm-agent.md § Command channel): an outbound SignalR connection to
/// <c>/hubs/agent</c> with automatic reconnect (0, 2, 5, 10, 30 s, then every 30 s), and the HTTP API as the fallback
/// whenever the hub is down. The agent stays the client, so the PC needs no inbound firewall rule.
/// </summary>
public sealed class PiConnection : IReportSink, IAsyncDisposable
{
    private static readonly TimeSpan[] ReconnectDelays =
        [TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    private readonly HubConnection _hub;
    private readonly PiClient _http;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private Task? _connectLoop;

    public PiConnection(AgentOptions options, PiClient http, ILogger? logger = null)
    {
        _http = http;
        _logger = logger ?? NullLogger.Instance;
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(options.DashboardUrl.TrimEnd('/') + "/"), KvmRoutes.Hub.TrimStart('/')), o =>
            {
                o.AccessTokenProvider = () => Task.FromResult<string?>(options.Token);
                o.Headers["User-Agent"] = $"DeskDashboard-KvmAgent/{AgentCore.Version}";
            })
            .WithAutomaticReconnect(new ForeverRetryPolicy())
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJsonContext.Default);
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            })
            .Build();
        _hub.KeepAliveInterval = TimeSpan.FromSeconds(15);
        _hub.ServerTimeout = TimeSpan.FromSeconds(45);

        _hub.On<KvmStateDto>(nameof(IAgentClient.State), s =>
        {
            LastState = s;
            StateReceived?.Invoke(this, s);
        });
        _hub.Reconnecting += ex =>
        {
            _logger.LogWarning("Hub connection lost ({Error}); reconnecting, HTTP meanwhile", ex?.Message ?? "closed");
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        };
        _hub.Reconnected += _ =>
        {
            _logger.LogInformation("Hub reconnected");
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
            Connected?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        };
        _hub.Closed += ex =>
        {
            // Automatic reconnect gave up (it doesn't with ForeverRetryPolicy) or StopAsync: start over unless stopping.
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
            if (!_stop.IsCancellationRequested) _connectLoop = ConnectLoopAsync();
            return Task.CompletedTask;
        };
    }

    public bool IsConnected => _hub.State == HubConnectionState.Connected;

    /// <summary>Answers the Pi's commands (client results). Call once, before <see cref="Start"/>.</summary>
    public void RegisterCommands(IAgentCommands commands)
    {
        _hub.On<int, CommandResult>(nameof(IAgentClient.SetVolume), v => Logged("SetVolume", () => commands.SetVolumeAsync(v)));
        _hub.On<int, CommandResult>(nameof(IAgentClient.StepVolume), d => Logged("StepVolume", () => commands.StepVolumeAsync(d)));
        _hub.On<bool, CommandResult>(nameof(IAgentClient.SetMute), m => Logged("SetMute", () => commands.SetMuteAsync(m)));
        _hub.On<CommandResult>(nameof(IAgentClient.ToggleMute), () => Logged("ToggleMute", commands.ToggleMuteAsync));
        _hub.On<string, CommandResult>(nameof(IAgentClient.Launch), id => Logged($"Launch {id}", () => commands.LaunchAsync(id)));
        _hub.On<string, string, CommandResult>(nameof(IAgentClient.InvokeButton), (p, b) => Logged($"Panel {p}/{b}", () => commands.InvokeButtonAsync(p, b)));
        _hub.On<string?, CommandResult>(nameof(IAgentClient.OpenSlack), id => Logged("OpenSlack", () => commands.OpenSlackAsync(id)));
        _hub.On(nameof(IAgentClient.SlackSeen), () => commands.SlackSeenAsync());
        _hub.On<string, CommandResult>(nameof(IAgentClient.JoinMeeting), id => Logged("JoinMeeting", () => commands.JoinMeetingAsync(id)));
    }

    private async Task<CommandResult> Logged(string what, Func<Task<CommandResult>> run)
    {
        try
        {
            var result = await run();
            if (!result.Ok) _logger.LogWarning("{Command} from the Pi: {Outcome} {Message}", what, result.Outcome, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Command} from the Pi failed", what);
            return new CommandResult(CommandOutcome.Failed, ex.Message);
        }
    }

    /// <summary>Sends a hub message if connected; there is no HTTP fallback for these (the next connect resends them).</summary>
    public async Task PushAsync(string method, object payload)
    {
        if (!IsConnected) return;
        try { await _hub.InvokeAsync(method, payload, _stop.Token); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogDebug("{Method} push failed: {Error}", method, ex.Message); }
    }

    /// <summary>The Pi's KVM picture, pushed on connect and on every change (or from the last HTTP report).</summary>
    public KvmStateDto? LastState { get; private set; }

    /// <summary>The last time a report or the hub reached the Pi.</summary>
    public DateTimeOffset? LastContact { get; private set; }

    public event EventHandler<KvmStateDto>? StateReceived;
    public event EventHandler? ConnectionChanged;

    /// <summary>The hub (re)connected: the agent sends its full state again.</summary>
    public event EventHandler? Connected;

    /// <summary>Connects in the background; the first connection is retried every 30 s (automatic reconnect only covers later drops).</summary>
    public void Start() => _connectLoop = ConnectLoopAsync();

    private async Task ConnectLoopAsync()
    {
        var attempt = 0;
        while (!_stop.IsCancellationRequested && _hub.State == HubConnectionState.Disconnected)
        {
            try
            {
                await _hub.StartAsync(_stop.Token);
                _logger.LogInformation("Hub connected");
                LastContact = DateTimeOffset.Now;
                ConnectionChanged?.Invoke(this, EventArgs.Empty);
                Connected?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (attempt == 0 || attempt % 10 == 0) _logger.LogWarning("Hub connect failed: {Error}", ex.Message);
                attempt++;
                try { await Task.Delay(ReconnectDelays[Math.Min(attempt, ReconnectDelays.Length - 1)], _stop.Token); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    public async Task<bool> SendAsync(KvmReport report, CancellationToken ct)
    {
        if (IsConnected)
        {
            try
            {
                await _hub.InvokeAsync(nameof(IAgentHub.Report), report, ct);
                LastContact = DateTimeOffset.Now;
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Hub report failed ({Error}); trying HTTP", ex.Message);
            }
        }
        var ok = await _http.SendAsync(report, ct);
        if (ok)
        {
            LastContact = DateTimeOffset.Now;
            if (_http.LastState is { } s)
            {
                LastState = s;
                StateReceived?.Invoke(this, s);
            }
        }
        return ok;
    }

    /// <summary>The hotkey: press the KVM button through the Pi and wait for its confirmation.</summary>
    public async Task<SwitchResult?> ToggleAsync(CancellationToken ct)
    {
        if (IsConnected)
        {
            try { return await _hub.InvokeAsync<SwitchResult>(nameof(IAgentHub.Toggle), ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning("Hub toggle failed ({Error}); trying HTTP", ex.Message); }
        }
        return await _http.ToggleAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try { await _hub.DisposeAsync(); } catch (Exception) { }
        if (_connectLoop is not null) { try { await _connectLoop; } catch (Exception) { } }
        _stop.Dispose();
    }

    private sealed class ForeverRetryPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) =>
            ReconnectDelays[Math.Min((int)context.PreviousRetryCount, ReconnectDelays.Length - 1)];
    }
}
