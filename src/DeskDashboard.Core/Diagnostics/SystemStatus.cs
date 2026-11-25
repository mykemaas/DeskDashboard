using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using DeskDashboard.Core.Time;

namespace DeskDashboard.Core.Diagnostics;

/// <summary>A moment's view of the Pi and the app, for the info sheet and the admin Status page.</summary>
public sealed record SystemSnapshot(
    string HostName,
    string? IPv4,
    string Version,
    TimeSpan AppUptime,
    TimeSpan? SystemUptime,
    double? CpuTemperature,
    ThrottleState? Throttle,
    int? WifiSignalDbm,
    bool TimeSynced)
{
    /// <summary>"http://192.168.1.132/" (the QR code), or the .local name if there's no IPv4 address.</summary>
    public string AdminUrl => IPv4 is { } ip ? $"http://{ip}/" : $"http://{HostName}.local/";
}

/// <summary><c>vcgencmd get_throttled</c>, decoded. "Now" bits are live; "occurred" bits are sticky since boot.</summary>
public sealed record ThrottleState(int Raw)
{
    public bool UnderVoltageNow => (Raw & 0x1) != 0;
    public bool ThrottledNow => (Raw & 0x6) != 0 || (Raw & 0x8) != 0;
    public bool UnderVoltageOccurred => (Raw & 0x10000) != 0;
    public bool ThrottlingOccurred => (Raw & 0xE0000) != 0;

    public string Summary =>
        UnderVoltageNow ? "under-voltage now" :
        ThrottledNow ? "throttled now" :
        UnderVoltageOccurred ? "under-voltage since boot" :
        ThrottlingOccurred ? "throttled since boot" :
        "not throttled";

    public static ThrottleState? Parse(string? output)
    {
        // "throttled=0xe0008"
        var hex = output?.Split('=').LastOrDefault()?.Trim();
        if (hex is null || !hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return null;
        return int.TryParse(hex[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw) ? new ThrottleState(raw) : null;
    }
}

public interface ISystemStatus
{
    SystemSnapshot Read();
}

/// <summary>
/// Reads the Pi's state from sysfs/procfs and <c>vcgencmd</c>. Anything unavailable (for example on Windows, or
/// without permission) comes back null rather than throwing.
/// </summary>
public sealed class SystemStatus(ITimeSyncStatus sync) : ISystemStatus
{
    public SystemSnapshot Read() => new(
        Environment.MachineName.ToLowerInvariant(),
        PrimaryIPv4(),
        AppVersion(),
        AppUptime(),
        SystemUptime(),
        CpuTemperature(),
        OperatingSystem.IsLinux() ? ThrottleState.Parse(Run("vcgencmd", "get_throttled")) : null,
        WifiSignal(),
        sync.IsSynchronized);

    public static string AppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(SystemStatus).Assembly;
        return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
               ?? asm.GetName().Version?.ToString(3) ?? "?";
    }

    private static TimeSpan AppUptime()
    {
        using var self = Process.GetCurrentProcess();
        return DateTime.Now - self.StartTime;
    }

    /// <summary>The IPv4 address of the interface with a default gateway (wlan0 or eth0 on the Pi).</summary>
    internal static string? PrimaryIPv4()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(p => p.UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                ?.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static TimeSpan? SystemUptime()
    {
        var text = ReadFile("/proc/uptime");
        return text is not null && double.TryParse(text.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
            ? TimeSpan.FromSeconds(s)
            : null;
    }

    private static double? CpuTemperature()
    {
        var text = ReadFile("/sys/class/thermal/thermal_zone0/temp");
        return int.TryParse(text?.Trim(), CultureInfo.InvariantCulture, out var milli) ? milli / 1000.0 : null;
    }

    /// <summary>Signal level from /proc/net/wireless, e.g. "wlan0: 0000   52.  -58.  -256 …" → −58 dBm.</summary>
    public static int? WifiSignal(string? procNetWireless = null)
    {
        var text = procNetWireless ?? ReadFile("/proc/net/wireless");
        var line = text?.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("wlan", StringComparison.Ordinal));
        var parts = line?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 4 } && double.TryParse(parts[3].TrimEnd('.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dbm)
            ? (int)dbm
            : null;
    }

    private static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            return p.WaitForExit(2000) && p.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
