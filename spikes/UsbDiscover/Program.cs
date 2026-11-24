using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UsbDiscover;

public sealed record UsbDevice(string DeviceId, string Vid, string Pid, string Name)
{
    public string VidPid => $"{Vid}:{Pid}";
}

public static partial class Program
{
    public static int Main(string[] args)
    {
        var command = args.FirstOrDefault()?.ToLowerInvariant();
        string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        switch (command)
        {
            case "list":
                foreach (var d in Snapshot().Values.OrderBy(d => d.VidPid))
                    Console.WriteLine($"{d.VidPid}  {d.Name,-45} {d.DeviceId}");
                return 0;
            case "discover":
                return Discover(Opt("--pi"), int.Parse(Opt("--rounds") ?? "1"), int.Parse(Opt("--settle") ?? "6"));
            case "watch":
                Watcher.Run();
                return 0;
            default:
                Console.WriteLine("""
                    UsbDiscover list
                    UsbDiscover discover [--rounds N] [--settle seconds] [--pi pi@deskdash.local]
                        Without --pi you press the KVM front button; it detects each switch from the
                        USB changes (no keypress, since the keyboard moves). With --pi it presses the KVM
                        button through the Pi over SSH (gpioset on GPIO17), always an even number of times.
                    UsbDiscover watch      log device arrivals/removals, suspend/resume, display state, lock
                    """);
                return 1;
        }
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    /// <summary>Present USB devices from WMI Win32_PnPEntity, keyed by DeviceID.</summary>
    public static Dictionary<string, UsbDevice> Snapshot()
    {
        var result = new Dictionary<string, UsbDevice>(StringComparer.OrdinalIgnoreCase);
        using var searcher = new ManagementObjectSearcher(
            @"SELECT DeviceID, Name FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\VID_%'");
        foreach (var o in searcher.Get().Cast<ManagementObject>())
        {
            var id = (string)o["DeviceID"];
            var m = VidPidRegex().Match(id);
            if (!m.Success) continue;
            result[id] = new UsbDevice(id, m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant(), (o["Name"] as string) ?? "");
        }
        return result;
    }

    private static int Discover(string? pi, int rounds, int settleSeconds)
    {
        var results = new List<object>();
        HashSet<string>? firstMoved = null;
        var stable = true;

        for (var r = 1; r <= rounds; r++)
        {
            Console.WriteLine($"--- round {r}/{rounds}");
            var here = Snapshot();
            var away = Switch(pi, here, "Press the KVM's front button to switch to the OTHER PC", settleSeconds);
            var back = Switch(pi, away, "Now press the KVM's front button again to come BACK to this PC", settleSeconds);

            var disappeared = here.Keys.Except(away.Keys, StringComparer.OrdinalIgnoreCase).Select(k => here[k]).OrderBy(d => d.VidPid).ToList();
            var reappeared = back.Keys.Except(away.Keys, StringComparer.OrdinalIgnoreCase).Select(k => back[k]).OrderBy(d => d.VidPid).ToList();
            var appearedWhileAway = away.Keys.Except(here.Keys, StringComparer.OrdinalIgnoreCase).Select(k => away[k]).ToList();

            Console.WriteLine($"present here: {here.Count}, away: {away.Count}, back: {back.Count}");
            Console.WriteLine("disappeared when switched away:");
            foreach (var d in disappeared) Console.WriteLine($"  {d.VidPid}  {d.Name,-45} {d.DeviceId}");
            Console.WriteLine("reappeared when switched back:");
            foreach (var d in reappeared) Console.WriteLine($"  {d.VidPid}  {d.Name,-45} {d.DeviceId}");
            if (appearedWhileAway.Count > 0)
            {
                Console.WriteLine("appeared ONLY while away (unexpected):");
                foreach (var d in appearedWhileAway) Console.WriteLine($"  {d.VidPid}  {d.Name}");
            }

            var moved = disappeared.Select(d => d.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (firstMoved is null) firstMoved = moved;
            else if (!firstMoved.SetEquals(moved)) { stable = false; Console.WriteLine("!! a different set of devices moved than in round 1"); }
            if (!moved.SetEquals(reappeared.Select(d => d.DeviceId))) { stable = false; Console.WriteLine("!! the devices that came back differ from the ones that left"); }

            results.Add(new { round = r, disappeared, reappeared, appearedWhileAway });
        }

        var file = $"discover-{Environment.MachineName}.json";
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            machine = Environment.MachineName,
            at = DateTimeOffset.Now,
            switchedBy = pi is null ? "manual" : $"pi ({pi})",
            settleSeconds,
            rounds,
            stable,
            results,
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{(stable ? "STABLE" : "NOT STABLE")} across {rounds} round(s). Wrote {file}");
        return stable ? 0 : 2;
    }

    /// <summary>
    /// Switches the KVM once and returns the settled snapshot afterwards. Without --pi there is no keypress
    /// (the keyboard moves with the KVM): it waits until the USB devices change, then until they stop changing.
    /// </summary>
    private static Dictionary<string, UsbDevice> Switch(string? pi, Dictionary<string, UsbDevice> before, string prompt, int settleSeconds)
    {
        if (pi is null)
        {
            Console.WriteLine($"{prompt} (waiting for the USB devices to change; no keypress needed)");
            var deadline = DateTime.UtcNow.AddMinutes(3);
            var current = Snapshot();
            while (current.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(before.Keys))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("no USB change within 3 minutes");
                Thread.Sleep(500);
                current = Snapshot();
            }
            // Settle: the set must stay the same for settleSeconds.
            var stableSince = DateTime.UtcNow;
            while (DateTime.UtcNow - stableSince < TimeSpan.FromSeconds(settleSeconds))
            {
                Thread.Sleep(500);
                var next = Snapshot();
                if (!next.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(current.Keys)) { current = next; stableSince = DateTime.UtcNow; }
            }
            Console.WriteLine($"(USB change detected and settled: {before.Count} -> {current.Count} devices)");
            Console.Beep();
            return current;
        }
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(new ProcessStartInfo("ssh", $"{pi} \"gpioset -t 200ms,0 -c gpiochip0 17=1\"") { UseShellExecute = false })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"ssh/gpioset failed with exit code {p.ExitCode}");
        Console.WriteLine($"(pressed the KVM button via {pi} in {sw.ElapsedMilliseconds} ms; waiting {settleSeconds} s)");
        Thread.Sleep(TimeSpan.FromSeconds(settleSeconds));
        return Snapshot();
    }
}

