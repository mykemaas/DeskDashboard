using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Panels;

/// <summary>
/// Context panels on the PC (plan/11-context-panels.md): scans the windows every <see cref="ScanInterval"/> (and at
/// once when the foreground window changes), matches panels.json's profiles, and after the profile has been stable for
/// <see cref="Debounce"/> tells the Pi (custom icons first). Window titles and process names never leave the PC: the Pi
/// gets only the profile's labels and icons. <see cref="InvokeAsync"/> runs a tapped button after re-checking that its
/// profile is still active (and, for Foreground profiles, still in front), with the focus options.
/// </summary>
public sealed class PanelService : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan ScanInterval = TimeSpan.FromMilliseconds(500);

    private readonly PanelStore _store;
    private readonly IWindowSystem _windows;
    private readonly IMicUsage _mic;
    private readonly ActionRunner _runner;
    private readonly Func<string, object, Task> _push;
    private readonly PanelIcons _icons;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private readonly SemaphoreSlim _invokeGate = new(1, 1);
    private readonly Dictionary<nint, DateTimeOffset> _lastForeground = [];
    private ITimer? _timer;
    private ProfileMatch? _published;
    private bool _publishedOnce;
    private string? _pendingId;
    private DateTimeOffset _pendingSince;
    private bool _profilesChanged;

    public PanelService(PanelStore store, IWindowSystem windows, IMicUsage mic, ActionRunner runner,
        Func<string, object, Task> push, ILogger? logger = null, TimeProvider? time = null)
    {
        _store = store;
        _windows = windows;
        _mic = mic;
        _runner = runner;
        _push = push;
        _icons = new PanelIcons(store.Directory_);
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _store.Changed += (_, _) =>
        {
            lock (_gate) _profilesChanged = true;
            Evaluate();
        };
    }

    /// <summary>The profile the Pi was last told about, or null.</summary>
    public PanelProfileDto? Active { get; private set; }

    /// <summary>The published profile changed (for the CLI's --watch).</summary>
    public event EventHandler<PanelProfileDto?>? ActiveChanged;

    /// <summary>Starts the periodic scan.</summary>
    public void Start() => _timer = _time.CreateTimer(_ => Evaluate(), null, TimeSpan.Zero, ScanInterval);

    /// <summary>The foreground window changed: look now rather than at the next scan.</summary>
    public void Poke() => ThreadPool.QueueUserWorkItem(_ => Evaluate());

    /// <summary>One scan, match and debounce step. Safe from any thread.</summary>
    public void Evaluate()
    {
        try
        {
            bool publish;
            lock (_gate)
            {
                var now = _time.GetUtcNow();
                var match = ProfileMatcher.Match(_store.Compiled, Snapshot(now));
                var id = match?.Profile.Id;
                if (string.Equals(id, _published?.Profile.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingId = id;
                    _published = match; // the same profile; its window may have changed
                    publish = _profilesChanged || !_publishedOnce;
                }
                else if (!string.Equals(id, _pendingId, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingId = id;
                    _pendingSince = now;
                    publish = false;
                }
                else
                {
                    publish = now - _pendingSince >= Debounce;
                    if (publish) _published = match;
                }
                if (publish)
                {
                    _profilesChanged = false;
                    _publishedOnce = true;
                }
            }
            if (publish) _ = PublishAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Panel scan failed: {Error}", ex.Message);
        }
    }

    private WindowSnapshot Snapshot(DateTimeOffset now)
    {
        var (windows, foreground) = _windows.Scan();
        if (foreground is not null) _lastForeground[foreground.Handle] = now;
        if (_lastForeground.Count > 256)
        {
            var alive = windows.Select(w => w.Handle).ToHashSet();
            foreach (var gone in _lastForeground.Keys.Where(h => !alive.Contains(h)).ToList()) _lastForeground.Remove(gone);
        }
        var mic = _store.Compiled.Any(p => p.Profile.Match.MicInUse) ? _mic.Read() : MicUsers.None;
        return new WindowSnapshot(windows, foreground, mic, new Dictionary<nint, DateTimeOffset>(_lastForeground));
    }

    /// <summary>Tells the Pi the current profile (after a hub (re)connect, or a change). Icons go first.</summary>
    public async Task PublishAsync()
    {
        await _publishGate.WaitAsync();
        try
        {
            CompiledProfile? profile;
            lock (_gate) profile = _published?.Profile;
            var dto = profile?.ToDto(_icons.ForPi);
            if (profile is not null)
            {
                foreach (var b in profile.Profile.AllGroups.SelectMany(g => g.Buttons).Where(b => PanelIcons.IsFile(b.Icon)))
                    if (_icons.Load(b.Icon!) is { } png) await _push(nameof(IAgentHub.Icon), png);
            }
            if (dto?.Validate() is { } problem)
            {
                _logger.LogWarning("Profile {Profile} can't be shown on the panel: {Problem}", dto.Id, problem);
                dto = null;
            }
            var changed = Active?.Id != dto?.Id;
            Active = dto;
            await _push(nameof(IAgentHub.ActiveProfile), new ActiveProfileDto(dto));
            if (changed)
            {
                _logger.LogInformation("Active profile: {Profile}", dto?.Id ?? "none");
                ActiveChanged?.Invoke(this, dto);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Publishing the active profile failed: {Error}", ex.Message);
        }
        finally
        {
            _publishGate.Release();
        }
    }

    /// <summary>
    /// A button was tapped on the panel. Refuses with <see cref="CommandOutcome.NotActive"/> unless the profile is the
    /// published one and still matches now; for a Foreground profile (or with <c>"Focus": "Profile"</c>), refuses with
    /// <see cref="CommandOutcome.NotForeground"/> unless its window is in front before anything is typed. One button
    /// at a time.
    /// </summary>
    public async Task<CommandResult> InvokeAsync(string profileId, string buttonId)
    {
        await _invokeGate.WaitAsync();
        try
        {
            CompiledProfile? profile;
            WindowInfo? window;
            lock (_gate)
            {
                profile = _published?.Profile;
                if (profile is null || !string.Equals(profile.Id, profileId, StringComparison.OrdinalIgnoreCase))
                    return new CommandResult(CommandOutcome.NotActive, $"'{profileId}' isn't active on this PC.");
                window = ProfileMatcher.Window(profile, Snapshot(_time.GetUtcNow()));
            }
            if (window is null) return new CommandResult(CommandOutcome.NotActive, $"{profile.Profile.Name} isn't active any more.");
            if (profile.Find(buttonId) is not { } found) return new CommandResult(CommandOutcome.NotFound, $"No button '{buttonId}' in {profile.Profile.Name}.");

            return await RunAsync(profile, window, found.Action);
        }
        finally
        {
            _invokeGate.Release();
        }
    }

    /// <summary>
    /// The editor's Test (Phase 8.5): runs one button of a profile that may not be saved yet, exactly as a tap on the
    /// panel would (focus first, give it back), against that profile's window if it matches now.
    /// </summary>
    public async Task<CommandResult> TestAsync(PanelProfile draft, string buttonId)
    {
        var (profile, error) = CompiledProfile.Compile(draft);
        if (profile is null) return new CommandResult(CommandOutcome.Failed, error);
        if (profile.Find(buttonId) is not { } found) return new CommandResult(CommandOutcome.NotFound, "Save the button first.");
        await _invokeGate.WaitAsync();
        try
        {
            WindowInfo? window;
            lock (_gate) window = ProfileMatcher.Window(profile, Snapshot(_time.GetUtcNow()));
            if (window is null) return new CommandResult(CommandOutcome.NotActive, $"{draft.Name} doesn't match now ({Why(profile)}).");
            return await RunAsync(profile, window, found.Action);
        }
        finally
        {
            _invokeGate.Release();
        }
    }

    /// <summary>Whether a (draft) profile matches right now, and why not if it doesn't: the editor's live check.</summary>
    public (bool Matches, string Why) Check(PanelProfile draft)
    {
        var (profile, error) = CompiledProfile.Compile(draft);
        if (profile is null) return (false, error!);
        lock (_gate)
        {
            var s = Snapshot(_time.GetUtcNow());
            return ProfileMatcher.Window(profile, s) is { } w ? (true, w.Title) : (false, Why(profile, s));
        }
    }

    private string Why(CompiledProfile p) { lock (_gate) return Why(p, Snapshot(_time.GetUtcNow())); }

    private static string Why(CompiledProfile p, WindowSnapshot s)
    {
        var m = p.Profile.Match;
        var mine = s.Windows.Where(w => string.Equals(w.Process, m.Process, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return $"{m.Process} isn't running";
        if (p.Title is not null && !mine.Any(w => p.Title.IsMatch(w.Title))) return "no window title matches";
        if (m.Mode == MatchMode.Foreground && (s.Foreground is null || !ProfileMatcher.Matches(p, s.Foreground))) return $"{m.Process} isn't in front";
        if (m.MicInUse && !ProfileMatcher.UsesMic(p, s)) return $"{m.Process} isn't using the microphone";
        return "it doesn't match";
    }

    private async Task<CommandResult> RunAsync(CompiledProfile profile, WindowInfo window, AgentAction baseAction)
    {
        {
            var action = profile.Profile.Game ? baseAction.WithScanCodes() : baseAction;
            var o = action.Options;
            var focus = o.FocusProfile && action.SendsInput;
            nint previous = 0;
            var wasMinimized = false;
            if (focus)
            {
                previous = _windows.Foreground();
                wasMinimized = _windows.IsMinimized(window.Handle);
                if (!_windows.Focus(window.Handle))
                    return new CommandResult(CommandOutcome.NotForeground, $"Windows didn't let {profile.Profile.Name} come to the front; nothing was sent.");
                if (o.FocusSettleMs > 0) await Task.Delay(o.FocusSettleMs);
                if (_windows.Foreground() != window.Handle)
                    return new CommandResult(CommandOutcome.NotForeground, $"{profile.Profile.Name} lost focus; nothing was sent.");
            }
            else if (profile.Profile.Match.Mode == MatchMode.Foreground && action.SendsInput && _windows.Foreground() != window.Handle)
            {
                return new CommandResult(CommandOutcome.NotForeground, $"{profile.Profile.Name} isn't in front; nothing was sent.");
            }

            var result = await _runner.RunAsync(action);

            if (focus && o.RestoreFocus && previous != 0 && previous != window.Handle)
            {
                if (o.FocusSettleMs > 0) await Task.Delay(o.FocusSettleMs);
                if (wasMinimized) _windows.Minimize(window.Handle);
                _windows.Focus(previous);
            }
            return result;
        }
    }

    public void Dispose() => _timer?.Dispose();
}
