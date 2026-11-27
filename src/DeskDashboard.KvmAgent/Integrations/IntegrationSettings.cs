using System.Text.Json;
using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Launchers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>Slack on this PC (plan/12-slack.md § Configuration). Decided here; the Pi only displays.</summary>
public sealed record SlackSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Send the first 120 characters of each message to the Pi. Off by default.</summary>
    public bool ShowPreview { get; init; }

    public List<SlackKind> Kinds { get; init; } = [SlackKind.DirectMessage, SlackKind.Mention, SlackKind.Thread, SlackKind.Keyword];
}

/// <summary>Claude Code on this PC (plan/13-claude-code-usage.md).</summary>
public sealed record ClaudeSettings
{
    /// <summary>The status line relay is installed in ~/.claude/settings.json (Connect in the editor).</summary>
    public bool Connected { get; init; }

    /// <summary>Connect also points Claude Code's OpenTelemetry at the agent (unless it's already set elsewhere).</summary>
    public bool Telemetry { get; init; } = true;

    /// <summary>Overrides the mode `claude auth status` detects: Subscription, GatewaySpend, ApiSpend, CloudSpend.</summary>
    public ClaudeMode? Mode { get; init; }

    /// <summary>Your monthly budget for API/cloud spend mode (a budget, not the Console's real limit).</summary>
    public decimal? MonthlyBudgetUsd { get; init; }

    /// <summary>The user's own <c>statusLine</c> before Connect, restored by Disconnect and run by the relay.</summary>
    public JsonObject? PreviousStatusLine { get; init; }

    /// <summary>The <c>env</c> keys Connect added (so Disconnect removes only those).</summary>
    public List<string>? AddedEnv { get; init; }

    /// <summary>Projects whose own status line the relay was put in front of (their settings.local.json), for Disconnect.</summary>
    public List<ConnectedProject>? Projects { get; init; }
}

/// <summary>A project the relay was added to: its folder, and its settings.local.json status line before (null: it had none there).</summary>
public sealed record ConnectedProject
{
    public string Dir { get; init; } = "";
    public JsonObject? PreviousLocal { get; init; }
}

public sealed record IntegrationSettings
{
    public SlackSettings Slack { get; init; } = new();
    public ClaudeSettings Claude { get; init; } = new();
    public CalendarSettings Calendar { get; init; } = new();
}

/// <summary>
/// <c>integrations.json</c> beside the agent's config (with launchers.json and panels.json): this PC's Slack and Claude
/// Code settings, edited in the agent's editor and watched. A bad file keeps the last good settings.
/// </summary>
public sealed class IntegrationSettingsStore : IDisposable
{
    public const string FileName = "integrations.json";

    private readonly ILogger _logger;
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _debounce;

    public IntegrationSettingsStore(string directory, ILogger? logger = null, bool watch = true)
    {
        _logger = logger ?? NullLogger.Instance;
        Directory_ = directory;
        Path = System.IO.Path.Combine(directory, FileName);
        _debounce = new System.Threading.Timer(_ => Reload());
        Reload();
        if (!watch || !Directory.Exists(directory)) return;
        _watcher = new FileSystemWatcher(directory, FileName) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        FileSystemEventHandler changed = (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.EnableRaisingEvents = true;
    }

    public string Path { get; }
    public string Directory_ { get; }
    public IntegrationSettings Current { get; private set; } = new();
    public event EventHandler? Changed;

    public void Reload()
    {
        try
        {
            var next = File.Exists(Path) ? JsonSerializer.Deserialize<IntegrationSettings>(File.ReadAllText(Path), LauncherStore.Json) ?? new() : new();
            if (JsonSerializer.Serialize(next, LauncherStore.Json) == JsonSerializer.Serialize(Current, LauncherStore.Json)) return;
            Current = next;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("{Path}: {Error}; keeping the previous settings", Path, ex.Message);
        }
    }

    public void Save(IntegrationSettings settings)
    {
        Directory.CreateDirectory(Directory_);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, LauncherStore.Json));
        File.Move(tmp, Path, overwrite: true);
        Reload();
    }

    public void Update(Func<IntegrationSettings, IntegrationSettings> change) => Save(change(Current));

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce.Dispose();
    }
}
