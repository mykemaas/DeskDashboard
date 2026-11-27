namespace DeskDashboard.Contracts;

/// <summary>
/// One meeting as the panel sees it (plan/phases/phase-9-calendar.md): title and time only. <see cref="Title"/> is
/// empty when the PC hides titles. <see cref="JoinProvider"/> ("Teams", "Zoom", "Meet", "Webex") says there's a
/// join link; the link itself stays on the PC, which opens it when asked by <see cref="Id"/>.
/// </summary>
public sealed record CalendarEventDto(
    string Id,
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool AllDay,
    bool Tentative = false,
    string? JoinProvider = null)
{
    public const int MaxTitle = 200;
}

/// <summary>A source's meetings from an hour ago to the end of tomorrow, and why there are none if that's not normal.</summary>
public sealed record CalendarDto(DateTimeOffset AsOf, IReadOnlyList<CalendarEventDto> Events, string? Status = null)
{
    public const int MaxEvents = 100;

    public string? Validate()
    {
        if (Events.Count > MaxEvents) return $"At most {MaxEvents} meetings.";
        if (Status?.Length > 200) return "The calendar status is at most 200 characters.";
        foreach (var e in Events)
        {
            if (string.IsNullOrWhiteSpace(e.Id) || e.Id.Length > 64) return "Each meeting needs an id of up to 64 characters.";
            if (e.Title.Length > CalendarEventDto.MaxTitle) return $"A meeting title is at most {CalendarEventDto.MaxTitle} characters.";
            if (e.End < e.Start) return "A meeting can't end before it starts.";
        }
        return null;
    }
}
