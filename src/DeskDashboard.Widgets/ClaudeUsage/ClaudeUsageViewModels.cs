using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Integrations;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Widgets.ClaudeUsage;

public sealed class ClaudeUsageOptions;

public enum MeterLevel { Normal, Warn, Danger }

/// <summary>One meter (plan/design/02-components.md § Meter): label, value with a small unit, a bar, a caption.</summary>
public sealed record MeterViewModel(string Label, string Value, string Unit, double Percent, MeterLevel Level, string Caption, bool Muted)
{
    public bool IsWarn => Level == MeterLevel.Warn;
    public bool IsDanger => Level == MeterLevel.Danger;
}

/// <summary>One session in the detail overlay.</summary>
public sealed record SessionRowViewModel(string Name, string Model, string Context, string Cost, string Age);

/// <summary>A PC's row (plan/design/02-components.md § Claude Code row).</summary>
public sealed record ClaudeRowViewModel(
    string MachineId,
    string MachineName,
    bool HomeAccent,
    string ModeChip,
    int ActiveCount,
    string? AgeText,
    IReadOnlyList<MeterViewModel> Meters,
    string? Message,
    IReadOnlyList<SessionRowViewModel> Sessions,
    string Sources)
{
    public bool HasActive => ActiveCount > 0;
    public string ActiveText => $"{ActiveCount} active";
    public bool HasMeters => Meters.Count > 0;
    public bool HasMessage => Message is not null;
    public bool HasAge => AgeText is not null;
}

/// <summary>Builds the rows from <see cref="ClaudeUsageState"/>: resets, staleness, thresholds, money and times.</summary>
public static class ClaudeRows
{
    public static ClaudeRowViewModel Build(MachineStateDto machine, ClaudeUsageView? view, ClaudeDisplayOptions options, DateTimeOffset now, TimeZoneInfo zone)
    {
        var home = machine.Port != 2 && !machine.Id.Equals("work", StringComparison.OrdinalIgnoreCase);
        if (view is null)
            return new(machine.Id, machine.DisplayName, home, "", 0, null, [],
                machine.Online ? $"No Claude Code reading from {machine.DisplayName} yet." : $"{machine.DisplayName} is offline.", [], "");
        var u = view.Usage;
        var meters = new List<MeterViewModel>();
        string chip = u.Mode switch
        {
            ClaudeMode.Subscription => "Subscription",
            ClaudeMode.GatewaySpend => "Gateway · spend limit",
            ClaudeMode.ApiSpend => "API key",
            ClaudeMode.CloudSpend => u.Platform ?? "Cloud",
            _ => "",
        };
        switch (u.Mode)
        {
            case ClaudeMode.Subscription when view.Session is not null || view.Week is not null:
                meters.Add(Window("Session", view.Session, options, now, zone, weekday: false));
                meters.Add(Window("Week", view.Week, options, now, zone, weekday: true));
                break;
            case ClaudeMode.Subscription when u.Spend is { } value:
                // No limit readings (no terminal session): telemetry's usage at API prices, as a guide.
                meters.Add(Spend(value, options, now, zone));
                break;
            case ClaudeMode.GatewaySpend or ClaudeMode.ApiSpend or ClaudeMode.CloudSpend when u.Spend is { } s:
                meters.Add(Spend(s, options, now, zone));
                break;
        }
        var message = u.Status ?? (u.Mode is ClaudeMode.GatewaySpend or ClaudeMode.ApiSpend or ClaudeMode.CloudSpend && u.Spend is null ? "No spend reading yet." : null);
        if (message is not null && meters.Count > 0) message = u.Mode is ClaudeMode.Subscription ? "Limits: run claude in a terminal (VS Code doesn't report them)" : message;
        var age = view.Age > TimeSpan.FromMinutes(5) && meters.Count > 0 ? "as of " + Ago(view.Age) : null;
        var sessions = u.ActiveSessions.Select(x => new SessionRowViewModel(
            x.Name ?? "Session", x.Model,
            x.ContextPercent is { } c ? $"{c:0}% context" : "",
            x.CostUsd is { } cost ? Money(cost) : "",
            Ago(now - x.LastActivity))).ToList();
        return new(machine.Id, machine.DisplayName, home, chip, u.ActiveSessions.Count, age, meters, message, sessions, u.Sources);
    }

    private static MeterViewModel Window(string label, WindowView? w, ClaudeDisplayOptions o, DateTimeOffset now, TimeZoneInfo zone, bool weekday)
    {
        if (w is null) return new(label, "–", "", 0, MeterLevel.Normal, "no reading yet", Muted: true);
        var reset = TimeZoneInfo.ConvertTime(w.ResetsAt, zone);
        var when = weekday && reset - TimeZoneInfo.ConvertTime(now, zone) > TimeSpan.FromHours(20)
            ? reset.ToString("ddd h:mm tt", CultureInfo.InvariantCulture)
            : reset.ToString("h:mm tt", CultureInfo.InvariantCulture);
        return new(label, w.UsedPercent.ToString("0", CultureInfo.InvariantCulture), "%", w.UsedPercent, Level(w.UsedPercent, o),
            w.Muted ? $"reset at {when}" : $"resets {when}", w.Muted);
    }

