using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Network;

public enum WifiLinkState
{
    /// <summary>Not on the Pi (Windows dev), or NetworkManager couldn't be asked.</summary>
    Unknown,
    Connected,
    Connecting,
    Disconnected,
    /// <summary>No Wi-Fi device, the radio is off, or NetworkManager doesn't manage it.</summary>
    Unavailable,
}

/// <summary>The Wi-Fi link right now. <see cref="WiredConnected"/>: an Ethernet link is up, so Wi-Fi being down doesn't matter.</summary>
public sealed record WifiStatus(WifiLinkState State, string? Ssid, int? SignalPercent, bool WiredConnected)
{
    public static readonly WifiStatus Unknown = new(WifiLinkState.Unknown, null, null, false);

    public bool IsConnected => State == WifiLinkState.Connected;
}

/// <summary>One network in a scan (access points with the same name are merged; the strongest wins).</summary>
public sealed record WifiNetwork(string Ssid, int SignalPercent, string Security, bool InUse, bool Saved)
{
    /// <summary>nmcli prints "" or "--" for an open network.</summary>
    public bool IsSecured => Security.Length > 0 && Security != "--";

    /// <summary>WEP keys are 5 or 13 characters; everything else here is WPA (8–63).</summary>
    public bool IsWep => Security.Contains("WEP", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The outcome of a connect. <see cref="NeedsPassword"/>: ask for the password and try again.</summary>
public sealed record WifiConnectResult(bool Ok, string? Error = null, bool NeedsPassword = false)
{
    public static readonly WifiConnectResult Success = new(true);
}

/// <summary>A scan or status read that failed, with a message fit for the panel.</summary>
public sealed class WifiException(string message) : Exception(message);

/// <summary>
/// The Pi's Wi-Fi, for the panel's Wi-Fi sheet (plan/phases/phase-10-wifi-recovery.md). The service user is allowed
/// to scan and change connections by deploy/pi/50-deskdashboard.rules.
/// </summary>
public interface IWifiControl
{
    bool IsSupported { get; }

    Task<WifiStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Scans (turning the radio on if it's off) and lists the networks in range, best first.</summary>
    /// <exception cref="WifiException">The scan failed.</exception>
    Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default);

    /// <summary>
    /// Joins <paramref name="ssid"/>. With a saved profile and no password, it reuses the saved one; with a password,
    /// it updates the saved profile or creates one. Never throws for a failed connect: see <see cref="WifiConnectResult"/>.
    /// </summary>
    Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default);
}

public sealed record CommandResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Runs a program and collects its output (a seam for tests).</summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);
}

public sealed class ProcessRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Untranslated messages and states, so the parsing and error mapping below hold on any locale.
        psi.Environment["LC_ALL"] = "C";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = p.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                if (ct.IsCancellationRequested) throw;
                return new CommandResult(-1, "", "timed out");
            }
            return new CommandResult(p.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new CommandResult(-1, "", ex.Message);
        }
    }
}

