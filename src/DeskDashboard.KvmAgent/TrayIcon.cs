using System.Diagnostics;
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

/// <summary>The optional tray icon: a coloured monitor glyph and a menu. Call <see cref="Update"/> on the UI thread.</summary>
internal sealed class LegacyTrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Dictionary<TrayState, Icon> _icons = [];
    private TrayState? _shown;

    public LegacyTrayIcon(Action switchKvm, Action sendTest, Action releaseKeys, Action openEditor, string configFolder, string logFolder)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Switch KVM", null, (_, _) => switchKvm());
        menu.Items.Add("Launchers && Panels…", null, (_, _) => openEditor());
        menu.Items.Add("Release stuck keys", null, (_, _) => releaseKeys());
        menu.Items.Add("Send test report", null, (_, _) => sendTest());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open config folder", null, (_, _) => Open(configFolder));
        menu.Items.Add("View log", null, (_, _) => Open(logFolder));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "DeskDashboard KVM" };
        _icon.DoubleClick += (_, _) => switchKvm();
        Update(TrayState.PiUnreachable, "DeskDashboard KVM: connecting…");
    }

    public void Update(TrayState state, string tooltip)
    {
        if (_shown != state)
        {
            if (!_icons.TryGetValue(state, out var icon)) _icons[state] = icon = Draw(state);
            _icon.Icon = icon;
            _shown = state;
        }
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
    }

    public void ShowBalloon(string text, bool warning) =>
        _icon.ShowBalloonTip(3000, "DeskDashboard KVM", text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);

    /// <summary>A monitor outline in the state's colour; filled when this PC is selected.</summary>
    internal static Icon Draw(TrayState state)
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
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        foreach (var i in _icons.Values) i.Dispose();
    }
}