    private static MeterViewModel Spend(SpendReading s, ClaudeDisplayOptions o, DateTimeOffset now, TimeZoneInfo zone)
    {
        var pct = s.LimitUsd is > 0 ? (double)(s.UsedUsd / s.LimitUsd.Value * 100) : 0;
        var unit = s.LimitUsd is { } limit ? $" of {Money(limit)}{(s.LimitSource == "budget" ? " budget" : "")}" :
            s.LimitSource == "none" ? " · no budget set" : s.LimitSource == "api-value" ? " at API prices" : "";
        string caption;
        if (s.LimitSource == "gateway")
        {
            caption = string.Join(" · ", new[] { s.Period, s.ResetsAt is { } r ? "resets " + TimeZoneInfo.ConvertTime(r, zone).ToString("MMM d", CultureInfo.InvariantCulture) : null }
                .Where(x => !string.IsNullOrEmpty(x)));
        }
        else
        {
            var month = DateTime.TryParseExact(s.Period, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m.ToString("MMMM", CultureInfo.InvariantCulture) : s.Period;
            caption = s.TodayUsd is { } today ? $"{month} · today {Money(today)}" : month;
        }
        var label = s.LimitSource == "api-value" ? "Usage est." : s.IsEstimate ? "Spend est." : "Spend";
        return new(label, Money(s.UsedUsd), unit, pct, s.LimitUsd is > 0 ? Level(pct, o) : MeterLevel.Normal, caption, Muted: false);
    }

    private static MeterLevel Level(double pct, ClaudeDisplayOptions o) =>
        pct >= o.DangerPercent ? MeterLevel.Danger : pct >= o.WarnPercent ? MeterLevel.Warn : MeterLevel.Normal;

    public static string Money(decimal usd) => usd >= 100 ? $"${usd:0}" : $"${usd:0.00}";

    public static string Ago(TimeSpan d) =>
        d < TimeSpan.FromMinutes(1) ? "now" : d < TimeSpan.FromHours(1) ? $"{(int)d.TotalMinutes} min ago" :
        d < TimeSpan.FromDays(1) ? $"{(int)d.TotalHours} h ago" : $"{(int)d.TotalDays} d ago";
}

/// <summary>
/// Claude Code usage (plan/13-claude-code-usage.md § Widget): a row per PC in the mode that PC is signed in with:
/// session and week meters (subscription), or spend against a limit or budget. Rechecks every 30 s so reset windows
/// and reading ages stay right. Tap: the sessions overlay.
/// </summary>
public sealed partial class ClaudeUsageWidgetViewModel : WidgetViewModel
{
    private readonly ClaudeUsageState _claude;
    private readonly IKvmState _kvm;
    private readonly IOptionsMonitor<IntegrationOptions>? _options;
    private readonly IOverlayService? _overlay;
    private readonly TimeProvider _time;
    private readonly ITimer _tick;

    public ClaudeUsageWidgetViewModel(ClaudeUsageOptions options, ClaudeUsageState claude, IKvmState kvm,
        IOptionsMonitor<IntegrationOptions>? integrations = null, IOverlayService? overlay = null, TimeProvider? time = null)
    {
        _claude = claude;
        _kvm = kvm;
        _options = integrations;
        _overlay = overlay;
        _time = time ?? TimeProvider.System;
        _claude.Changed += OnChanged;
        _kvm.Changed += OnKvmChanged;
        _tick = _time.CreateTimer(_ => OnUi(Refresh), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<ClaudeRowViewModel> Rows { get; private set; } = [];

    private void OnChanged(object? sender, string machineId) => OnUi(Refresh);

    private void OnKvmChanged(object? sender, KvmStateDto e) => OnUi(Refresh);

    internal void Refresh()
    {
        var o = _options?.CurrentValue.Claude ?? new ClaudeDisplayOptions();
        var now = _time.GetUtcNow();
        Rows = [.. _kvm.Current.Machines.Select(m => ClaudeRows.Build(m, _claude.View(m.Id, now, o.SameAccount), o, now, _time.LocalTimeZone))];
        Status = WidgetStatus.Ok;
    }

    public override void OnTap(Avalonia.Point position) => _overlay?.Show(new ClaudeUsageDetailViewModel(Rows));

    public override ValueTask DisposeAsync()
    {
        _claude.Changed -= OnChanged;
        _kvm.Changed -= OnKvmChanged;
        _tick.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>The detail overlay: each PC's active sessions (name, model, context, cost), data source and reading age.</summary>
public sealed class ClaudeUsageDetailViewModel : WidgetViewModel
{
    public ClaudeUsageDetailViewModel(IReadOnlyList<ClaudeRowViewModel> rows)
    {
        Rows = rows;
        Status = WidgetStatus.Ok;
    }

    public IReadOnlyList<ClaudeRowViewModel> Rows { get; }
}
