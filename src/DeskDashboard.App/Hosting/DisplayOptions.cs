namespace DeskDashboard.App.Hosting;

/// <summary>How the 1480×320 UI is rotated onto the panel's native 320×1480 mode (plan/03-dashboard-app.md § Rotation).</summary>
public enum RotationStrategy
{
    /// <summary>Strategy A: the DRM backend rotates the output (<c>DrmOutputOptions.Orientation</c>).</summary>
    Backend,

    /// <summary>Strategy B: a rotated root visual, plus a libinput calibration matrix (udev rule) for touch.</summary>
    RootTransform,
}

public sealed class DisplayOptions
{
    public const string SectionName = "Display";

    /// <summary>
    /// DRM device for the display controller (vc4, which drives HDMI-A-1). Use udev's stable by-path link:
    /// on a Pi 4 the vc4 and v3d nodes come up as card0/card1 in either order, depending on the boot.
    /// </summary>
    public string DrmCard { get; set; } = "/dev/dri/by-path/platform-gpu-card";

    /// <summary>
    /// 0, 90, 180 or 270. Depends on which way the panel is mounted. Applied at startup.
    /// 270 is upright for the panel as mounted (Phase 0.5). Avalonia's direction is the opposite of
    /// the console's <c>rotate=90</c> in cmdline.txt.
    /// </summary>
    public int Rotation { get; set; } = 270;

    public RotationStrategy RotationStrategy { get; set; } = RotationStrategy.Backend;

    /// <summary>Logical design size. The window is this size on the dev PC.</summary>
    public int Width { get; set; } = 1480;

    public int Height { get; set; } = 320;

    public bool ConnectorsForceProbe { get; set; }
}
