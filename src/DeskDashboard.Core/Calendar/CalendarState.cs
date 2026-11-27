using DeskDashboard.Contracts;

namespace DeskDashboard.Core.Calendar;

/// <summary>Calendar settings (settings.json, the admin site's Integrations page): the personal ICS feeds.</summary>
public sealed class CalendarOptions
{
    public const string SectionName = "Calendar";

    /// <summary>Secret ICS links (Google "Secret address in iCal format", iCloud, Outlook.com publish link).</summary>
    public List<CalendarFeed> Feeds { get; set; } = [];

    public int RefreshMinutes { get; set; } = 10;
}

public sealed class CalendarFeed
{
    /// <summary>Shown on the panel's agenda ("Personal").</summary>
    public string Name { get; set; } = "Personal";

    /// <summary>The secret link (https:// or webcal://). Never shown in full.</summary>
    public string Url { get; set; } = "";
}

/// <summary>A meeting and where it came from: a PC's agent (machine id) or an ICS feed ("feed:Personal").</summary>
public sealed record Meeting(string SourceId, CalendarEventDto Event)
{
    public bool FromPc => !SourceId.StartsWith(CalendarState.FeedPrefix, StringComparison.Ordinal);

    /// <summary>Only a PC's meetings can be joined: the PC opens the link it found.</summary>
    public bool CanJoin => FromPc && Event.JoinProvider is not null;

    public bool IsOn(DateTimeOffset now) => Event.Start <= now && now < Event.End;
}

/// <summary>A source's state for the admin site: when it last reported, how many meetings, and any problem.</summary>
public sealed record CalendarSourceStatus(string SourceId, DateTimeOffset AsOf, int Count, string? Status);

/// <summary>
/// Every calendar the panel knows (plan/phases/phase-9-calendar.md): each PC's meetings from its agent and each ICS
/// feed's, merged. In memory only. The widget asks for the next meeting and the agenda.
/// </summary>
public sealed class CalendarState
{
    public const string FeedPrefix = "feed:";

    private readonly object _gate = new();
    private readonly Dictionary<string, CalendarDto> _sources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A source's meetings changed (source id). Any thread.</summary>
    public event EventHandler<string>? Changed;

    public static string FeedId(string name) => FeedPrefix + name;

    /// <summary>Stores a source's meetings; returns why they were refused, or null.</summary>
    public string? Set(string sourceId, CalendarDto calendar)
    {
        if (calendar.Validate() is { } error) return error;
        lock (_gate)
        {
            if (_sources.TryGetValue(sourceId, out var old) && Same(old, calendar)) { _sources[sourceId] = calendar; return null; }
            _sources[sourceId] = calendar;
        }
        Changed?.Invoke(this, sourceId);
        return null;
    }

    public void Remove(string sourceId)
    {
        bool removed;
        lock (_gate) removed = _sources.Remove(sourceId);
        if (removed) Changed?.Invoke(this, sourceId);
    }

    /// <summary>Feeds no longer configured (removed on the admin site).</summary>
    public void KeepFeeds(IEnumerable<string> names)
    {
        var keep = names.Select(FeedId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> gone;
        lock (_gate) gone = _sources.Keys.Where(k => k.StartsWith(FeedPrefix, StringComparison.Ordinal) && !keep.Contains(k)).ToList();
        foreach (var g in gone) Remove(g);
    }

    private static bool Same(CalendarDto a, CalendarDto b) => a.Status == b.Status && a.Events.SequenceEqual(b.Events);

    public IReadOnlyList<CalendarSourceStatus> Sources()
    {
        lock (_gate) return _sources.Select(kv => new CalendarSourceStatus(kv.Key, kv.Value.AsOf, kv.Value.Events.Count, kv.Value.Status)).ToList();
    }

    /// <summary>Every meeting, by start time (all-day ones first on their day).</summary>
    public IReadOnlyList<Meeting> All()
    {
        lock (_gate)
            return _sources.SelectMany(kv => kv.Value.Events.Select(e => new Meeting(kv.Key, e)))
                .OrderBy(m => m.Event.Start).ThenBy(m => m.Event.AllDay ? 0 : 1).ThenBy(m => m.Event.End).ToList();
    }

    public Meeting? Find(string sourceId, string eventId) => All().FirstOrDefault(m => m.SourceId.Equals(sourceId, StringComparison.OrdinalIgnoreCase) && m.Event.Id == eventId);

    /// <summary>
    /// What the widget leads with: a meeting that's on now (the one that started last, if several overlap), else the
    /// next to start; and the one after it. All-day events never count as "next".
    /// </summary>
    public (Meeting? Lead, Meeting? Then) Next(DateTimeOffset now)
    {
        var timed = All().Where(m => !m.Event.AllDay && m.Event.End > now).ToList();
        var on = timed.Where(m => m.IsOn(now)).OrderByDescending(m => m.Event.Start).FirstOrDefault();
        var upcoming = timed.Where(m => m.Event.Start > now).ToList();
        var lead = on ?? upcoming.FirstOrDefault();
        var then = upcoming.FirstOrDefault(m => m != lead);
        return (lead, then);
    }

    /// <summary>A local day's meetings: all-day ones first, then by start.</summary>
    public IReadOnlyList<Meeting> Day(DateOnly day, TimeZoneInfo zone) =>
        All().Where(m => Overlaps(m.Event, day, zone)).OrderBy(m => m.Event.AllDay ? 0 : 1).ThenBy(m => m.Event.Start).ToList();

    private static bool Overlaps(CalendarEventDto e, DateOnly day, TimeZoneInfo zone)
    {
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var end = start.AddDays(1);
        return e.Start < end && e.End > start && !(e.AllDay && e.End == start);
    }
}
