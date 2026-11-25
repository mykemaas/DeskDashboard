using System.Diagnostics;

namespace DeskDashboard.Core.Time;

/// <summary>The Pi's system time zone (plan/10-web-admin.md § System-level settings).</summary>
public interface ITimeZoneService
{
    /// <summary>The current zone as an IANA id, for example "America/New_York".</summary>
    string CurrentZoneId { get; }

    /// <summary>IANA zone ids to choose from, sorted.</summary>
    IReadOnlyList<string> Zones { get; }

    /// <summary>False on the dev PC: Windows' zone is never changed from here.</summary>
    bool CanSet { get; }

    /// <summary>Raised after the zone changed, so clocks redraw at once.</summary>
    event EventHandler? Changed;

    /// <summary>Sets the zone. Returns an error message, or null on success.</summary>
    Task<string?> SetAsync(string zoneId, CancellationToken ct = default);
}

/// <summary>
/// Linux: <c>timedatectl set-timezone</c>, allowed for the service user by the polkit rule in
/// deploy/pi/50-deskdashboard.rules. After a change, .NET's cached local zone is cleared so clocks show the new time.
/// </summary>
public sealed class TimeZoneService : ITimeZoneService
{
    private readonly Lazy<IReadOnlyList<string>> _zones = new(LoadZones);

    public event EventHandler? Changed;

    public bool CanSet => OperatingSystem.IsLinux();

    public string CurrentZoneId => ToIana(TimeZoneInfo.Local.Id);

    public IReadOnlyList<string> Zones => _zones.Value;

    public async Task<string?> SetAsync(string zoneId, CancellationToken ct = default)
    {
        if (!CanSet) return "The time zone can only be changed on the Pi.";
        if (!Zones.Contains(zoneId, StringComparer.Ordinal)) return $"Unknown time zone '{zoneId}'.";
        if (zoneId == CurrentZoneId) return null;

        var psi = new ProcessStartInfo("timedatectl") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("set-timezone");
        psi.ArgumentList.Add(zoneId);
        try
        {
            using var p = Process.Start(psi)!;
            var stderr = await p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            if (p.ExitCode != 0)
                return $"timedatectl failed: {stderr.Trim()}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Couldn't run timedatectl: {ex.Message}";
        }

        TimeZoneInfo.ClearCachedData();
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    private static IReadOnlyList<string> LoadZones() =>
        TimeZoneInfo.GetSystemTimeZones()
            .Select(z => ToIana(z.Id))
            .Where(id => id.Contains('/') && !id.StartsWith("Etc/", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Windows ids become IANA ids; IANA ids pass through.</summary>
    internal static string ToIana(string id) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
}
