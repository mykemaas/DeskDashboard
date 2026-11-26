using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.KvmAgent.Settings;

public enum HotkeyRegistration { Registered, Taken, Invalid, Paused }

public sealed record ConnectionCheck(bool Ok, string Message);

/// <summary>What the Settings page reads and changes (Phase 8.3). Every change is saved to appsettings.json and applied live where it can be.</summary>
public interface IAgentSettings
{
    /// <summary>A copy of the settings the agent runs with.</summary>
    AgentOptions Current { get; }

    string ConfigPath { get; }
    HotkeyRegistration HotkeyState { get; }

    /// <summary>Saves one change; null when saved, else what's wrong (nothing is saved then).</summary>
    string? Save(Action<AgentOptions> change);

    /// <summary>The recorder needs to see the keys, so the agent lets go of its hotkey while it's open.</summary>
    void PauseHotkey(bool paused);

    Task<ConnectionCheck> CheckConnectionAsync(string url, string token);

    /// <summary>
    /// Renames this PC on the panel: the Pi keeps the name (the admin KVM page edits the same one), then the local
    /// config follows. Null when done, else why not.
    /// </summary>
    Task<string?> RenameAsync(string name);
    Task<IReadOnlyDictionary<string, UsbDevice>> UsbDevicesAsync();

    /// <summary>Null when the agent isn't installed (no sign-in task or shortcut).</summary>
    Task<bool?> StartsAtSignInAsync();
    Task<string?> SetStartsAtSignInAsync(bool on);

    /// <summary>Reads a downloaded package and saves its address, token and name; the agent then restarts. Returns what happened.</summary>
    string ImportPackage(string path);

    void Restart();
    IReadOnlyList<string> Uninstall(bool removeData);
}

