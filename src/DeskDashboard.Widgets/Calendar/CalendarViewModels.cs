using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Calendar;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Calendar;

public sealed class CalendarWidgetOptions
{
    /// <summary>Join appears this many minutes before a meeting (and while it's on).</summary>
    public int JoinMinutesBefore { get; set; } = 10;

    /// <summary>The countdown turns amber this many minutes before.</summary>
    public int SoonMinutes { get; set; } = 5;
}

public enum MeetingPhase { Later, Soon, On, Past }

/// <summary>Words and colours for meetings: who they're from, when, and the countdown. Pure, so it's testable.</summary>
public static class CalendarText
{
    /// <summary>(name, colour class): a PC by its KVM name in its colour ("home"/"work"), a feed by its name ("personal").</summary>
    public static (string Name, string Tone) Source(string sourceId, IKvmState kvm)
    {
        if (sourceId.StartsWith(CalendarState.FeedPrefix, StringComparison.Ordinal)) return (sourceId[CalendarState.FeedPrefix.Length..], "personal");
        var m = kvm.Current.Machines.FirstOrDefault(x => string.Equals(x.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        var work = m is null ? sourceId.Equals("work", StringComparison.OrdinalIgnoreCase) : m.Port == 2 || m.Id.Equals("work", StringComparison.OrdinalIgnoreCase);
        return (m?.DisplayName ?? sourceId, work ? "work" : "home");
    }

    public static string Title(CalendarEventDto e) => e.Title.Length > 0 ? e.Title : "Busy";

    public static string Time(DateTimeOffset t, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(t, zone).ToString("h:mm", CultureInfo.InvariantCulture);

    /// <summary>"10:30 – 11:00", or "All day".</summary>
    public static string Range(CalendarEventDto e, TimeZoneInfo zone) => e.AllDay ? "All day" : $"{Time(e.Start, zone)} – {Time(e.End, zone)}";

    public static MeetingPhase Phase(CalendarEventDto e, DateTimeOffset now, int soonMinutes) =>
        e.End <= now ? MeetingPhase.Past
        : e.Start <= now ? MeetingPhase.On
        : e.Start - now <= TimeSpan.FromMinutes(soonMinutes) ? MeetingPhase.Soon
        : MeetingPhase.Later;

    /// <summary>"in 12 min", "in 2 h 5 min", "starting", "now · 18 min left", "tomorrow 9:00", "Fri 9:00".</summary>
    public static string Countdown(CalendarEventDto e, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (e.Start <= now) return $"now · {Span(e.End - now)} left";
        var wait = e.Start - now;
        if (wait < TimeSpan.FromMinutes(1)) return "starting";
        var localStart = TimeZoneInfo.ConvertTime(e.Start, zone);
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        if (localStart.Date == localNow.Date || wait < TimeSpan.FromHours(6)) return $"in {Span(wait)}";
        if (localStart.Date == localNow.Date.AddDays(1)) return $"tomorrow {Time(e.Start, zone)}";
        return $"{localStart.ToString("ddd", CultureInfo.InvariantCulture)} {Time(e.Start, zone)}";
    }

    /// <summary>"12 min", "1 h", "2 h 5 min" (rounded up to the minute, so it never says 0).</summary>
    public static string Span(TimeSpan t)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(t.TotalMinutes));
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }
}

/// <summary>One meeting row (the agenda; the widget's lead and "then").</summary>
public sealed partial class MeetingViewModel(Meeting meeting, string sourceName, string tone, DateTimeOffset now, CalendarWidgetOptions options, TimeZoneInfo zone) : ObservableObject
{
    public Meeting Meeting { get; } = meeting;
    public string Title => CalendarText.Title(Meeting.Event);
    public bool IsBusy => Meeting.Event.Title.Length == 0;
    public string Range { get; } = CalendarText.Range(meeting.Event, zone);
    public string Start { get; } = meeting.Event.AllDay ? "All day" : CalendarText.Time(meeting.Event.Start, zone);
    public string SourceName { get; } = sourceName;
    public bool Home => tone == "home";
    public bool Work => tone == "work";
    public bool Personal => tone == "personal";
    public bool Tentative => Meeting.Event.Tentative;
    public MeetingPhase Phase { get; } = CalendarText.Phase(meeting.Event, now, options.SoonMinutes);
    public bool IsPast => Phase == MeetingPhase.Past;
    public bool IsOn => Phase == MeetingPhase.On;
    public bool IsSoon => Phase == MeetingPhase.Soon;
    public string Countdown { get; } = CalendarText.Countdown(meeting.Event, now, zone);

    /// <summary>Join shows from a few minutes before until it ends, for a PC's meeting with a link.</summary>
    public bool CanJoin { get; } = meeting.CanJoin && !meeting.Event.AllDay && meeting.Event.End > now
                                   && meeting.Event.Start - now <= TimeSpan.FromMinutes(options.JoinMinutesBefore);
    public string JoinText => $"Join {Meeting.Event.JoinProvider}";

    [ObservableProperty] public partial string? Result { get; set; }
    [ObservableProperty] public partial bool Failed { get; set; }
}

internal static class Meetings
{
    public static MeetingViewModel Row(Meeting m, IKvmState kvm, DateTimeOffset now, CalendarWidgetOptions options, TimeZoneInfo zone)
    {
        var (name, tone) = CalendarText.Source(m.SourceId, kvm);
        return new MeetingViewModel(m, name, tone, now, options, zone);
    }

