using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Updates;

public enum UpdateState { Idle, Checking, Available, Downloading, Installing, Failed }

/// <summary>What the update service knows, for the window, the tray and notifications.</summary>
public sealed record UpdateStatus(UpdateState State, string? Version, string? Message, DateTimeOffset? CheckedAt)
{
    public bool Available => State is UpdateState.Available or UpdateState.Failed && Version is not null;
}

/// <summary>
/// Self-update from the Pi (agent design § Self-update, Phase 8.9). The Pi carries the agent package deploy.ps1 built;
/// <see cref="CheckAsync"/> asks it which version that is (agent token), and an update is offered when it's a
/// different build from this one. <see cref="InstallAsync"/> downloads this PC's package, checks KvmAgent.exe's
/// SHA-256 against what the Pi said, and starts the new exe's installer, which waits for this agent to exit, installs
/// over it keeping the settings, and starts the new one. Only the installed copy updates itself.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(3);

    private readonly AgentOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Func<HttpMessageHandler?> _handler;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITimer? _timer;
    private AgentPackageInfo? _info;

    public UpdateService(AgentOptions options, ILogger? logger = null, TimeProvider? time = null, Func<HttpMessageHandler?>? handler = null,
        string? currentVersion = null, bool? installedCopy = null)
    {
        _options = options;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _handler = handler ?? (() => null);
        CurrentVersion = currentVersion ?? AgentCore.Version;
        CanUpdate = installedCopy ?? Installer.IsInstalledCopy;
    }

    public string CurrentVersion { get; }

    /// <summary>False for a development build run from elsewhere: it must never install itself over the real agent.</summary>
    public bool CanUpdate { get; }

    public UpdateStatus Status { get; private set; } = new(UpdateState.Idle, null, null, null);

    public event EventHandler<UpdateStatus>? Changed;

    /// <summary>Checks 30 s after start, then every <see cref="Interval"/>; also call <see cref="CheckAsync"/> on reconnect.</summary>
    public void Start() => _timer = _time.CreateTimer(_ => _ = CheckAsync(), null, TimeSpan.FromSeconds(30), Interval);

    /// <summary>
    /// Is the Pi's package a newer build than this one? A different version string is a different build; versions
    /// carry a commit, not an order, so the build times decide: an older package on the Pi is never offered, nor one
    /// without a build time (built before self-update existed, so certainly older; found on Home, 2026-11-26).
    /// </summary>
    public static bool IsUpdate(string current, DateTimeOffset? currentBuilt, AgentPackageInfo? pi) =>
        pi is { BuiltAt: { } piBuilt } && AgentVersion.IsOutdated(current, pi.Version) && (currentBuilt is not { } built || piBuilt > built);

    public DateTimeOffset? CurrentBuildTime { get; init; } = AgentCore.BuildTime;

    private HttpClient Client(TimeSpan timeout)
    {
        var handler = _handler();
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.BaseAddress = new Uri(_options.DashboardUrl.TrimEnd('/') + "/");
        http.Timeout = timeout;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskDashboard-KvmAgent/{CurrentVersion}");
        return http;
    }

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct)) return Status; // a check or install is running
        try
        {
            if (Status.State is UpdateState.Downloading or UpdateState.Installing) return Status;
            Set(Status with { State = UpdateState.Checking });
            using var http = Client(TimeSpan.FromSeconds(10));
            using var r = await http.GetAsync(KvmRoutes.PackageInfo.TrimStart('/'), ct);
            var now = _time.GetUtcNow();
            if (r.StatusCode == HttpStatusCode.NotFound) return Set(new(UpdateState.Idle, null, "The panel has no agent package.", now));
            r.EnsureSuccessStatusCode();
            _info = await r.Content.ReadFromJsonAsync(ContractsJsonContext.Default.AgentPackageInfo, ct);
            if (!IsUpdate(CurrentVersion, CurrentBuildTime, _info))
                return Set(new(UpdateState.Idle, null, AgentVersion.IsOutdated(CurrentVersion, _info?.Version) ? $"Up to date (the panel has an older build, {AgentVersion.Short(_info!.Version)})." : "Up to date.", now));
            var version = AgentVersion.Short(_info!.Version);
            if (Status.Version != version) _logger.LogInformation("Update available: {Version} (running {Current})", version, CurrentVersion);
            return Set(new(UpdateState.Available, version, CanUpdate ? null : "This copy isn't the installed agent, so it won't update itself.", now));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Not worth a notification: the next check (or reconnect) tries again.
            return Set(Status with { State = Status.Version is null ? UpdateState.Idle : UpdateState.Available, Message = $"Couldn't ask the panel: {ex.Message}", CheckedAt = _time.GetUtcNow() });
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Downloads, verifies and starts the installer. True when the installer is running and this agent should now exit
    /// (the caller shuts down); false with <see cref="Status"/> saying why when it didn't happen (the agent carries on).
    /// </summary>
    public async Task<bool> InstallAsync(CancellationToken ct = default)
    {
        if (!CanUpdate) { Set(Status with { State = UpdateState.Failed, Message = "This copy isn't the installed agent, so it won't update itself." }); return false; }
        await _gate.WaitAsync(ct);
        var folder = Path.Combine(Path.GetTempPath(), $"DeskDashboard-update-{Guid.NewGuid():N}");
        try
        {
            if (_info is null || Status.Version is null) { Set(Status with { State = UpdateState.Failed, Message = "No update to install; check again." }); return false; }
            var info = _info;
            Set(Status with { State = UpdateState.Downloading, Message = null });
            Directory.CreateDirectory(folder);
            var zip = Path.Combine(folder, "package.zip");
            using (var http = Client(TimeSpan.FromMinutes(3)))
            using (var r = await http.GetAsync(KvmRoutes.Package.TrimStart('/'), HttpCompletionOption.ResponseHeadersRead, ct))
            {
                r.EnsureSuccessStatusCode();
                await using var file = File.Create(zip);
                await r.Content.CopyToAsync(file, ct);
            }
            var exe = Extract(zip, folder);
            await using (var stream = File.OpenRead(exe))
            {
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
                if (!string.Equals(hash, info.ExeSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download doesn't match what the panel announced (SHA-256 differs); nothing was installed.");
            }
            Set(Status with { State = UpdateState.Installing });
            _logger.LogInformation("Installing update {Version} from {Folder}", Status.Version, folder);
            Process.Start(new ProcessStartInfo(exe)
            {
                ArgumentList = { "install", "--keep-config", "--after", Environment.ProcessId.ToString(), "--updated", Status.Version! },
                UseShellExecute = false,
                WorkingDirectory = folder,
            })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning("Update failed: {Error}", ex.Message);
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Set(Status with { State = UpdateState.Failed, Message = $"The update didn't install: {ex.Message}" });
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The package's programs (not its appsettings.json: an update keeps this PC's settings).</summary>
    internal static string Extract(string zip, string folder)
    {
        using var archive = ZipFile.OpenRead(zip);
        foreach (var e in archive.Entries)
        {
            if (e.Name.Length == 0 || e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            e.ExtractToFile(Path.Combine(folder, e.Name), overwrite: true); // flat: no paths from the zip are used
        }
        var exe = Path.Combine(folder, "KvmAgent.exe");
        return File.Exists(exe) ? exe : throw new InvalidDataException("The package has no KvmAgent.exe.");
    }

    private UpdateStatus Set(UpdateStatus s)
    {
        Status = s;
        Changed?.Invoke(this, s);
        return s;
    }

    /// <summary>Leftover download folders from earlier updates (the new agent removes them).</summary>
    public static void CleanUp()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), "DeskDashboard-update-*"))
            {
                try { if (Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddMinutes(-5)) Directory.Delete(dir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _gate.Dispose();
    }
}

/// <summary>
/// The installer's note to the next agent (update-result.txt in the config folder): "Updated to x" once, or why the
/// update failed. Read and deleted at start.
/// </summary>
public static class UpdateResult
{
    public static string Path => System.IO.Path.Combine(Installer.ConfigDir, "update-result.txt");

    public static void Write(bool ok, string text, string? path = null)
    {
        try { File.WriteAllText(path ?? Path, $"{(ok ? "ok" : "failed")}\n{text}\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>(ok, text) from the last update, or null; the note is removed so it's said once.</summary>
    public static (bool Ok, string Text)? Take(string? path = null)
    {
        var p = path ?? Path;
        try
        {
            if (!File.Exists(p)) return null;
            var lines = File.ReadAllLines(p);
            File.Delete(p);
            return lines.Length >= 2 ? (lines[0] == "ok", lines[1]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