/// <summary>Hidden window that logs device, power, display-state and session events with timestamps.</summary>
internal sealed class Watcher : Form
{
    private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private const int WM_DEVICECHANGE = 0x0219, WM_POWERBROADCAST = 0x0218;
    private const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_DEVICEINTERFACE = 5;
    private const int PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12, PBT_POWERSETTINGCHANGE = 0x8013;

    private static StreamWriter? _log;
    private static readonly Stopwatch Since = Stopwatch.StartNew();

    public static void Run()
    {
        var file = $"watch-{Environment.MachineName}.log";
        _log = new StreamWriter(file, append: true) { AutoFlush = true };
        Log($"watch started on {Environment.MachineName}; logging to {file}. Ctrl+C to stop.");
        SystemEvents.PowerModeChanged += (_, e) => Log($"PowerModeChanged {e.Mode}");
        SystemEvents.SessionSwitch += (_, e) => Log($"SessionSwitch {e.Reason}");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Application.Exit(); };
        var window = new Watcher();
        window.CreateHandle(); // never shown, so create the handle (and register) explicitly
        Application.Run(window);
        Log("watch stopped");
    }

    private static void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} (+{Since.Elapsed.TotalSeconds,8:F3}s) {message}";
        Console.WriteLine(line);
        _log?.WriteLine(line);
    }

    public Watcher()
    {
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Opacity = 0;
    }

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(false);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_USB_DEVICE,
        };
        if (RegisterDeviceNotification(Handle, ref filter, 0) == 0) Log($"RegisterDeviceNotification failed: {Marshal.GetLastWin32Error()}");
        var guid = GUID_CONSOLE_DISPLAY_STATE;
        if (RegisterPowerSettingNotification(Handle, ref guid, 0) == 0) Log($"RegisterPowerSettingNotification failed: {Marshal.GetLastWin32Error()}");
        Log($"registered for USB device and display-state notifications (hwnd 0x{Handle:X})");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DEVICECHANGE && (m.WParam == DBT_DEVICEARRIVAL || m.WParam == DBT_DEVICEREMOVECOMPLETE) && m.LParam != 0
            && Marshal.ReadInt32(m.LParam, 4) == DBT_DEVTYP_DEVICEINTERFACE)
        {
            var name = Marshal.PtrToStringUni(m.LParam + 28) ?? "?"; // dbcc_name follows size, type, reserved, guid
            Log($"{(m.WParam == DBT_DEVICEARRIVAL ? "USB ARRIVAL" : "USB REMOVAL")} {name}");
        }
        else if (m.Msg == WM_POWERBROADCAST)
        {
            switch ((int)m.WParam)
            {
                case PBT_APMSUSPEND: Log("WM_POWERBROADCAST suspend"); break;
                case PBT_APMRESUMESUSPEND: Log("WM_POWERBROADCAST resume (user)"); break;
                case PBT_APMRESUMEAUTOMATIC: Log("WM_POWERBROADCAST resume (automatic)"); break;
                case PBT_POWERSETTINGCHANGE:
                    var setting = Marshal.PtrToStructure<Guid>(m.LParam);
                    if (setting == GUID_CONSOLE_DISPLAY_STATE)
                    {
                        var value = Marshal.ReadInt32(m.LParam, 20); // after Guid (16) + DataLength (4)
                        Log($"CONSOLE_DISPLAY_STATE {value switch { 0 => "off", 1 => "on", 2 => "dimmed", _ => value.ToString() }}");
                    }
                    break;
            }
        }
        base.WndProc(ref m);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public short dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterDeviceNotification(nint recipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid powerSettingGuid, int flags);
}
