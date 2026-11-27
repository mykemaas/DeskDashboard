using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Integrations;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class CalendarCollectorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kvmagent-cal-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly DateTime Today = DateTime.Today;

    private static RawAppointment A(string id, string subject, int startHour, int busy = 2, int meeting = 1, string? location = null, string? body = null, bool allDay = false) =>
        new(id, subject, Today.AddHours(startHour), Today.AddHours(startHour + 1), allDay, busy, meeting, location, body);

    private sealed class FakeOutlook : IOutlookCalendar
    {
        public List<RawAppointment> Items { get; set; } = [];
        public string? Problem { get; set; }
        public Task<(IReadOnlyList<RawAppointment>? Items, string? Problem)> ReadAsync(DateTime from, DateTime to) =>
            Task.FromResult<(IReadOnlyList<RawAppointment>?, string?)>(Problem is null ? (Items, null) : (null, Problem));
    }

    private sealed class Opener : IUrlOpener
    {
        public List<string> Opened { get; } = [];
        public CommandResult Open(string url) { Opened.Add(url); return CommandResult.Done; }
    }

    [Theory]
    [InlineData("Join: https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=%7b%22Tid%22%7d>", "Teams", "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=%7b%22Tid%22%7d")]
    [InlineData("Zoom: https://acme.zoom.us/j/12345678901?pwd=xyz.", "Zoom", "https://acme.zoom.us/j/12345678901?pwd=xyz")]
    [InlineData("https://meet.google.com/abc-defg-hij", "Meet", "https://meet.google.com/abc-defg-hij")]
    [InlineData("(https://acme.webex.com/meet/pat)", "Webex", "https://acme.webex.com/meet/pat")]
    public void Join_links_are_found(string text, string provider, string url) =>
        Assert.Equal((provider, url), MeetingLinks.Find(null, text));

    [Fact]
    public void No_link_no_join() => Assert.Null(MeetingLinks.Find("Room 4", "Agenda: budget. See https://example.com/doc"));

    [Fact]
    public void Cancelled_meetings_go_titles_can_stay_and_links_stay_on_the_pc()
    {
        var links = new Dictionary<string, string>();
        var items = new[]
        {
            A("1", "Standup", 9, location: "Microsoft Teams Meeting", body: "https://teams.microsoft.com/l/meetup-join/abc"),
            A("2", "Cancelled sync", 10, meeting: 5),
            A("3", "Maybe lunch", 12, busy: 1),
            A("4", "", 0, busy: 0, allDay: true), // an empty free all-day item
        };
        var events = CalendarCollector.Map(items, new CalendarSettings(), links);
        Assert.Equal(["Standup", "Maybe lunch"], events.Select(e => e.Title));
        Assert.Equal("Teams", events[0].JoinProvider);
        Assert.True(events[1].Tentative);
        Assert.Single(links); // the URL itself isn't in the event

        var hidden = CalendarCollector.Map(items, new CalendarSettings { ShowTitles = false }, []);
        Assert.All(hidden, e => Assert.Equal("", e.Title));
    }

    [Fact]
    public async Task Pushes_on_change_joins_by_id_and_refuses_unknown_ids()
    {
        using var store = new IntegrationSettingsStore(_dir, watch: false);
        var outlook = new FakeOutlook { Items = [A("1", "Standup", 9, body: "https://acme.zoom.us/j/123")] };
        var opener = new Opener();
        var pushed = new List<CalendarDto>();
        using var collector = new CalendarCollector(store, outlook, (_, p) => { pushed.Add((CalendarDto)p); return Task.CompletedTask; }, opener);

        await collector.PollAsync();
        await collector.PollAsync(); // nothing changed
        Assert.Single(pushed);
        await collector.PublishAsync(); // a reconnect sends it again
        Assert.Equal(2, pushed.Count);

        var id = pushed[0].Events[0].Id;
        Assert.True(collector.Join(id).Ok);
        Assert.Equal(["https://acme.zoom.us/j/123"], opener.Opened);
        Assert.Equal(CommandOutcome.Refused, collector.Join("not-a-meeting").Outcome);

        outlook.Problem = "Outlook isn't running";
        await collector.PollAsync();
        Assert.Equal("Outlook isn't running", pushed[^1].Status);
        Assert.Empty(pushed[^1].Events);
        Assert.Equal(CommandOutcome.Refused, collector.Join(id).Outcome); // links go with the meetings
    }

    [Fact]
    public async Task Turned_off_on_this_pc_sends_nothing_but_says_so()
    {
        using var store = new IntegrationSettingsStore(_dir, watch: false);
        store.Update(s => s with { Calendar = s.Calendar with { Enabled = false } });
        var pushed = new List<CalendarDto>();
        using var collector = new CalendarCollector(store, new FakeOutlook { Items = [A("1", "Secret", 9)] }, (_, p) => { pushed.Add((CalendarDto)p); return Task.CompletedTask; }, new Opener());
        await collector.PollAsync(force: true);
        Assert.Empty(pushed[^1].Events);
        Assert.Equal("Calendar is off on this PC.", pushed[^1].Status);
    }
}
