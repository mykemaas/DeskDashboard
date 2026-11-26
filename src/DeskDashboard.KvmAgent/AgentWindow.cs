using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// A never-shown window that receives the Win32 notifications (from the Phase 0.8 spike): USB device-interface
/// arrival/removal, suspend/resume, and the console display state (on/off/dimmed: Modern Standby's real "asleep"
/// signal). Session ending (sign-out, shutdown) comes from <see cref="SystemEvents"/>. Everything is forwarded to
/// <see cref="AgentCore"/>.
/// </summary>
internal sealed class AgentWindow : Form
{
    private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private const int WM_DEVICECHANGE = 0x0219, WM_POWERBROADCAST = 0x0218, WM_HOTKEY = 0x0312;
    private const int HotkeyId = 0xD00D;
    private const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_DEVICEINTERFACE = 5;
    private const int PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12, PBT_POWERSETTINGCHANGE = 0x8013;
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(1);

    private readonly AgentCore _core;
    private readonly ILogger _logger;
    private nint _deviceNotify;
    private nint _powerNotify;
    private Action? _onHotkey;

    public AgentWindow(AgentCore core, ILogger logger)
    {
        _core = core;
        _logger = logger;
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Opacity = 0;
        SystemEvents.SessionEnding += OnSessionEnding;
    }

    /// <summary>The window is never shown, so create the handle (and register) explicitly.</summary>
    public void Start() => CreateHandle();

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
        _deviceNotify = RegisterDeviceNotification(Handle, ref filter, 0);
        if (_deviceNotify == 0) _logger.LogWarning("RegisterDeviceNotification failed ({Error}); relying on the poll", Marshal.GetLastWin32Error());
        var guid = GUID_CONSOLE_DISPLAY_STATE;
        _powerNotify = RegisterPowerSettingNotification(Handle, ref guid, 0);
        if (_powerNotify == 0) _logger.LogWarning("RegisterPowerSettingNotification failed ({Error}); no display-state reports", Marshal.GetLastWin32Error());
    }

    /// <summary>Registers the global hotkey (plan/05 § Behaviour: the KVM toggle). False if another app already owns it.</summary>
    public bool RegisterHotkey(Hotkey hotkey, Action onPressed)
    {
        UnregisterHotkey();
        _onHotkey = onPressed;
        _registered = RegisterHotKey(Handle, HotkeyId, hotkey.Modifiers | Hotkey.ModNoRepeat, (uint)hotkey.Key);
        return _registered;
    }

    /// <summary>Lets go of the hotkey (a new one is being set, or the recorder needs to see the keys).</summary>
    public void UnregisterHotkey()
    {
        if (_registered && IsHandleCreated) UnregisterHotKey(Handle, HotkeyId);
        _registered = false;
    }

    private bool _registered;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam == HotkeyId)
        {
            _onHotkey?.Invoke();
        }
        else if (m.Msg == WM_DEVICECHANGE && (m.WParam == DBT_DEVICEARRIVAL || m.WParam == DBT_DEVICEREMOVECOMPLETE) && m.LParam != 0
            && Marshal.ReadInt32(m.LParam, 4) == DBT_DEVTYP_DEVICEINTERFACE)
        {
            _core.OnDevicesChanged();
        }
        else if (m.Msg == WM_POWERBROADCAST)
        {
            switch ((int)m.WParam)
            {
                case PBT_APMSUSPEND:
                    _logger.LogInformation("Suspending");
                    Goodbye(ct => _core.OnSuspendAsync(ct));
                    break;
                case PBT_APMRESUMESUSPEND:
                case PBT_APMRESUMEAUTOMATIC:
                    _logger.LogInformation("Resumed");
                    _ = Task.Run(_core.OnResumeAsync);
                    break;
                case PBT_POWERSETTINGCHANGE when Marshal.PtrToStructure<Guid>(m.LParam) == GUID_CONSOLE_DISPLAY_STATE:
                    var value = Marshal.ReadInt32(m.LParam, 20); // after Guid (16) + DataLength (4)
                    var on = value != 0;                          // 0 off, 1 on, 2 dimmed (counts as on)
                    _ = Task.Run(() => _core.OnDisplayChangedAsync(on));
                    break;
            }
        }
        base.WndProc(ref m);
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        _logger.LogInformation("Session ending ({Reason})", e.Reason);
        Goodbye(ct => _core.OnShutdownAsync(ct));
    }

    /// <summary>A last report with a short timeout: Windows gives us a moment, not forever.</summary>
    private static void Goodbye(Func<CancellationToken, Task> send)
    {
        using var cts = new CancellationTokenSource(GoodbyeTimeout);
        try { Task.Run(() => send(cts.Token)).Wait(GoodbyeTimeout + TimeSpan.FromMilliseconds(200)); }
        catch (AggregateException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            UnregisterHotkey();
            if (_deviceNotify != 0) UnregisterDeviceNotification(_deviceNotify);
            if (_powerNotify != 0) UnregisterPowerSettingNotification(_powerNotify);
        }
        base.Dispose(disposing);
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
    private static extern bool UnregisterDeviceNotification(nint handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(nint handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
