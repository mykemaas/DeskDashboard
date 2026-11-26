using System.Drawing;
using System.Drawing.Drawing2D;
using DeskDashboard.Contracts;

namespace DeskDashboard.KvmAgent;

/// <summary>What the tray icon shows (plan/05-kvm-agent.md § Tray icon). Pure, so it can be tested.</summary>
public enum TrayState { Selected, NotSelected, Unknown, PiUnreachable }

public static class TrayStatus
{
    public static (TrayState State, string Tooltip) From(string machineId, KvmStateDto? state, bool reachable)
    {
        if (!reachable || state is null) return (TrayState.PiUnreachable, "DeskDashboard KVM: can't reach the Pi");
        var selected = state.Machines.FirstOrDefault(m => string.Equals(m.Id, state.SelectedMachineId, StringComparison.OrdinalIgnoreCase));
        var known = state.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred;
        if (!known || selected is null) return (TrayState.Unknown, "DeskDashboard KVM: selection unknown");
        return string.Equals(selected.Id, machineId, StringComparison.OrdinalIgnoreCase)
            ? (TrayState.Selected, $"DeskDashboard KVM: {selected.DisplayName} (this PC) has the keyboard")
            : (TrayState.NotSelected, $"DeskDashboard KVM: {selected.DisplayName} has the keyboard");
    }
}

/// <summary>
/// The tray icon's picture: a monitor outline in the state's colour, filled when this PC is selected (agent design
/// 01 § A). Drawn with System.Drawing (GDI+, no WinForms) as a PNG that Avalonia's tray icon takes.
/// </summary>
internal static class TrayArt
{
    public static MemoryStream Draw(TrayState state)
    {
        var color = state switch
        {
            TrayState.Selected => Color.FromArgb(0x4F, 0xC3, 0xF7),
            TrayState.NotSelected => Color.FromArgb(0xA3, 0xAF, 0xBF),
            TrayState.Unknown => Color.FromArgb(0xFF, 0xCA, 0x28),
            _ => Color.FromArgb(0xEF, 0x53, 0x50),
        };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(color, 3) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            var screen = new Rectangle(3, 4, 26, 18);
            if (state == TrayState.Selected) { using var fill = new SolidBrush(color); g.FillRectangle(fill, screen); }
            g.DrawRectangle(pen, screen);
            g.DrawLine(pen, 16, 23, 16, 27);
            g.DrawLine(pen, 10, 28, 22, 28);
        }
        var stream = new MemoryStream();
        bmp.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        return stream;
    }
}