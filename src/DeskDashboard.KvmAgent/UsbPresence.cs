using System.Management;
using System.Text.RegularExpressions;

namespace DeskDashboard.KvmAgent;

public sealed record UsbDevice(string DeviceId, string Vid, string Pid, string Name)
{
    public string VidPid => $"{Vid}:{Pid}";
}

/// <summary>Whether the KVM's keyboard and mouse are on this PC, and which matched devices say so.</summary>
public sealed record Presence(bool KeyboardPresent, bool MousePresent, IReadOnlyList<string> Matched)
{
    public bool Any => KeyboardPresent || MousePresent;

    public static Presence From(IEnumerable<UsbDevice> devices, IReadOnlyList<DeviceMatcher> matchers)
    {
        bool keyboard = false, mouse = false;
        var matched = new List<string>();
        foreach (var d in devices)
        {
            var m = matchers.FirstOrDefault(x => x.Matches(d.Vid, d.Pid));
            if (m is null) continue;
            keyboard |= m.CountsAsKeyboard;
            mouse |= m.CountsAsMouse;
            matched.Add($"{m.Role} {d.VidPid}");
        }
        return new Presence(keyboard, mouse, matched.Distinct().ToList());
    }
}

public interface IPresenceDetector
{
    Task<Presence> DetectAsync(CancellationToken ct);
}

/// <summary>
/// Present USB devices from WMI <c>Win32_PnPEntity</c> (only present devices are returned). Phase 0.8: about 0.1–0.3 s
/// per snapshot, fast enough for a 5 s poll.
/// </summary>
public sealed partial class WmiPresenceDetector(Func<IReadOnlyList<DeviceMatcher>> matchers) : IPresenceDetector
{
    public Task<Presence> DetectAsync(CancellationToken ct) =>
        Task.Run(() => Presence.From(Snapshot().Values, matchers()), ct);

    /// <summary>Present USB devices, keyed by DeviceID.</summary>
    public static Dictionary<string, UsbDevice> Snapshot()
    {
        var result = new Dictionary<string, UsbDevice>(StringComparer.OrdinalIgnoreCase);
        using var searcher = new ManagementObjectSearcher(@"SELECT DeviceID, Name FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\VID_%'");
        foreach (var o in searcher.Get().Cast<ManagementObject>())
        {
            using (o)
            {
                var id = (string)o["DeviceID"];
                var m = VidPidRegex().Match(id);
                if (!m.Success) continue;
                result[id] = new UsbDevice(id, m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant(), (o["Name"] as string) ?? "");
            }
        }
        return result;
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();
}
