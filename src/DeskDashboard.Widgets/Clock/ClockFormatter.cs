using System.Globalization;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// The text a clock shows at a given moment. <see cref="Seconds"/> is drawn small beside the big digits
/// (as in the mockups), so it's separate from <see cref="Time"/>; it's empty when seconds are hidden.
/// </summary>
public readonly record struct ClockText(string Time, string Seconds, string AmPm, string Date);

public static class ClockFormatter
{
    public const string DefaultDateFormat = "dddd, MMM d";

    // Day and month names in English, independent of the Pi's locale.
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static ClockText Format(DateTimeOffset localTime, bool format24h, bool showSeconds, bool showDate, string? dateFormat)
    {
        // 12-hour: no leading zero ("9:05"). 24-hour: leading zero ("09:05").
        var time = localTime.ToString(format24h ? "HH:mm" : "h:mm", Culture);
        var seconds = showSeconds ? localTime.ToString("ss", Culture) : "";
        var amPm = format24h ? "" : localTime.ToString("tt", Culture);
        var date = "";
        if (showDate)
        {
            try
            {
                date = localTime.ToString(string.IsNullOrWhiteSpace(dateFormat) ? DefaultDateFormat : dateFormat, Culture);
            }
            catch (FormatException)
            {
                date = localTime.ToString(DefaultDateFormat, Culture);
            }
        }
        return new ClockText(time, seconds, amPm, date);
    }

    /// <summary>How long until the next whole second or minute, measured in UTC (every zone's offset is whole minutes).</summary>
    public static TimeSpan DelayToNextBoundary(DateTimeOffset now, bool showSeconds)
    {
        var period = showSeconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        var utcTicks = now.UtcTicks;
        var next = (utcTicks / period + 1) * period;
        return TimeSpan.FromTicks(next - utcTicks);
    }

    /// <summary>Resolves an IANA (or Windows) id. Returns null if it's unknown.</summary>
    public static TimeZoneInfo? FindTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }
}
