using System.Net;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Calendar;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class CalendarTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero); // a Friday

    private static CalendarEventDto E(string id, int startMin, int lengthMin, bool allDay = false, string title = "Meeting", string? join = null) =>
        new(id, title, T.AddMinutes(startMin), T.AddMinutes(startMin + lengthMin), allDay, JoinProvider: join);

    [Fact]
    public void Next_prefers_the_meeting_that_is_on_and_skips_all_day_ones()
    {
        var state = new CalendarState();
        state.Set("work", new CalendarDto(T, [E("a", -10, 30, title: "Standup", join: "Teams"), E("b", 30, 30, title: "Design review"), E("day", -600, 1440, allDay: true)]));
        state.Set(CalendarState.FeedId("Personal"), new CalendarDto(T, [E("p", 90, 60, title: "Dentist")]));

        var (lead, then) = state.Next(T);
        Assert.Equal("a", lead!.Event.Id);
        Assert.True(lead.CanJoin);
        Assert.Equal("b", then!.Event.Id);

        (lead, then) = state.Next(T.AddMinutes(25)); // standup over
        Assert.Equal("b", lead!.Event.Id);
        Assert.Equal("p", then!.Event.Id);
        Assert.False(then.CanJoin); // a feed's meeting never joins
    }

    [Fact]
    public void Overlapping_meetings_lead_with_the_one_that_started_last()
    {
        var state = new CalendarState();
        state.Set("work", new CalendarDto(T, [E("long", -60, 120), E("short", -5, 20)]));
        Assert.Equal("short", state.Next(T).Lead!.Event.Id);
    }

    [Fact]
    public void A_day_lists_all_day_first_and_keeps_meetings_crossing_midnight()
    {
        var zone = TimeZoneInfo.Utc;
        var state = new CalendarState();
        state.Set("work", new CalendarDto(T, [E("late", 8 * 60 + 30, 60), E("day", -15 * 60, 24 * 60, allDay: true), E("x", 60, 30)]));
        var today = state.Day(new DateOnly(2026, 11, 27), zone);
        Assert.Equal(["day", "x", "late"], today.Select(m => m.Event.Id));
        Assert.Equal(["late"], state.Day(new DateOnly(2026, 11, 28), zone).Select(m => m.Event.Id)); // 23:30–00:30
    }

    [Fact]
    public void Changes_are_announced_only_when_something_changed_and_bad_data_is_refused()
    {
        var state = new CalendarState();
        var changes = 0;
        state.Changed += (_, _) => changes++;
        var dto = new CalendarDto(T, [E("a", 0, 30)]);
        Assert.Null(state.Set("work", dto));
        Assert.Null(state.Set("work", dto with { AsOf = T.AddMinutes(2) })); // same meetings
        Assert.Equal(1, changes);
        Assert.NotNull(state.Set("work", new CalendarDto(T, [new CalendarEventDto("b", "x", T, T.AddMinutes(-1), false)])));
        state.Set(CalendarState.FeedId("Old"), dto);
        state.KeepFeeds(["Personal"]);
        Assert.DoesNotContain(state.Sources(), s => s.SourceId == "feed:Old");
    }

    private const string Ics = """
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:test
        BEGIN:VTIMEZONE
        TZID:America/New_York
        BEGIN:STANDARD
        DTSTART:19701101T020000
        RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU
        TZOFFSETFROM:-0400
        TZOFFSETTO:-0500
        END:STANDARD
        BEGIN:DAYLIGHT
        DTSTART:19700308T020000
        RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU
        TZOFFSETFROM:-0500
        TZOFFSETTO:-0400
        END:DAYLIGHT
        END:VTIMEZONE
        BEGIN:VEVENT
        UID:gym
        SUMMARY:Gym
        DTSTART;TZID=America/New_York:20261102T110000
        DTEND;TZID=America/New_York:20261102T120000
        RRULE:FREQ=DAILY
        EXDATE;TZID=America/New_York:20261128T110000
        END:VEVENT
        BEGIN:VEVENT
        UID:gone
        SUMMARY:Cancelled thing
        STATUS:CANCELLED
        DTSTART:20261127T170000Z
        DTEND:20261127T180000Z
        END:VEVENT
        BEGIN:VEVENT
        UID:bday
        SUMMARY:Sam's birthday
        DTSTART;VALUE=DATE:20261128
        DTEND;VALUE=DATE:20261129
        END:VEVENT
        BEGIN:VEVENT
        UID:far
        SUMMARY:Next week
        DTSTART:20261204T170000Z
        DTEND:20261204T180000Z
        END:VEVENT
        END:VCALENDAR
        """;

    [Fact]
    public void Ics_a_web_page_instead_of_a_calendar_gives_a_short_error()
    {
        var page = "<!doctype html><html><head>" + new string('x', 50_000) + "</head></html>";
        var ex = Assert.Throws<FormatException>(() => IcsReader.Read(page, T, T.AddDays(1), TimeZoneInfo.Utc));
        Assert.Contains("web page", ex.Message);
        Assert.True(ex.Message.Length < 200);
    }

    [Fact]
    public void Ics_recurrences_exceptions_time_zones_and_all_day_events()
    {
        var zone = TimeZoneInfo.Utc;
        var events = IcsReader.Read(Ics, T.AddHours(-1), new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero), zone);
        // Gym at 11:00 New York (16:00 UTC) today; the 28th is excluded; the cancelled one and next week's are left out.
        Assert.Equal(["Gym 2026-11-27T16:00:00Z", "Sam's birthday 2026-11-28T00:00:00Z"],
            events.Select(e => $"{e.Title} {e.Start.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}"));
        Assert.True(events[1].AllDay);
        Assert.Equal(TimeSpan.FromHours(24), events[1].End - events[1].Start);
        Assert.Equal(16, events[0].Id.Length);
    }

    [Fact]
    public void Feed_links_are_checked_and_masked()
    {
        Assert.Equal("https://calendar.google.com/x/basic.ics", IcsReader.FeedUri("webcal://calendar.google.com/x/basic.ics")!.ToString());
        Assert.Null(IcsReader.FeedUri("calendar.google.com/x"));
        Assert.Equal("calendar.google.com/….ics", IcsReader.Mask("https://calendar.google.com/calendar/ical/secret123/private-abc/basic.ics"));
    }

    private sealed class Feeds(CalendarOptions value) : IOptionsMonitor<CalendarOptions>
    {
        public CalendarOptions CurrentValue { get; } = value;
        public CalendarOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<CalendarOptions, string?> listener) => null;
    }

    private sealed class FakeHttp(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer());
    }

    [Fact]
    public async Task A_failed_fetch_keeps_the_last_meetings_and_says_why()
    {
        var feed = new CalendarFeed { Name = "Personal", Url = "https://example.test/cal.ics" };
        var state = new CalendarState();
        var time = new FakeTimeProvider(T);
        var service = new IcsCalendarService(new Feeds(new CalendarOptions { Feeds = [feed] }), state, time: time);
        var ok = true;
        using var http = new HttpClient(new FakeHttp(() => ok ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Ics) } : new HttpResponseMessage(HttpStatusCode.Forbidden)));

        await service.FetchAllAsync(http, CancellationToken.None);
        var first = state.Sources().Single();
        Assert.Null(first.Status);
        Assert.True(first.Count >= 1);

        ok = false;
        await service.FetchAllAsync(http, CancellationToken.None);
        var second = state.Sources().Single();
        Assert.Equal(first.Count, second.Count);
        Assert.Contains("403", second.Status);
    }
}
