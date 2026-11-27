using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>One appointment as Outlook has it (local times). Location and body are read only to find a join link.</summary>
public sealed record RawAppointment(string EntryId, string Subject, DateTime Start, DateTime End, bool AllDay, int BusyStatus, int MeetingStatus, string? Location, string? Body);

/// <summary>The PC's calendar: classic Outlook on Windows; a fake in tests.</summary>
public interface IOutlookCalendar
{
    /// <summary>Appointments overlapping the window (recurrences expanded), or why there are none.</summary>
    Task<(IReadOnlyList<RawAppointment>? Items, string? Problem)> ReadAsync(DateTime from, DateTime to);
}

/// <summary>
/// Classic Outlook's object model (Phase 9), on an STA thread, only while Outlook is running: it never starts
/// Outlook. The default calendar's items with recurrences expanded, restricted to the window.
/// </summary>
public sealed class OutlookComCalendar : IOutlookCalendar
{
    private const int OlFolderCalendar = 9;

    public Task<(IReadOnlyList<RawAppointment>? Items, string? Problem)> ReadAsync(DateTime from, DateTime to)
    {
        if (Process.GetProcessesByName("OUTLOOK").Length == 0) return Task.FromResult<(IReadOnlyList<RawAppointment>?, string?)>((null, "Outlook isn't running"));
        return Sta.RunAsync<(IReadOnlyList<RawAppointment>?, string?)>(() =>
        {
            var type = Type.GetTypeFromProgID("Outlook.Application");
            if (type is null) return (null, "Classic Outlook isn't installed");
            dynamic? app = null, items = null, restricted = null;
            try
            {
                app = Activator.CreateInstance(type)!; // the running Outlook (it's single-instance)
                dynamic folder = app.GetNamespace("MAPI").GetDefaultFolder(OlFolderCalendar);
                items = folder.Items;
                items.IncludeRecurrences = true;
                items.Sort("[Start]");
                // Restrict wants dates in the PC's own short date/time format, without seconds.
                var filter = $"[Start] < '{to:g}' AND [End] > '{from:g}'";
                restricted = items.Restrict(filter);
                var list = new List<RawAppointment>();
                foreach (dynamic item in restricted)
                {
                    try
                    {
                        string? body = null;
                        try { body = item.Body as string; } catch (COMException) { } // blocked by Outlook's security: no join link
                        if (body?.Length > 20_000) body = body[..20_000];
                        list.Add(new RawAppointment((string)item.EntryID, (string)(item.Subject ?? ""), (DateTime)item.Start, (DateTime)item.End,
                            (bool)item.AllDayEvent, (int)item.BusyStatus, (int)item.MeetingStatus, item.Location as string, body));
                    }
                    catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException) { }
                    finally { Marshal.ReleaseComObject(item); }
                    if (list.Count >= 200) break;
                }
                return (list, null);
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or UnauthorizedAccessException)
            {
                return (null, $"Outlook didn't answer: {ex.Message}");
            }
            finally
            {
                foreach (var o in new object?[] { restricted, items, app }) if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
            }
        });
    }
}

