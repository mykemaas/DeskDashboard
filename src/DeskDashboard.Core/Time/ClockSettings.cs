namespace DeskDashboard.Core.Time;

/// <summary>
/// The <c>Clock</c> settings section: how time and date are shown everywhere, set on the admin site's
/// Location &amp; Time page. A clock instance can still override either value in its own options.
/// </summary>
public sealed class ClockSettings
{
    public const string SectionName = "Clock";

    public bool Format24h { get; set; }

    /// <summary>.NET date format for the line under the time.</summary>
    public string DateFormat { get; set; } = "dddd, MMM d";
}