/// <summary>
/// <see cref="IWifiControl"/> through <c>nmcli</c> (NetworkManager, Raspberry Pi OS). Passwords go on nmcli's command
/// line, so they're briefly visible to <c>ps</c> on the Pi; they're never logged.
/// </summary>
public sealed class NmcliWifiControl(ICommandRunner? runner = null, ILogger<NmcliWifiControl>? logger = null) : IWifiControl
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(30);
    /// <summary>nmcli waits this long for the connection to come up (<c>-w</c>); the process gets a little more.</summary>
    internal const int ConnectWaitSeconds = 25;

    private readonly ICommandRunner _run = runner ?? new ProcessRunner();
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>On the Pi (Linux), or whenever a runner is supplied (tests).</summary>
    public bool IsSupported => runner is not null || OperatingSystem.IsLinux();

    public async Task<WifiStatus> GetStatusAsync(CancellationToken ct = default)
    {
        if (!IsSupported) return WifiStatus.Unknown;
        var dev = await Nmcli(["-t", "-f", "DEVICE,TYPE,STATE", "device", "status"], Quick, ct).ConfigureAwait(false);
        if (!dev.Ok) return WifiStatus.Unknown;
        var devices = NmcliParser.ParseDevices(dev.StdOut);
        var wired = devices.Any(d => d.Type == "ethernet" && NmcliParser.MapState(d.State) == WifiLinkState.Connected);
        var wifi = devices.FirstOrDefault(d => d.Type == "wifi");
        if (wifi is null) return new WifiStatus(WifiLinkState.Unavailable, null, null, wired);
        var state = NmcliParser.MapState(wifi.State);
        if (state != WifiLinkState.Connected) return new WifiStatus(state, null, null, wired);

        var list = await Nmcli(["-t", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "device", "wifi", "list", "--rescan", "no"], Quick, ct)
            .ConfigureAwait(false);
        var current = list.Ok ? NmcliParser.ParseNetworks(list.StdOut, new HashSet<string>()).FirstOrDefault(n => n.InUse) : null;
        return new WifiStatus(state, current?.Ssid, current?.SignalPercent, wired);
    }

    public async Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default)
    {
        if (!IsSupported) throw new WifiException("Wi-Fi can only be changed on the Pi.");

        var radio = await Nmcli(["radio", "wifi"], Quick, ct).ConfigureAwait(false);
        if (radio.Ok && radio.StdOut.Trim() == "disabled")
        {
            _logger.LogInformation("Wi-Fi radio was off; turning it on");
            var on = await Nmcli(["radio", "wifi", "on"], Quick, ct).ConfigureAwait(false);
            if (!on.Ok) throw new WifiException(NmcliParser.Friendly(on.StdErr));
            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); // the device needs a moment before it can scan
        }

        var list = await Nmcli(["-t", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "device", "wifi", "list", "--rescan", "yes"], ScanTimeout, ct)
            .ConfigureAwait(false);
        if (!list.Ok)
        {
            // A refused rescan still leaves NetworkManager's last results, which beat nothing.
            _logger.LogWarning("Wi-Fi rescan failed ({Error}); using the last scan", list.StdErr.Trim());
            list = await Nmcli(["-t", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "device", "wifi", "list", "--rescan", "no"], Quick, ct)
                .ConfigureAwait(false);
            if (!list.Ok) throw new WifiException(NmcliParser.Friendly(list.StdErr));
        }
        var saved = await SavedProfilesAsync(ct).ConfigureAwait(false);
        return NmcliParser.ParseNetworks(list.StdOut, saved.Keys.ToHashSet());
    }

    public async Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default)
    {
        if (!IsSupported) return new WifiConnectResult(false, "Wi-Fi can only be changed on the Pi.");
        var saved = await SavedProfilesAsync(ct).ConfigureAwait(false);
        var timeout = TimeSpan.FromSeconds(ConnectWaitSeconds + 10);
        CommandResult result;

        if (saved.TryGetValue(ssid, out var uuid))
        {
            if (password is not null)
            {
                var modify = await Nmcli(["connection", "modify", uuid, "wifi-sec.psk", password], Quick, ct).ConfigureAwait(false);
                if (!modify.Ok) return Fail(ssid, modify, password);
            }
            _logger.LogInformation("Wi-Fi: bringing up the saved profile for {Ssid}{With}", ssid, password is null ? "" : " with a new password");
            result = await Nmcli(["-w", ConnectWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "connection", "up", uuid],
                timeout, ct).ConfigureAwait(false);
        }
        else
        {
            List<string> args = ["-w", ConnectWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "device", "wifi", "connect", ssid];
            if (password is not null) args.AddRange(["password", password]);
            _logger.LogInformation("Wi-Fi: joining {Ssid} (new profile)", ssid);
            result = await Nmcli(args, timeout, ct).ConfigureAwait(false);
        }

        if (result.Ok)
        {
            _logger.LogInformation("Wi-Fi: connected to {Ssid}", ssid);
            return WifiConnectResult.Success;
        }
        return Fail(ssid, result, password);
    }

    private WifiConnectResult Fail(string ssid, CommandResult r, string? password)
    {
        var err = r.StdErr.Trim();
        _logger.LogWarning("Wi-Fi: connecting to {Ssid} failed: {Error}", ssid, err.Length > 300 ? err[..300] : err);
        var needsPassword = password is null && NmcliParser.IsSecretsError(err);
        return new WifiConnectResult(false, needsPassword ? null : NmcliParser.Friendly(err), needsPassword);
    }

    /// <summary>Saved Wi-Fi profiles, SSID → UUID (the profile name is often not the SSID: "preconfigured", "netplan-wlan0-…").</summary>
    private async Task<Dictionary<string, string>> SavedProfilesAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = await Nmcli(["-t", "-f", "UUID,TYPE", "connection", "show"], Quick, ct).ConfigureAwait(false);
        if (!list.Ok) return result;
        foreach (var line in Lines(list.StdOut))
        {
            var f = NmcliParser.SplitTerse(line);
            if (f.Count < 2 || f[1] != "802-11-wireless") continue;
            var ssid = await Nmcli(["-t", "-g", "802-11-wireless.ssid", "connection", "show", f[0]], Quick, ct).ConfigureAwait(false);
            var name = ssid.Ok ? NmcliParser.SplitTerse(ssid.StdOut.TrimEnd('\r', '\n')).FirstOrDefault() : null;
            if (!string.IsNullOrEmpty(name)) result.TryAdd(name, f[0]);
        }
        return result;
    }

    private Task<CommandResult> Nmcli(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
        _run.RunAsync("nmcli", args, timeout, ct);

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);
}

