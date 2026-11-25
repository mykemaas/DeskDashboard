using System.Diagnostics;

namespace DeskDashboard.Core.Diagnostics;

/// <summary>Facts about this run that the admin Status page shows (implemented by the App's AppInfo).</summary>
public interface IAppRuntimeInfo
{
    string Version { get; }
    DateTimeOffset StartedAt { get; }
    string DisplayMode { get; }
    double? FirstFrameMs { get; }
}

/// <summary>A PNG of what the panel shows right now (the admin Status page's live screenshot).</summary>
public interface IScreenshotService
{
    /// <summary>The panel as PNG bytes, or null if there's no UI yet.</summary>
    Task<byte[]?> CaptureAsync(CancellationToken ct = default);
}

/// <summary>Reboot and power off (plan/10-web-admin.md § System-level settings).</summary>
public interface ISystemPower
{
    bool IsSupported { get; }

    /// <summary>Returns an error message, or null once the request was accepted.</summary>
    Task<string?> RebootAsync(CancellationToken ct = default);

    Task<string?> PowerOffAsync(CancellationToken ct = default);
}

/// <summary>
/// <c>systemctl reboot</c>/<c>poweroff</c> as the unprivileged service user: logind asks polkit, and
/// deploy/pi/50-deskdashboard.rules allows <c>org.freedesktop.login1.reboot</c>/<c>power-off</c> for it.
/// </summary>
public sealed class SystemctlPower : ISystemPower
{
    public bool IsSupported => OperatingSystem.IsLinux();

    public Task<string?> RebootAsync(CancellationToken ct = default) => RunAsync("reboot", ct);

    public Task<string?> PowerOffAsync(CancellationToken ct = default) => RunAsync("poweroff", ct);

    private async Task<string?> RunAsync(string verb, CancellationToken ct)
    {
        if (!IsSupported) return "Only available on the Pi.";
        var psi = new ProcessStartInfo("systemctl") { RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(verb);
        try
        {
            using var p = Process.Start(psi)!;
            var stderr = await p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0 ? null : $"systemctl {verb} failed: {stderr.Trim()}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Couldn't run systemctl: {ex.Message}";
        }
    }
}