    public static async Task JoinAsync(MeetingViewModel row, IPcControl pc)
    {
        row.Failed = false;
        row.Result = "Joining…";
        var r = await pc.JoinMeetingAsync(row.Meeting.SourceId, row.Meeting.Event.Id);
        row.Failed = !r.Ok;
        row.Result = r.Ok ? $"Opened on {row.SourceName}" : r.Message ?? r.Outcome.ToString();
    }
}

/// <summary>
/// Today's agenda (and tomorrow's), the widget's tap (plan/phases/phase-9-calendar.md § 9.4): every calendar merged,
/// past meetings dimmed, the one that's on marked, Join where it applies.
/// </summary>
public sealed partial class CalendarAgendaViewModel : WidgetViewModel
{
    private readonly IPcControl _pc;

    public CalendarAgendaViewModel(CalendarState state, IKvmState kvm, IPcControl pc, CalendarWidgetOptions options, TimeProvider? time = null)
    {
        _pc = pc;
        var clock = time ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var zone = clock.LocalTimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        Today = [.. state.Day(today, zone).Select(m => Meetings.Row(m, kvm, now, options, zone))];
        Tomorrow = [.. state.Day(today.AddDays(1), zone).Select(m => Meetings.Row(m, kvm, now, options, zone))];
        TodayTitle = $"Today · {today.ToString("dddd, MMM d", CultureInfo.InvariantCulture)}";
        TomorrowTitle = $"Tomorrow · {today.AddDays(1).ToString("dddd", CultureInfo.InvariantCulture)}";
        Status = WidgetStatus.Ok;
    }

    public IReadOnlyList<MeetingViewModel> Today { get; }
    public IReadOnlyList<MeetingViewModel> Tomorrow { get; }
    public string TodayTitle { get; }
    public string TomorrowTitle { get; }
    public bool TodayEmpty => Today.Count == 0;
    public bool TomorrowEmpty => Tomorrow.Count == 0;

    [RelayCommand]
    private Task Join(MeetingViewModel row) => Meetings.JoinAsync(row, _pc);
}

/// <summary>
/// The next meeting (plan/phases/phase-9-calendar.md § 9.4): from every calendar, its title, time and source, a
/// countdown that turns amber in the last minutes and changes while it's on, Join for a PC's Teams/Zoom meeting,
/// and the one after. With nothing left today, tomorrow's first. Tap: the agenda.
/// </summary>
public sealed partial class CalendarWidgetViewModel : WidgetViewModel
{
    private readonly CalendarWidgetOptions _options;
    private readonly CalendarState _state;
    private readonly IKvmState _kvm;
    private readonly IPcControl _pc;
    private readonly IOverlayService? _overlay;
    private readonly TimeProvider _time;
    private readonly ITimer _tick;

    public CalendarWidgetViewModel(CalendarWidgetOptions options, CalendarState state, IKvmState kvm, IPcControl pc, IOverlayService? overlay = null, TimeProvider? time = null)
    {
        _options = options;
        _state = state;
        _kvm = kvm;
        _pc = pc;
        _overlay = overlay;
        _time = time ?? TimeProvider.System;
        _state.Changed += OnChanged;
        _tick = _time.CreateTimer(_ => OnUi(Refresh), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        Refresh();
    }

    [ObservableProperty] public partial MeetingViewModel? Lead { get; private set; }
    [ObservableProperty] public partial MeetingViewModel? Then { get; private set; }
    [ObservableProperty] public partial string Header { get; private set; } = "Calendar";
    [ObservableProperty] public partial string? AllDay { get; private set; }
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial bool HasLead { get; private set; }
    [ObservableProperty] public partial bool HasThen { get; private set; }
    [ObservableProperty] public partial bool HasAllDay { get; private set; }

    private void OnChanged(object? sender, string source) => OnUi(Refresh);

    internal void Refresh()
    {
        var now = _time.GetUtcNow();
        var (lead, then) = _state.Next(now);
        var zone = _time.LocalTimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var old = Lead;
        Lead = lead is null ? null : Meetings.Row(lead, _kvm, now, _options, zone);
        if (Lead is not null && old is not null && old.Meeting == lead && old.Result is { } result) { Lead.Result = result; Lead.Failed = old.Failed; } // keep a Join result showing
        Then = then is null ? null : Meetings.Row(then, _kvm, now, _options, zone);
        HasLead = Lead is not null;
        HasThen = Then is not null;
        Header = Lead?.IsOn == true ? "Now" : Lead is null ? "Calendar" : "Next meeting";
        var allDay = _state.Day(today, zone).Where(m => m.Event.AllDay).Select(m => CalendarText.Title(m.Event)).ToList();
        AllDay = allDay.Count == 0 ? null : $"All day: {string.Join(" · ", allDay)}";
        HasAllDay = AllDay is not null;
        EmptyText = _state.Sources().Count == 0
            ? "No calendars yet. Work's Outlook comes from its agent; add a personal calendar on the admin site's Integrations page."
            : "Nothing more today or tomorrow.";
        Status = WidgetStatus.Ok;
    }

    [RelayCommand]
    private Task Join(MeetingViewModel row) => Meetings.JoinAsync(row, _pc);

    public override void OnTap(Avalonia.Point position) => OpenAgenda();

    public void OpenAgenda() => _overlay?.Show(new CalendarAgendaViewModel(_state, _kvm, _pc, _options, _time));

    public override ValueTask DisposeAsync()
    {
        _state.Changed -= OnChanged;
        _tick.Dispose();
        return base.DisposeAsync();
    }
}
