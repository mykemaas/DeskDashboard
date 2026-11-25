using System.Globalization;
using DeskDashboard.Contracts;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>How the tray icon looks (agent design 01 § A).</summary>
public enum TrayLook { Selected, Other, Switching, Unknown, Offline }

/// <summary>One PC as the flyout and Overview show it.</summary>
public sealed record PcStatus(string Id, string Name, bool IsThisPc, bool HasKeyboard, string State, StatusTone Tone, string Detail);

public enum StatusTone { Ok, Info, Warn, Bad, Neutral }

/// <summary>
/// Everything the tray, flyout and Overview show, computed in one place from the agent's state (Phase 8.2), so the
/// views only bind. Built by <see cref="From"/>; nothing here talks to Windows or the Pi.
/// </summary>
public sealed record AgentStatus(
    string ThisPcName,
    string OtherPcName,
    bool Reachable,
    TrayLook Tray,
    string Tooltip,
    string Headline,
    string Connection,
    PcStatus ThisPc,
    PcStatus? OtherPc,
    bool CanSwitch,
    string PanelLine,
    string SlackLine,
    string ClaudeLine,
    AudioStateDto? Audio,
    string Hotkey)
{
    public static AgentStatus From(
        string machineId,
        string? displayName,
        KvmStateDto? kvm,
        bool reachable,
        bool hubConnected,
        DateTimeOffset? lastContact,
        AudioStateDto? audio,
        PanelProfileDto? activeProfile,
        SlackSummaryDto? slack,
        ClaudeUsageDto? claude,
        string hotkey,
        DateTimeOffset now)
    {
        var me = kvm?.Machines.FirstOrDefault(m => Same(m.Id, machineId));
        var other = kvm?.Machines.FirstOrDefault(m => !Same(m.Id, machineId));
        var thisName = me?.DisplayName is { Length: > 0 } n ? n : displayName is { Length: > 0 } d ? d : machineId;
        var otherName = other?.DisplayName ?? "the other PC";
        var known = kvm is not null && kvm.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred && kvm.SelectedMachineId is not null;
        var mine = known && Same(kvm!.SelectedMachineId!, machineId);

        var tray = !reachable || kvm is null ? TrayLook.Offline
            : kvm.SwitchingTo is not null ? TrayLook.Switching
            : !known ? TrayLook.Unknown
            : mine ? TrayLook.Selected : TrayLook.Other;

        var holder = kvm?.Machines.FirstOrDefault(m => Same(m.Id, kvm.SelectedMachineId ?? ""))?.DisplayName;
        var headline = tray switch
        {
            TrayLook.Offline => "Can't reach the panel",
            TrayLook.Switching => $"Switching to {kvm!.Machines.FirstOrDefault(m => Same(m.Id, kvm.SwitchingTo!))?.DisplayName ?? kvm.SwitchingTo}…",
            TrayLook.Unknown => "The panel can't tell which PC has the keyboard",
            TrayLook.Selected => $"{thisName} (this PC) has the keyboard",
            _ => $"{holder ?? otherName} has the keyboard",
        };
        var connection = hubConnected ? $"Connected{Since(lastContact, now, " · last heard ")}"
            : reachable ? "Reports are getting through (no live connection)"
            : lastContact is { } t ? $"Can't reach the panel since {t.ToLocalTime():t}" : "Connecting to the panel…";

        var thisPc = new PcStatus(machineId, thisName, true, mine,
            !reachable ? "Last known" : mine ? "Has the keyboard" : "Here",
            !reachable ? StatusTone.Neutral : mine ? StatusTone.Ok : StatusTone.Info,
            me?.LastReportAt is { } r ? $"Last report {Ago(r, now)}" : "No report yet");
        PcStatus? otherPc = other is null ? null : new PcStatus(other.Id, otherName, false,
            known && Same(kvm!.SelectedMachineId!, other.Id),
            !reachable ? "Unknown" : Power(other.Power),
            !reachable ? StatusTone.Neutral : other.Power switch
            {
                MachinePowerState.Awake => StatusTone.Ok,
                MachinePowerState.Offline => StatusTone.Neutral,
                _ => StatusTone.Info,
            },
            !reachable ? "The panel can't be asked" : other.AgentVersion is { } v ? $"Agent {v}" : "No agent connected");

        var panel = activeProfile is null ? "Nothing right now" : $"{activeProfile.Name} · {activeProfile.AllButtons.Count()} buttons";
        var slackLine = slack is null ? "—" : slack.Status ?? (slack.Unseen == 0 ? "Nothing unread"
            : $"{slack.Unseen} unread{(slack.UnseenMentionsAndDms > 0 ? $" ({slack.UnseenMentionsAndDms} DM or mention)" : "")}");
        var claudeLine = claude is null ? "—" : claude.Session is { } s
            ? $"Session {s.UsedPercent.ToString("0", CultureInfo.InvariantCulture)}% · resets {s.ResetsAt.ToLocalTime():t}"
            : claude.Spend is { } sp ? $"${sp.UsedUsd:0.00}{(sp.LimitUsd is { } l ? $" of ${l:0}" : "")} {PeriodWords(sp.Period)}{(sp.IsEstimate ? " (est.)" : "")}"
            : claude.Status ?? "No readings yet";

        return new AgentStatus(thisName, otherName, reachable, tray,
            Truncate($"DeskDashboard: {headline}{(reachable ? "" : "")}", 127), headline, connection, thisPc, otherPc,
            CanSwitch: reachable && kvm is not null && kvm.SwitchingTo is null && other is not null,
            panel, slackLine, claudeLine, audio, hotkey);
    }

    /// <summary>"2026-11" or "month" → "this month"; "day" → "today"; anything else as "this …".</summary>
    public static string PeriodWords(string period) =>
        period is "month" || System.Text.RegularExpressions.Regex.IsMatch(period, @"^\d{4}-\d{2}$") ? "this month"
        : period is "day" ? "today" : $"this {period}";

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Power(MachinePowerState p) => p switch
    {
        MachinePowerState.Awake => "Awake",
        MachinePowerState.DisplayOff => "Display off",
        MachinePowerState.Asleep => "Asleep",
        _ => "Offline",
    };

    /// <summary>"4 s ago", "3 min ago", "2 h ago".</summary>
    public static string Ago(DateTimeOffset t, DateTimeOffset now)
    {
        var d = now - t;
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return d.TotalSeconds < 60 ? $"{(int)d.TotalSeconds} s ago" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} min ago" : $"{(int)d.TotalHours} h ago";
    }

    private static string Since(DateTimeOffset? t, DateTimeOffset now, string prefix) => t is { } v ? prefix + Ago(v, now) : "";

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>
/// Tells one click from a double click on the tray icon (Avalonia's TrayIcon only reports clicks): a click starts a
/// wait of the system double-click time; a second click inside it is a double click, otherwise the wait ends in a
/// single click. Single → flyout; double → window (agent design decision 4).
/// </summary>
public sealed class ClickSorter(TimeSpan doubleClickTime, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private ITimer? _pending;

    public event EventHandler? Single;
    public event EventHandler? Double;

    public void Click()
    {
        if (_pending is not null)
        {
            _pending.Dispose();
            _pending = null;
            Double?.Invoke(this, EventArgs.Empty);
            return;
        }
        _pending = _time.CreateTimer(_ =>
        {
            _pending?.Dispose();
            _pending = null;
            Single?.Invoke(this, EventArgs.Empty);
        }, null, doubleClickTime, Timeout.InfiniteTimeSpan);
    }
}