/// <summary>The running agent's settings: Program builds it with the parts it changes.</summary>
internal sealed class AgentSettingsController(
    AgentOptions live,
    string path,
    AgentWindow window,
    Action onHotkey,
    AgentCore core,
    Action changed,
    Action shutdown,
    ILogger logger) : IAgentSettings
{
    private bool _paused;

    public AgentOptions Current
    {
        get
        {
            var copy = new AgentOptions { MachineId = live.MachineId };
            AgentSettingsFile.CopyTo(live, copy);
            return copy;
        }
    }

    public string ConfigPath => path;
    public HotkeyRegistration HotkeyState { get; private set; } = HotkeyRegistration.Invalid;

    /// <summary>Registers <see cref="AgentOptions.ToggleHotkey"/> (at start and whenever it changes).</summary>
    public HotkeyRegistration ApplyHotkey()
    {
        if (Hotkey.Parse(live.ToggleHotkey) is not { } hk)
        {
            window.UnregisterHotkey();
            logger.LogWarning("Agent:ToggleHotkey '{Hotkey}' isn't a valid hotkey (e.g. Ctrl+Alt+Win+K)", live.ToggleHotkey);
            return HotkeyState = HotkeyRegistration.Invalid;
        }
        if (window.RegisterHotkey(hk, onHotkey)) return HotkeyState = HotkeyRegistration.Registered;
        logger.LogWarning("Hotkey {Hotkey} is taken by another app; switch from the tray icon instead", live.ToggleHotkey);
        return HotkeyState = HotkeyRegistration.Taken;
    }

    public void PauseHotkey(bool paused)
    {
        if (paused == _paused) return;
        _paused = paused;
        if (paused) { window.UnregisterHotkey(); HotkeyState = HotkeyRegistration.Paused; }
        else ApplyHotkey();
    }

    public string? Save(Action<AgentOptions> change)
    {
        var before = Current;
        AgentOptions? saved;
        IReadOnlyList<string> problems;
        try { (saved, problems) = AgentSettingsFile.Update(path, change); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Settings not saved: {Error}", ex.Message);
            return $"Couldn't save {Path.GetFileName(path)}: {ex.Message}";
        }
        if (saved is null) return string.Join(" ", problems.Select(Plain));

        AgentSettingsFile.CopyTo(saved, live);
        logger.LogInformation("Settings saved: {Changes}", string.Join(", ", Changes(before, saved)));
        if (before.ToggleHotkey != saved.ToggleHotkey && !_paused) ApplyHotkey();
        if (!before.Devices.Select(Key).SequenceEqual(saved.Devices.Select(Key))) core.OnDevicesChanged();
        if (before.DisplayName != saved.DisplayName && core.Started)
            _ = Task.Run(async () =>
            {
                try { await core.ReportNowAsync(ReportReason.Heartbeat, CancellationToken.None); }
                catch (Exception ex) { logger.LogWarning("Report after rename failed: {Error}", ex.Message); }
            });
        changed();
        if (before.DashboardUrl != saved.DashboardUrl || before.Token != saved.Token) Restart(); // the connection is built at start
        return null;
    }

    private static string Key(DeviceMatcher d) => $"{d.Role}|{d.Vid}|{d.Pid}".ToUpperInvariant();

    private static IEnumerable<string> Changes(AgentOptions a, AgentOptions b)
    {
        if (a.DisplayName != b.DisplayName) yield return $"name '{b.DisplayName}'";
        if (a.DashboardUrl != b.DashboardUrl) yield return $"address {b.DashboardUrl}";
        if (a.Token != b.Token) yield return "token";
        if (a.ToggleHotkey != b.ToggleHotkey) yield return $"hotkey {b.ToggleHotkey}";
        if (a.ShowTrayIcon != b.ShowTrayIcon) yield return $"tray icon {(b.ShowTrayIcon ? "shown" : "hidden")}";
        if (!a.Devices.Select(Key).SequenceEqual(b.Devices.Select(Key))) yield return $"devices {string.Join(" ", b.Devices.Select(d => $"{d.Role}:{d.Vid}:{d.Pid}"))}";
        if (a.HeartbeatSeconds != b.HeartbeatSeconds || a.PollSeconds != b.PollSeconds || a.DebounceMilliseconds != b.DebounceMilliseconds)
            yield return $"timing {b.HeartbeatSeconds}/{b.PollSeconds}/{b.DebounceMilliseconds}";
    }

    /// <summary>Validation messages without the config-file prefix ("Agent:Token is missing" → "Token is missing").</summary>
    private static string Plain(string problem) => problem.Replace("Agent:", "", StringComparison.Ordinal);

    public Task<ConnectionCheck> CheckConnectionAsync(string url, string token) => Check(url, token);

    /// <summary>Address and token against the panel (an agent-token endpoint: 200 proves both). Also the setup wizard's check.</summary>
    public static async Task<ConnectionCheck> Check(string url, string token)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new(false, "The address should look like http://192.168.1.132.");
        if (string.IsNullOrWhiteSpace(token)) return new(false, "The token is empty.");
        using var http = new HttpClient { BaseAddress = new Uri(uri.ToString().TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        try
        {
            // An agent-token endpoint (Phase 8.1): 200 proves both the address and the token.
            using var r = await http.GetAsync(KvmRoutes.PackageInfo.TrimStart('/'));
            return r.StatusCode switch
            {
                HttpStatusCode.OK => new(true, "The panel answered and accepted the token."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(false, "The panel answered but didn't accept the token. Copy it again from the admin site's KVM page."),
                HttpStatusCode.NotFound => new(true, "The panel answered (it's too old to check the token)."),
                _ => new(false, $"The panel answered {(int)r.StatusCode} {r.ReasonPhrase}."),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(false, $"Can't reach {uri.Host}: {(ex is TaskCanceledException ? "no answer in 5 s" : ex.Message)}");
        }
    }

    public async Task<string?> RenameAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give this PC a name.";
        if (name.Length > AgentNameDto.MaxLength) return $"Keep it to {AgentNameDto.MaxLength} characters: it's a button label on the panel.";
        using var http = new HttpClient { BaseAddress = new Uri(live.DashboardUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", live.Token);
        try
        {
            using var r = await http.PutAsJsonAsync(KvmRoutes.AgentName.TrimStart('/'), new AgentNameDto(name), ContractsJsonContext.Default.AgentNameDto);
            if (r.StatusCode == HttpStatusCode.NotFound) return "The panel is too old to rename from here: rename it on the admin site's KVM page.";
            if (!r.IsSuccessStatusCode) return $"The panel refused: {(int)r.StatusCode} {r.ReasonPhrase}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return "Can't reach the panel, so the name can't change now. Try again when it's connected.";
        }
        logger.LogInformation("Renamed on the panel: {Name}", name);
        return Save(o => o.DisplayName = name);
    }

    public Task<IReadOnlyDictionary<string, UsbDevice>> UsbDevicesAsync() =>
        Task.Run<IReadOnlyDictionary<string, UsbDevice>>(WmiPresenceDetector.Snapshot);

    public Task<bool?> StartsAtSignInAsync() => Task.Run(() => Installer.StartsAtSignIn);

    public Task<string?> SetStartsAtSignInAsync(bool on) => Task.Run(() =>
    {
        try
        {
            Installer.SetStartsAtSignIn(on);
            logger.LogInformation("Start at sign-in: {On}", on);
            return (string?)null;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Start at sign-in not changed: {Error}", ex.Message);
            return $"Windows didn't allow it: {ex.Message}";
        }
    });

    public string ImportPackage(string file)
    {
        PackageSettings p;
        try { p = PackageSettings.Read(file); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return ex.Message; }
        if (!p.MachineId.Equals(live.MachineId, StringComparison.OrdinalIgnoreCase))
            return $"That package is for \"{(p.DisplayName.Length > 0 ? p.DisplayName : p.MachineId)}\", and this PC is \"{live.MachineId}\". Download this PC's package.";
        var restarts = p.DashboardUrl != live.DashboardUrl || p.Token != live.Token;
        return Save(o =>
        {
            o.DashboardUrl = p.DashboardUrl;
            o.Token = p.Token;
            if (p.DisplayName.Length > 0) o.DisplayName = p.DisplayName;
        }) ?? (restarts ? "Imported. The agent restarts to connect with it." : "Imported; nothing changed.");
    }

    /// <summary>Starts a new agent that waits for this one to exit, then exits.</summary>
    public void Restart()
    {
        logger.LogInformation("Restarting");
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "run", "--after", Environment.ProcessId.ToString(), "--config", path },
            UseShellExecute = false,
        })?.Dispose();
        shutdown();
    }

    public IReadOnlyList<string> Uninstall(bool removeData)
    {
        logger.LogInformation("Uninstalling from the window (remove data: {Remove})", removeData);
        var steps = Installer.Uninstall(removeData, fromRunningAgent: true);
        shutdown();
        return steps;
    }
}
