using System.Runtime.InteropServices;

namespace DeskDashboard.KvmAgent.Actions;

/// <summary>
/// <c>SendInput</c> to the foreground window: chords as virtual keys (or hardware scan codes, which many games need),
/// text as Unicode characters (or scan codes through the current layout, Phase 5's games).
/// </summary>
public sealed class InputSender : IInputSender
{
    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4, KEYEVENTF_SCANCODE = 0x8;
    private const uint MAPVK_VK_TO_VSC = 0;
    private static readonly HashSet<ushort> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0xA3, 0xA5, 0x6F, 0x90];

    public void SendChord(KeyChord chord, bool scanCodes)
    {
        var inputs = new List<INPUT>();
        foreach (var m in chord.Modifiers) inputs.Add(Key(m, up: false, scanCodes));
        inputs.Add(Key(chord.Key, up: false, scanCodes));
        inputs.Add(Key(chord.Key, up: true, scanCodes));
        foreach (var m in chord.Modifiers.Reverse()) inputs.Add(Key(m, up: true, scanCodes));
        Send(inputs);
    }

    public async Task TypeAsync(string text, int charDelayMs, bool scanCodes, CancellationToken ct)
    {
        foreach (var c in text)
        {
            ct.ThrowIfCancellationRequested();
            if (scanCodes && VkKeyScan(c) is var vk and not -1)
            {
                var shift = (vk & 0x100) != 0;
                var chord = new KeyChord(shift ? [0x10] : [], (ushort)(vk & 0xFF));
                SendChord(chord, scanCodes: true);
            }
            else
            {
                Send([Unicode(c, up: false), Unicode(c, up: true)]);
            }
            if (charDelayMs > 0) await Task.Delay(charDelayMs, ct);
        }
    }

    private static INPUT Key(ushort vk, bool up, bool scanCodes)
    {
        var flags = (up ? KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
        ushort scan = 0;
        if (scanCodes)
        {
            scan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC);
            flags |= KEYEVENTF_SCANCODE;
        }
        return new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = scanCodes ? (ushort)0 : vk, wScan = scan, dwFlags = flags } } };
    }

    private static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) } },
    };

    private static void Send(List<INPUT> inputs) => SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScan(char ch);
}
