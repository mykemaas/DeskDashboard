using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// A never-shown Win32 window that receives the notifications the agent needs (from the Phase 0.8 spike): USB
/// device-interface arrival/removal, suspend/resume, the console display state (on/off/dimmed: Modern Standby's real
/// "asleep" signal), the session ending (sign-out, shutdown), and the switch hotkey. Everything is forwarded to
/// <see cref="AgentCore"/>.
/// </summary>
/// <remarks>
/// Plain Win32 since Phase 8.10 (it was a WinForms form): created on the UI thread, whose Avalonia message loop
/// dispatches its messages. A top-level window rather than a message-only one, because suspend/resume and
/// session-end are broadcast to top-level windows only.
/// </remarks>
internal sealed class AgentWindow : IDisposable
{
    private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private const uint WM_DEVICECHANGE = 0x0219, WM_POWERBROADCAST = 0x0218, WM_HOTKEY = 0x0312, WM_QUERYENDSESSION = 0x0011;
    private const int HotkeyId = 0xD00D;
    private const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_DEVICEINTERFACE = 5;
    private const int PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12, PBT_POWERSETTINGCHANGE = 0x8013;
    private const string ClassName = "DeskDashboard.KvmAgent.Window";
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(1);

    private readonly AgentCore _core;
    private readonly ILogger _logger;
    private readonly WndProcDelegate _proc; // kept alive: Windows calls it
    private nint _hwnd;
    private nint _deviceNotify;
    private nint _powerNotify;
    private Action? _onHotkey;
    private bool _registered;
    private bool _goodbyeSent;

    public AgentWindow(AgentCore core, ILogger logger)
    {
        _core = core;
        _logger = logger;
        _proc = WndProc;
    }

    /// <summary>Creates the window (on the UI thread) and registers for the notifications.</summary>
    public void Start()
    {
        var module = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = module,
            lpszClassName = ClassName,
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410) // 1410: already registered
            throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed");
        // WS_POPUP, never shown; WS_EX_TOOLWINDOW keeps it out of Alt+Tab even if something shows it.
        _hwnd = CreateWindowEx(0x00000080, ClassName, "DeskDashboard agent", 0x80000000, 0, 0, 0, 0, 0, 0, module, 0);
        if (_hwnd == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed");

        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_USB_DEVICE,
        };
        _deviceNotify = RegisterDeviceNotification(_hwnd, ref filter, 0);
        if (_deviceNotify == 0) _logger.LogWarning("RegisterDeviceNotification failed ({Error}); relying on the poll", Marshal.GetLastWin32Error());
        var guid = GUID_CONSOLE_DISPLAY_STATE;
        _powerNotify = RegisterPowerSettingNotification(_hwnd, ref guid, 0);
        if (_powerNotify == 0) _logger.LogWarning("RegisterPowerSettingNotification failed ({Error}); no display-state reports", Marshal.GetLastWin32Error());
    }

    /// <summary>Registers the global hotkey (plan/05 § Behaviour: the KVM toggle). False if another app already owns it.</summary>
    public bool RegisterHotkey(Hotkey hotkey, Action onPressed)
    {
        UnregisterHotkey();
        _onHotkey = onPressed;
        _registered = RegisterHotKey(_hwnd, HotkeyId, hotkey.Modifiers | Hotkey.ModNoRepeat, (uint)hotkey.Key);
        return _registered;
    }

    /// <summary>Lets go of the hotkey (a new one is being set, or the recorder needs to see the keys).</summary>
    public void UnregisterHotkey()
    {
        if (_registered && _hwnd != 0) UnregisterHotKey(_hwnd, HotkeyId);
        _registered = false;
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == WM_HOTKEY && wParam == HotkeyId)
            {
                _onHotkey?.Invoke();
            }
            else if (msg == WM_DEVICECHANGE && (wParam == DBT_DEVICEARRIVAL || wParam == DBT_DEVICEREMOVECOMPLETE) && lParam != 0
                && Marshal.ReadInt32(lParam, 4) == DBT_DEVTYP_DEVICEINTERFACE)
            {
                _core.OnDevicesChanged();
            }
            else if (msg == WM_POWERBROADCAST)
            {
                switch ((int)wParam)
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
                    case PBT_POWERSETTINGCHANGE when Marshal.PtrToStructure<Guid>(lParam) == GUID_CONSOLE_DISPLAY_STATE:
                        var value = Marshal.ReadInt32(lParam, 20); // after Guid (16) + DataLength (4)
                        var on = value != 0;                       // 0 off, 1 on, 2 dimmed (counts as on)
                        _ = Task.Run(() => _core.OnDisplayChangedAsync(on));
                        break;
                }
                return 1;
            }
            else if (msg == WM_QUERYENDSESSION && !_goodbyeSent)
            {
                // Sign-out or shutdown: a last report while Windows still waits for us. (Allowed to end: return TRUE.)
                _goodbyeSent = true;
                _logger.LogInformation("Session ending");
                Goodbye(ct => _core.OnShutdownAsync(ct));
                return 1;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Window message {Message:X} failed", msg); // never let an exception cross into Windows
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>A last report with a short timeout: Windows gives us a moment, not forever.</summary>
    private static void Goodbye(Func<CancellationToken, Task> send)
    {
        using var cts = new CancellationTokenSource(GoodbyeTimeout);
        try { Task.Run(() => send(cts.Token)).Wait(GoodbyeTimeout + TimeSpan.FromMilliseconds(200)); }
        catch (AggregateException) { }
    }

    public void Dispose()
    {
        UnregisterHotkey();
        if (_deviceNotify != 0) UnregisterDeviceNotification(_deviceNotify);
        if (_powerNotify != 0) UnregisterPowerSettingNotification(_powerNotify);
        if (_hwnd != 0) DestroyWindow(_hwnd);
        _deviceNotify = _powerNotify = _hwnd = 0;
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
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

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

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