/// <summary>Finds a meeting's join link in its location or body: Teams, Zoom, Google Meet, Webex.</summary>
public static partial class MeetingLinks
{
    public static (string Provider, string Url)? Find(params string?[] texts)
    {
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            foreach (var (provider, regex) in Patterns)
                if (regex.Match(text) is { Success: true } m) return (provider, m.Value.TrimEnd('>', ')', '.', ',', '"', '\''));
        }
        return null;
    }

    private static readonly (string, Regex)[] Patterns =
    [
        ("Teams", TeamsRegex()), ("Zoom", ZoomRegex()), ("Meet", MeetRegex()), ("Webex", WebexRegex()),
    ];

    [GeneratedRegex(@"https://teams\.(microsoft|live)\.com/(l/meetup-join|meet)/[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex TeamsRegex();

    [GeneratedRegex(@"https://([\w-]+\.)?zoom\.us/(j|my|w)/[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex ZoomRegex();

    [GeneratedRegex(@"https://meet\.google\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}", RegexOptions.IgnoreCase)]
    private static partial Regex MeetRegex();

    [GeneratedRegex(@"https://[\w-]+\.webex\.com/[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebexRegex();
}

/// <summary>Calendar on this PC (Phase 9): read Outlook and tell the panel; titles can stay here.</summary>
public sealed record CalendarSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Off: the panel shows "Busy" instead of the title.</summary>
    public bool ShowTitles { get; init; } = true;
}

/// <summary>
/// The PC's meetings for the panel (Phase 9): read from Outlook every 2 minutes (and when asked), an hour ago to the
/// end of tomorrow; cancelled ones left out; each meeting's join link kept here, so the panel can only ask to join a
/// meeting by its id. Pushes on change and on every (re)connect.
/// </summary>
public sealed class CalendarCollector : IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(2);
    private const int OlFree = 0, OlTentative = 1, OlMeetingCanceled = 5, OlMeetingReceivedAndCanceled = 7;

    private readonly IntegrationSettingsStore _settings;
    private readonly IOutlookCalendar _outlook;
    private readonly Func<string, object, Task> _push;
    private readonly IUrlOpener _urls;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private Dictionary<string, string> _links = [];
    private CalendarDto? _last;
    private string? _lastProblem;
    private ITimer? _timer;

    public CalendarCollector(IntegrationSettingsStore settings, IOutlookCalendar outlook, Func<string, object, Task> push, IUrlOpener urls,
        ILogger? logger = null, TimeProvider? time = null)
    {
        _settings = settings;
        _outlook = outlook;
        _push = push;
        _urls = urls;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _settings.Changed += (_, _) => _ = PollAsync(force: true);
    }

    /// <summary>What was last sent (the Integrations page shows it).</summary>
    public CalendarDto? Current { get { lock (_lock) return _last; } }

    public event EventHandler? Changed;

    public void Start() => _timer = _time.CreateTimer(_ => _ = PollAsync(), null, TimeSpan.FromSeconds(5), PollInterval);

    public Task PublishAsync() => PollAsync(force: true);

    /// <summary>One read. Sends the meetings if they changed (or <paramref name="force"/>). Safe from any thread.</summary>
    public async Task PollAsync(bool force = false)
    {
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            var s = _settings.Current.Calendar;
            var now = _time.GetLocalNow();
            CalendarDto dto;
            Dictionary<string, string> links = [];
            if (!s.Enabled) dto = new CalendarDto(now, [], "Calendar is off on this PC.");
            else
            {
                var from = now.DateTime.AddHours(-1);
                var to = now.Date.AddDays(2);
                var (items, problem) = await _outlook.ReadAsync(from, to);
                if (problem != _lastProblem)
                {
                    if (problem is not null) _logger.LogInformation("Calendar: {Problem}", problem);
                    _lastProblem = problem;
                }
                dto = new CalendarDto(now, items is null ? [] : Map(items, s, links), problem);
            }
            CalendarDto? previous;
            lock (_lock)
            {
                previous = _last;
                _last = dto;
                _links = links;
            }
            var changed = previous is null || previous.Status != dto.Status || !previous.Events.SequenceEqual(dto.Events);
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
            if (changed || force) await _push(nameof(IAgentHub.Calendar), dto);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Calendar read failed: {Error}", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static IReadOnlyList<CalendarEventDto> Map(IReadOnlyList<RawAppointment> items, CalendarSettings s, Dictionary<string, string> links)
    {
        var list = new List<CalendarEventDto>();
        foreach (var a in items.OrderBy(a => a.Start))
        {
            if (a.MeetingStatus is OlMeetingCanceled or OlMeetingReceivedAndCanceled) continue;
            if (a.AllDay && a.BusyStatus == OlFree && string.IsNullOrWhiteSpace(a.Subject)) continue;
            var start = new DateTimeOffset(a.Start, TimeZoneInfo.Local.GetUtcOffset(a.Start));
            var end = new DateTimeOffset(a.End, TimeZoneInfo.Local.GetUtcOffset(a.End));
            var id = Id(a.EntryId, start);
            var link = MeetingLinks.Find(a.Location, a.Body);
            if (link is { } l) links[id] = l.Url;
            var title = s.ShowTitles ? a.Subject.Trim() : "";
            if (title.Length > CalendarEventDto.MaxTitle) title = title[..CalendarEventDto.MaxTitle];
            list.Add(new CalendarEventDto(id, title, start, end, a.AllDay, a.BusyStatus == OlTentative, link?.Provider));
            if (list.Count >= CalendarDto.MaxEvents) break;
        }
        return list;
    }

    /// <summary>A short stable id: Outlook's item id (shared by a series) and the occurrence's start.</summary>
    internal static string Id(string entryId, DateTimeOffset start) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{entryId}|{start.UtcTicks}")))[..16];

    /// <summary>The panel's Join: opens the link this PC found for that meeting. Unknown ids are refused.</summary>
    public CommandResult Join(string eventId)
    {
        string? url;
        lock (_lock) _links.TryGetValue(eventId, out url);
        if (url is null) return new CommandResult(CommandOutcome.Refused, "That meeting has no join link on this PC (or it's gone from the calendar).");
        _logger.LogInformation("Joining a meeting ({Host})", new Uri(url).Host);
        return _urls.Open(url);
    }

    public void Dispose() => _timer?.Dispose();
}