/// <summary>Parsing nmcli's terse (<c>-t</c>) output, and turning its errors into something to show on the panel.</summary>
public static class NmcliParser
{
    public sealed record Device(string Name, string Type, string State);

    /// <summary>Splits a terse line on ':'; nmcli escapes ':' and '\' inside values with '\'.</summary>
    public static List<string> SplitTerse(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length) sb.Append(line[++i]);
            else if (c == ':') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }

    /// <summary><c>nmcli -t -f DEVICE,TYPE,STATE device status</c>.</summary>
    public static List<Device> ParseDevices(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => SplitTerse(l.TrimEnd('\r')))
            .Where(f => f.Count >= 3)
            .Select(f => new Device(f[0], f[1], f[2]))
            .ToList();

    /// <summary>"connected", "connected (site only)", "connecting (getting IP configuration)", "disconnected", "unavailable", "unmanaged"…</summary>
    public static WifiLinkState MapState(string state) =>
        state.StartsWith("connected", StringComparison.Ordinal) ? WifiLinkState.Connected :
        state.StartsWith("connecting", StringComparison.Ordinal) || state.StartsWith("deactivating", StringComparison.Ordinal) ? WifiLinkState.Connecting :
        state.StartsWith("disconnected", StringComparison.Ordinal) ? WifiLinkState.Disconnected :
        WifiLinkState.Unavailable;

    /// <summary>
    /// <c>nmcli -t -f IN-USE,SSID,SIGNAL,SECURITY device wifi list</c>: one line per access point. Hidden networks are
    /// dropped and same-name access points merged. Order: connected, then saved, then by signal.
    /// </summary>
    public static List<WifiNetwork> ParseNetworks(string output, ISet<string> saved)
    {
        var best = new Dictionary<string, WifiNetwork>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = SplitTerse(raw.TrimEnd('\r'));
            if (f.Count < 4 || f[1].Length == 0) continue;
            var inUse = f[0].Trim() == "*";
            _ = int.TryParse(f[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var signal);
            var n = new WifiNetwork(f[1], signal, f[3].Trim(), inUse, saved.Contains(f[1]));
            if (best.TryGetValue(n.Ssid, out var seen))
                n = (n.SignalPercent > seen.SignalPercent ? n : seen) with { InUse = n.InUse || seen.InUse };
            best[n.Ssid] = n;
        }
        return best.Values
            .OrderByDescending(n => n.InUse)
            .ThenByDescending(n => n.Saved)
            .ThenByDescending(n => n.SignalPercent)
            .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>NetworkManager wanted a password it didn't have (no saved one, or the saved one was refused).</summary>
    public static bool IsSecretsError(string stderr) =>
        stderr.Contains("Secrets were required", StringComparison.OrdinalIgnoreCase) ||
        stderr.Contains("no secrets", StringComparison.OrdinalIgnoreCase) ||
        stderr.Contains("802-11-wireless-security.psk", StringComparison.OrdinalIgnoreCase) ||
        stderr.Contains("password", StringComparison.OrdinalIgnoreCase);

    /// <summary>One line for the panel from nmcli's stderr.</summary>
    public static string Friendly(string stderr)
    {
        var s = stderr.Trim();
        if (s.Length == 0) return "Couldn't connect.";
        if (s.Contains("psk: property is invalid", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("key-mgmt", StringComparison.OrdinalIgnoreCase) && s.Contains("invalid", StringComparison.OrdinalIgnoreCase))
            return "That password isn't valid for this network (Wi-Fi passwords are 8–63 characters).";
        if (IsSecretsError(s))
            return "Wrong password, or the network refused it.";
        if (s.Contains("No network with SSID", StringComparison.OrdinalIgnoreCase))
            return "That network is out of range now. Rescan and try again.";
        if (s.Contains("not authorized", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Insufficient privileges", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("not allowed", StringComparison.OrdinalIgnoreCase))
            return "The dashboard isn't allowed to change Wi-Fi. Re-run setup.sh on the Pi to install its permission.";
        if (s.Contains("timed out", StringComparison.OrdinalIgnoreCase) || s.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            return "The network didn't answer in time. Try again, or move closer to the router.";
        if (s.Contains("NetworkManager is not running", StringComparison.OrdinalIgnoreCase))
            return "NetworkManager isn't running on the Pi.";
        var line = s.Split('\n')[0].Trim();
        if (line.StartsWith("Error: ", StringComparison.Ordinal)) line = line[7..];
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
