using System.Security.Cryptography;
using System.Text;
using DeskDashboard.Contracts;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Calendar;

/// <summary>
/// An ICS feed's meetings in a window (Phase 9), with Ical.Net doing recurrences (RRULE, EXDATE, moved occurrences)
/// and time zones. Cancelled events are left out; floating times are local; all-day events run local midnight to
/// midnight. Titles and times only: no location, description or attendees.
/// </summary>
public static class IcsReader
{
    public static IReadOnlyList<CalendarEventDto> Read(string ics, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        // A wrong or non-secret link usually answers 200 with a sign-in page; Ical.Net would echo that page back in its
        // parse error, so check the shape first and say something short.
        var head = ics.AsSpan().TrimStart("﻿ \t\r\n");
        if (!head.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(head.StartsWith("<")
                ? "The link returned a web page (probably a sign-in page), not a calendar. Use the calendar's secret iCal address."
                : "The link didn't return an iCalendar file.");
        var calendar = Ical.Net.Calendar.Load(ics) ?? throw new FormatException("Not an iCalendar file.");
        var list = new List<CalendarEventDto>();
        // Occurrences are listed by start; begin a day early so a long meeting already running is included.
        var start = new CalDateTime(from.UtcDateTime.AddDays(-1), true);
        foreach (var occurrence in calendar.GetOccurrences(start, null))
        {
            var period = occurrence.Period;
            var begins = ToOffset(period.StartTime, zone);
            if (begins >= to) break;
            if (occurrence.Source is not CalendarEvent e || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            var allDay = !period.StartTime.HasTime;
            var ends = period.EffectiveEndTime is { } end ? ToOffset(end, zone) : allDay ? begins.AddDays(1) : begins;
            if (ends <= from) continue;
            var title = (e.Summary ?? "").Trim();
            if (title.Length > CalendarEventDto.MaxTitle) title = title[..CalendarEventDto.MaxTitle];
            list.Add(new CalendarEventDto(Id(e.Uid, begins), title, begins, ends, allDay,
                Tentative: string.Equals(e.Status, "TENTATIVE", StringComparison.OrdinalIgnoreCase)));
            if (list.Count >= CalendarDto.MaxEvents) break;
        }
        return list;
    }

    /// <summary>A CalDateTime as an instant: with its zone, or UTC, or floating/date-only in <paramref name="zone"/>.</summary>
    internal static DateTimeOffset ToOffset(CalDateTime t, TimeZoneInfo zone)
    {
        if (!t.HasTime)
        {
            var midnight = t.Date.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
        }
        if (t.IsFloating)
        {
            var local = DateTime.SpecifyKind(t.Value, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        return new DateTimeOffset(DateTime.SpecifyKind(t.AsUtc, DateTimeKind.Utc));
    }

    /// <summary>A short stable id for one occurrence: the event's UID and its start.</summary>
    public static string Id(string? uid, DateTimeOffset start) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{uid}|{start.UtcTicks}")))[..16];

    /// <summary>webcal:// is https:// for fetching.</summary>
    public static Uri? FeedUri(string url)
    {
        var u = url.Trim();
        if (u.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) u = "https://" + u["webcal://".Length..];
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;
    }

    /// <summary>"https://calendar.google.com/…/basic.ics" → "calendar.google.com/…ics" (enough to recognise, not to use).</summary>
    public static string Mask(string url) =>
        FeedUri(url) is { } u ? $"{u.Host}/…{(u.AbsolutePath.Length > 4 ? u.AbsolutePath[^4..] : "")}" : "(not a link)";
}

/// <summary>
/// Fetches the ICS feeds in <see cref="CalendarOptions"/> into <see cref="CalendarState"/> (Phase 9): every
/// <see cref="CalendarOptions.RefreshMinutes"/>, and at once when the feeds change on the admin site. The window is an
/// hour ago to the end of tomorrow. A failed fetch keeps the last good meetings and says why.
/// </summary>
public sealed class IcsCalendarService(
    IOptionsMonitor<CalendarOptions> options,
    CalendarState state,
    ILogger<IcsCalendarService>? logger = null,
    TimeProvider? time = null,
    Func<HttpMessageHandler>? handler = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Fetch now (the admin site's Test, or a save).</summary>
    public void RefreshNow() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var changed = options.OnChange(_ => RefreshNow());
        using var http = handler is null ? new HttpClient() : new HttpClient(handler());
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskDashboard/1.0");
        while (!stop.IsCancellationRequested)
        {
            await FetchAllAsync(http, stop);
            var wait = TimeSpan.FromMinutes(Math.Clamp(options.CurrentValue.RefreshMinutes, 1, 1440));
            try { await _wake.WaitAsync(wait, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal async Task FetchAllAsync(HttpClient http, CancellationToken ct)
    {
        var feeds = options.CurrentValue.Feeds.Where(f => !string.IsNullOrWhiteSpace(f.Url)).ToList();
        state.KeepFeeds(feeds.Select(f => f.Name));
        foreach (var feed in feeds) await FetchAsync(http, feed, ct);
    }

    internal async Task FetchAsync(HttpClient http, CalendarFeed feed, CancellationToken ct)
    {
        var id = CalendarState.FeedId(feed.Name);
        var now = _time.GetUtcNow();
        var zone = TimeZoneInfo.Local;
        var from = now.AddHours(-1);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var to = new DateTimeOffset(today.AddDays(2), zone.GetUtcOffset(today.AddDays(2)));
        try
        {
            if (IcsReader.FeedUri(feed.Url) is not { } uri) throw new FormatException("That isn't an https:// or webcal:// link.");
            var text = await http.GetStringAsync(uri, ct);
            var events = IcsReader.Read(text, from, to, zone);
            state.Set(id, new CalendarDto(now, events));
            _logger.LogInformation("Calendar feed {Name}: {Count} meeting(s) from now to the end of tomorrow", feed.Name, events.Count);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException or ArgumentException or InvalidOperationException
                                   or System.Runtime.Serialization.SerializationException)
        {
            if (ct.IsCancellationRequested) return;
            var message = ex is HttpRequestException { StatusCode: { } code } ? $"The link answered {(int)code} {code}" : ex.Message;
            if (message.Length > 300) message = message[..300] + "…";
            _logger.LogWarning("Calendar feed {Name} ({Url}): {Error}", feed.Name, IcsReader.Mask(feed.Url), message);
            // Keep the last good meetings; say why they may be old.
            var last = state.All().Where(m => m.SourceId.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(m => m.Event).ToList();
            var asOf = state.Sources().FirstOrDefault(s => s.SourceId.Equals(id, StringComparison.OrdinalIgnoreCase))?.AsOf ?? now;
            state.Set(id, new CalendarDto(asOf, last, $"Couldn't fetch: {message}"));
        }
    }
}
