using System.ComponentModel.DataAnnotations;

namespace DeskDashboard.Core.Screen;

/// <summary>How the screen goes dark (plan/04-widgets.md § Screen power).</summary>
public enum ScreenMethod
{
    /// <summary>DPMS on the panel (DRM mode), the black overlay on a desktop window.</summary>
    Auto,

    /// <summary>DRM connector DPMS off: the backlight goes fully dark (Phase 0.6).</summary>
    Dpms,

    /// <summary>An opaque black layer over everything. The backlight stays on.</summary>
    BlackOverlay,

    /// <summary>Never turn the screen off.</summary>
    None,
}

/// <summary>The <c>Screen</c> settings section; the admin Screen page edits it.</summary>
public sealed class ScreenOptions
{
    public const string SectionName = "Screen";

    /// <summary>How long every PC must be idle before the screen turns off.</summary>
    [Range(10, 3600)]
    public int OffGraceSeconds { get; set; } = 60;

    /// <summary>How long a tap on the dark screen keeps it on while every PC is still idle.</summary>
    [Range(5, 600)]
    public int TouchWakeSeconds { get; set; } = 30;

    /// <summary>A PC whose display is off counts as asleep (Modern Standby PCs may never report Suspend).</summary>
    public bool TreatDisplayOffAsAsleep { get; set; } = true;

    /// <summary>The "Screen off in N s" toast shows for this many seconds before the screen turns off.</summary>
    [Range(0, 600)]
    public int CountdownSeconds { get; set; } = 45;

    public ScreenMethod Method { get; set; } = ScreenMethod.Auto;
}
