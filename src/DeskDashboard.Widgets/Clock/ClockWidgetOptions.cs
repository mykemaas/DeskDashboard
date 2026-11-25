namespace DeskDashboard.Widgets.Clock;

/// <summary>Options for one clock instance (plan/04-widgets.md § Clock).</summary>
public sealed class ClockWidgetOptions
{
    /// <summary>Null (the default) uses the global <c>Clock:Format24h</c>.</summary>
    public bool? Format24h { get; set; }

    public bool ShowSeconds { get; set; }

    public bool ShowDate { get; set; } = true;

    /// <summary>.NET date format for the line under the time. Null (the default) uses the global <c>Clock:DateFormat</c>.</summary>
    public string? DateFormat { get; set; }

    /// <summary>IANA time zone id, for example <c>"Europe/London"</c>. Null means the system's local time.</summary>
    public string? TimeZone { get; set; }

    /// <summary>Small caption for extra instances, for example <c>"London"</c>.</summary>
    public string? Label { get; set; }

    /// <summary>Tapping the clock toggles seconds on and off.</summary>
    public bool TapTogglesSeconds { get; set; } = true;
}
