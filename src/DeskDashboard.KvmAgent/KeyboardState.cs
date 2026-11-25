using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// Stuck modifier keys after a KVM switch. The KVM moves the keyboard away mid-keypress if keys are still held when it
/// switches, so this PC never sees their key-up and Windows keeps them "down" (Ctrl, Alt, Win…) until they're pressed
/// again. Two remedies: wait for the hotkey's keys to be released before switching, and release any modifiers still
/// marked down when the keyboard comes back.
/// </summary>
internal static class KeyboardState
{
    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const ushort VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

    /// <summary>An unassigned key: pressing it between Win down and up stops the Start menu opening on our Win key-up.</summary>
    private const ushort VK_UNASSIGNED = 0xE8;

    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;

    private static readonly ushort[] Modifiers = [VK_LCONTROL, VK_RCONTROL, VK_LMENU, VK_RMENU, VK_LSHIFT, VK_RSHIFT, VK_LWIN, VK_RWIN];

    public static bool IsDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Waits until the modifiers and <paramref name="key"/> are all up, at most <paramref name="timeout"/>.
    /// Returns how long it waited.
    /// </summary>
    public static async Task<TimeSpan> WaitForReleaseAsync(Keys key, TimeSpan timeout, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var watched = new[] { VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN, (ushort)key };
        while (watched.Any(IsDown) && sw.Elapsed < timeout)
            await Task.Delay(15, ct);
        return sw.Elapsed;
    }

    /// <summary>Sends key-up for every modifier Windows still has down. Returns their names (empty if none were stuck).</summary>
    public static IReadOnlyList<string> ReleaseStuckModifiers()
    {
        var stuck = Modifiers.Where(IsDown).ToList();
        if (stuck.Count == 0) return [];

        var inputs = new List<INPUT>();
        if (stuck.Contains(VK_LWIN) || stuck.Contains(VK_RWIN))
        {
            inputs.Add(Key(VK_UNASSIGNED, up: false));
            inputs.Add(Key(VK_UNASSIGNED, up: true));
        }
        inputs.AddRange(stuck.Select(vk => Key(vk, up: true)));
        SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());
        return stuck.Select(Name).ToList();
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (vk is VK_RCONTROL or VK_RMENU or VK_LWIN or VK_RWIN ? KEYEVENTF_EXTENDEDKEY : 0),
            },
        },
    };

    private static string Name(ushort vk) => vk switch
    {
        VK_LCONTROL => "LCtrl", VK_RCONTROL => "RCtrl", VK_LMENU => "LAlt", VK_RMENU => "RAlt",
        VK_LSHIFT => "LShift", VK_RSHIFT => "RShift", VK_LWIN => "LWin", VK_RWIN => "RWin", _ => $"0x{vk:X2}",
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    // Sized for the largest member (MOUSEINPUT), so Marshal.SizeOf<INPUT> matches what SendInput expects.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
