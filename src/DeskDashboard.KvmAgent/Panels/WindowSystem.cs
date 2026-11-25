using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DeskDashboard.KvmAgent.Panels;

/// <summary>The window operations context panels need; a seam so the rules can be tested.</summary>
public interface IWindowSystem
{
    /// <summary>The visible, uncloaked top-level windows and the foreground window.</summary>
    (IReadOnlyList<WindowInfo> Windows, WindowInfo? Foreground) Scan();

    nint Foreground();

    bool IsMinimized(nint window);

    /// <summary>Brings a window to the front (restoring it if minimised). False if Windows wouldn't allow it.</summary>
    bool Focus(nint window);

    void Minimize(nint window);
}

/// <summary>Who's using the microphone, from Windows' privacy records.</summary>
public interface IMicUsage
{
    MicUsers Read();
}

/// <summary>
/// Win32: <c>EnumWindows</c> for visible, uncloaked top-level windows; process names through
/// <c>QueryFullProcessImageName</c> (cached per process id); package family names for packaged apps.
/// </summary>
public sealed class Win32WindowSystem : IWindowSystem
{
    private readonly ConcurrentDictionary<int, (string Name, string? Package, DateTime At)> _processes = new();

    public (IReadOnlyList<WindowInfo> Windows, WindowInfo? Foreground) Scan()
    {
        var list = new List<WindowInfo>();
        var fg = GetForegroundWindow();
        WindowInfo? foreground = null;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsCloaked(hwnd)) return true;
            if (Describe(hwnd) is { } w)
            {
                list.Add(w);
                if (hwnd == fg) foreground = w;
            }
            return true;
        }, 0);
        // The foreground window can be one EnumWindows skips (e.g. an owned or tool window): describe it anyway.
        if (foreground is null && fg != 0) foreground = Describe(fg);
        if (_processes.Count > 512) _processes.Clear();
        return (list, foreground);
    }

    public WindowInfo? Describe(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        var (name, package) = ProcessInfo((int)pid);
        if (name.Length == 0) return null;
        var len = GetWindowTextLength(hwnd);
        var sb = new StringBuilder(len + 1);
        if (len > 0) GetWindowText(hwnd, sb, sb.Capacity);
        return new WindowInfo(hwnd, (int)pid, name, sb.ToString(), package);
    }

    private (string Name, string? Package) ProcessInfo(int pid)
    {
        if (_processes.TryGetValue(pid, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(5)) return (c.Name, c.Package);
        var name = "";
        string? package = null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != 0)
        {
            try
            {
                var sb = new StringBuilder(1024);
                var size = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref size)) name = Path.GetFileName(sb.ToString());
                var plen = 0u;
                if (GetPackageFamilyName(h, ref plen, null) == ERROR_INSUFFICIENT_BUFFER && plen > 0)
                {
                    var pb = new StringBuilder((int)plen);
                    if (GetPackageFamilyName(h, ref plen, pb) == 0) package = pb.ToString();
                }
            }
            finally { CloseHandle(h); }
        }
        _processes[pid] = (name, package, DateTime.UtcNow);
        return (name, package);
    }

    public nint Foreground() => GetForegroundWindow();

    public bool IsMinimized(nint window) => IsIconic(window);

    public void Minimize(nint window) => ShowWindow(window, SW_MINIMIZE);

    /// <summary>
    /// <c>SetForegroundWindow</c> is restricted to processes that received the last input. The documented workarounds:
    /// a synthetic Alt press (which counts as our input), and attaching to the foreground thread's input queue.
    /// </summary>
    public bool Focus(nint window)
    {
        if (GetForegroundWindow() == window) return true;
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        if (SetForegroundWindow(window) && GetForegroundWindow() == window) return true;

        // Alt down/up: Windows then lets this process set the foreground window.
        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, 0);
        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
        if (SetForegroundWindow(window) && GetForegroundWindow() == window) return true;

        var fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var ours = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != ours && AttachThreadInput(ours, fgThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(ours, fgThread, false);
        }
        return GetForegroundWindow() == window;
    }

    private static bool IsCloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const int DWMWA_CLOAKED = 14;
    private const int SW_RESTORE = 9, SW_MINIMIZE = 6;
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool doAttach);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(nint h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(nint h, ref uint length, StringBuilder? name);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
}

/// <summary>
/// The microphone privacy records (plan/11 § Match rules): under
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone</c>, packaged apps
/// are subkeys named by package family and desktop apps are under <c>NonPackaged</c>, named by exe path with <c>#</c>
/// for <c>\</c>. An app is using the microphone while its <c>LastUsedTimeStop</c> is 0 (and it has a start time).
/// </summary>
public sealed class RegistryMicUsage : IMicUsage
{
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public MicUsers Read()
    {
        var exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (root is null) return MicUsers.None;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key is null) continue;
                if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var app in key.GetSubKeyNames())
                    {
                        using var appKey = key.OpenSubKey(app);
                        if (appKey is not null && InUse(appKey)) exes.Add(Path.GetFileName(app.Replace('#', '\\')));
                    }
                }
                else if (InUse(key))
                {
                    packages.Add(name);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return MicUsers.None;
        }
        return new MicUsers(exes, packages);
    }

    private static bool InUse(RegistryKey key) =>
        key.GetValue("LastUsedTimeStop") is long stop && stop == 0 &&
        key.GetValue("LastUsedTimeStart") is long start && start != 0;
}

/// <summary>
/// <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND)</c>: calls back when the foreground window changes, so a profile is
/// re-checked at once rather than at the next scan. Create it on a thread with a message loop (the agent's UI thread).
/// </summary>
public sealed class ForegroundHook : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;

    private readonly WinEventProc _proc; // kept alive while the hook exists
    private readonly nint _hook;

    public ForegroundHook(Action changed)
    {
        _proc = (_, _, _, _, _, _, _) => changed();
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    public bool Installed => _hook != 0;

    public void Dispose()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
    }

    private delegate void WinEventProc(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
}
