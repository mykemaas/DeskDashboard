using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// The clock. Ticks on the next whole second (or minute, when seconds are hidden) with a one-shot timer that is
/// re-armed after every tick, so it never drifts and only redraws when the text changes.
/// </summary>
public sealed partial class ClockWidgetViewModel : WidgetViewModel
{
    // Fire just after the boundary, so the time we read is already the new second/minute.
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(15);

    private readonly ClockWidgetOptions _options;
    private readonly TimeProvider _time;
    private readonly ITimeSyncStatus _sync;
    private readonly TimeZoneInfo? _zone;
    private readonly ITimer _timer;
    private readonly IOverlayService? _overlay;
    private readonly ISystemStatus? _system;
    private readonly IAppControl? _app;
    private int _disposed;

    public ClockWidgetViewModel(
        ClockWidgetOptions options,
        ITimeSyncStatus sync,
        TimeProvider? time = null,
        IOverlayService? overlay = null,
        ISystemStatus? system = null,
        IAppControl? app = null)
    {
        _overlay = overlay;
        _system = system;
        _app = app;
        _options = options;
        _sync = sync;
        _time = time ?? TimeProvider.System;
        _zone = ClockFormatter.FindTimeZone(options.TimeZone);
        ShowSeconds = options.ShowSeconds;
        Label = string.IsNullOrWhiteSpace(options.Label) ? null : options.Label.Trim().ToUpperInvariant();
        if (options.TimeZone is { Length: > 0 } && _zone is null)
            Label = $"{Label ?? "CLOCK"} · UNKNOWN ZONE '{options.TimeZone}'";

        _timer = _time.CreateTimer(_ => OnUi(Tick), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _sync.Changed += OnSyncChanged;
        Refresh();
        Status = WidgetStatus.Ok; // the clock always runs, even offline
        Arm();
    }

    [ObservableProperty]
    public partial string Time { get; private set; } = "";

    [ObservableProperty]
    public partial string Seconds { get; private set; } = "";

    [ObservableProperty]
    public partial string AmPm { get; private set; } = "";

    [ObservableProperty]
    public partial string Date { get; private set; } = "";

    [ObservableProperty]
    public partial string? Label { get; private set; }

    [ObservableProperty]
    public partial bool IsNotSynced { get; private set; }

    [ObservableProperty]
    public partial bool ShowSeconds { get; private set; }

    public bool ShowAmPm => !_options.Format24h;

    public bool ShowDate => _options.ShowDate;

    public bool HasLabel => Label is not null;

    /// <summary>The time in the clock's zone right now.</summary>
    public DateTimeOffset Now
    {
        get
        {
            var utc = _time.GetUtcNow();
            return _zone is null ? TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone) : TimeZoneInfo.ConvertTime(utc, _zone);
        }
    }

    public override void OnTap(Point position)
    {
        if (!_options.TapTogglesSeconds)
            return;
        ShowSeconds = !ShowSeconds;
        Refresh();
        Arm();
    }

    /// <summary>Long-press opens the info sheet: the admin URL and QR code, status, restart.</summary>
    public override void OnLongPress(Point position)
    {
        if (_overlay is null || _system is null)
            return;
        _overlay.Show(new InfoSheetViewModel(_system.Read(), _app, _time));
    }

    private void Tick()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        Refresh();
        Arm();
    }

    private void Refresh()
    {
        var text = ClockFormatter.Format(Now, _options.Format24h, ShowSeconds, _options.ShowDate, _options.DateFormat);
        Time = text.Time;
        Seconds = text.Seconds;
        AmPm = text.AmPm;
        Date = text.Date;
        IsNotSynced = !_sync.IsSynchronized;
        LastUpdated = _time.GetUtcNow();
    }

    private void Arm()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        _timer.Change(ClockFormatter.DelayToNextBoundary(_time.GetUtcNow(), ShowSeconds) + Slack, Timeout.InfiniteTimeSpan);
    }

    // NTP sync can jump the clock by hours on a Pi with no RTC: redraw and re-align straight away.
    private void OnSyncChanged(object? sender, EventArgs e) => OnUi(Tick);

    public override ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _sync.Changed -= OnSyncChanged;
            _timer.Dispose();
        }
        return base.DisposeAsync();
    }
}
