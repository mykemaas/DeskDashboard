using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using DeskDashboard.Core.Integrations;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Widgets.Kvm;

/// <summary>The KVM widget has no per-instance options: the machines come from the <c>Kvm</c> settings.</summary>
public sealed class KvmWidgetOptions;

/// <summary>
/// A pill on a KVM button (plan/design/02-components.md § KVM button badges): Slack's unseen count (accent when a DM or
/// mention is among them, grey otherwise) or Claude Code's session % at 90 % or more (danger). On a filled (selected)
/// button the accent badge flips to ink with accent text.
/// </summary>
public sealed record KvmBadge(string IconKey, string Text, bool Strong, bool Danger, bool OnFilled = false, bool Home = true)
{
    public bool Quiet => !Strong && !Danger;
}

/// <summary>What one KVM button shows (plan/design/02-components.md § KVM button). Pure data, built by <see cref="KvmButtonState.From"/>.</summary>
public sealed record KvmButtonState(
    string Id,
    string Name,
    bool HomeAccent,
    bool Selected,
    bool Inferred,
    bool Switching,
    bool Warn,
    bool Offline,
    string StateLine,
    string DotKey,
    bool ShowKeyboard,
    bool ShowMouse,
    IReadOnlyList<KvmBadge>? Badges = null)
{
    public IReadOnlyList<KvmBadge> BadgeList => Badges ?? [];
    public bool HasBadges => Badges is { Count: > 0 };
    public bool ShowRefresh => Switching;
    public bool ShowAlert => Warn && !Switching;

    /// <param name="unconfirmedId">The PC a switch to was just tried without confirmation (until the state settles).</param>
    public static KvmButtonState From(KvmStateDto s, MachineStateDto m, string? unconfirmedId, IReadOnlyList<KvmBadge>? badges = null)
    {
        var isSelected = Same(s.SelectedMachineId, m.Id);
        var switching = Same(s.SwitchingTo, m.Id);
        var unconfirmed = !switching && Same(unconfirmedId, m.Id);
        var neverSeen = m.LastReportAt is null && m.AgentVersion is null;

        // "Fill means confirmed": only a confirmed, inferred or ambiguous selection is filled.
        var filled = isSelected && !switching && s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred or SelectionConfidence.Ambiguous;
        var warn = unconfirmed || (isSelected && s.Confidence is SelectionConfidence.Ambiguous or SelectionConfidence.Unknown);

        var line =
            switching ? "Switching…" :
            unconfirmed ? "Not confirmed · tap to retry" :
            isSelected && s.Confidence == SelectionConfidence.Ambiguous ? "Both PCs report the keyboard" :
            isSelected && s.Confidence == SelectionConfidence.Unknown ? "Last known · not confirmed" :
            isSelected && s.Confidence == SelectionConfidence.Inferred ? "Selected? · Asleep or off" :
            isSelected ? $"Selected · {PowerWord(m.Power)}" :
            neverSeen ? "No agent" :
            PowerWord(m.Power);

        var home = m.Port != 2 && !Same(m.Id, "work");
        return new KvmButtonState(
            m.Id,
            m.DisplayName.ToUpperInvariant(),
            HomeAccent: home,
            Selected: filled,
            Inferred: filled && s.Confidence == SelectionConfidence.Inferred,
            Switching: switching,
            Warn: warn,
            Offline: !filled && !switching && !m.Online,
            line,
            filled ? (home ? "HomeInkBrush" : "WorkInkBrush") : PowerDotKey(m.Power),
            // With a badge, the keyboard and mouse glyphs make room (design/02 § KVM button badges).
            ShowKeyboard: filled && s.Confidence == SelectionConfidence.Confirmed && m.KeyboardPresent && badges is not { Count: > 0 },
            ShowMouse: filled && s.Confidence == SelectionConfidence.Confirmed && m.MousePresent && badges is not { Count: > 0 },
            badges is { Count: > 0 } ? [.. badges.Take(2).Select(b => b with { OnFilled = filled, Home = home })] : null);
    }

    internal static string PowerWord(MachinePowerState p) => p switch
    {
        MachinePowerState.Awake => "Awake",
        MachinePowerState.DisplayOff => "Display off",
        MachinePowerState.Asleep => "Asleep",
        _ => "Offline",
    };

    internal static string PowerDotKey(MachinePowerState p) => p switch
    {
        MachinePowerState.Awake => "OkBrush",
        MachinePowerState.DisplayOff => "WarnBrush",
        MachinePowerState.Asleep => "InfoBrush",
        _ => "Text3Brush",
    };

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Two big buttons, one per PC (plan/04-widgets.md § KVM). Tap the other PC to switch (closed loop through
/// <see cref="IKvmSwitch"/>); tapping the selected PC does nothing. Long-press opens the diagnostics overlay.
/// </summary>
public sealed partial class KvmWidgetViewModel : WidgetViewModel
{
    /// <summary>The gap between the two buttons, in px (design/02: 142 px each with a 12 px gap).</summary>
    public const double Gap = 12;

    private readonly IKvmState _state;
    private readonly IKvmSwitch? _switch;
    private readonly IOverlayService? _overlay;
    private readonly TimeProvider _time;
    private string? _unconfirmedId;

    public KvmWidgetViewModel(KvmWidgetOptions options, IKvmState state, IKvmSwitch? kvmSwitch = null, IOverlayService? overlay = null, TimeProvider? time = null,
        SlackState? slack = null, ClaudeUsageState? claude = null, IOptionsMonitor<IntegrationOptions>? integrations = null)
    {
        _state = state;
        _switch = kvmSwitch;
        _overlay = overlay;
        _time = time ?? TimeProvider.System;
        _slack = slack;
        _claude = claude;
        _integrations = integrations;
        _state.Changed += OnChanged;
        if (_slack is not null) _slack.Changed += OnBadgeSourceChanged;
        if (_claude is not null) _claude.Changed += OnBadgeSourceChanged;
        Refresh(_state.Current);
    }

    private readonly SlackState? _slack;
    private readonly ClaudeUsageState? _claude;
    private readonly IOptionsMonitor<IntegrationOptions>? _integrations;

    private void OnBadgeSourceChanged(object? sender, string machineId) => OnUi(() => Refresh(_state.Current));

    /// <summary>The Slack and Claude Code badges for one PC.</summary>
    internal IReadOnlyList<KvmBadge> BadgesFor(string machineId)
    {
        var list = new List<KvmBadge>();
        if (_slack?.Summary(machineId) is { Unseen: > 0 } s)
            list.Add(new KvmBadge("IconHash", s.Unseen > 99 ? "99+" : s.Unseen.ToString(System.Globalization.CultureInfo.InvariantCulture), Strong: s.UnseenMentionsAndDms > 0, Danger: false));
        var danger = _integrations?.CurrentValue.Claude.DangerPercent ?? 90;
        if (_claude?.View(machineId, _time.GetUtcNow(), _integrations?.CurrentValue.Claude.SameAccount ?? false) is { Session: { Muted: false } w } && w.UsedPercent >= danger)
            list.Add(new KvmBadge("IconGauge", $"{w.UsedPercent:0}%", Strong: false, Danger: true));
        return list;
    }

    [ObservableProperty]
    public partial IReadOnlyList<KvmButtonState> Buttons { get; private set; } = [];

    /// <summary>The view's height, set by the view, to tell which button a tap landed on.</summary>
    public double ViewHeight { get; set; }

    /// <summary>The most recent switch request (for tests and the diagnostics overlay).</summary>
    public Task<SwitchResult>? LastSwitch { get; private set; }

    public override void OnTap(Point position)
    {
        var index = ButtonAt(position.Y);
        if (index is not { } i || i >= Buttons.Count) return;
        Select(Buttons[i].Id);
    }

    public override void OnLongPress(Point position) =>
        _overlay?.Show(new KvmDiagnosticsViewModel(_state, _switch, _time));

    /// <summary>Switches to <paramref name="machineId"/> unless it's already the confirmed selection.</summary>
    public void Select(string machineId)
    {
        if (_switch is null) return;
        var s = _state.Current;
        if (string.Equals(s.SelectedMachineId, machineId, StringComparison.OrdinalIgnoreCase) &&
            s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred) return;
        if (s.SwitchingTo is not null) return;

        _unconfirmedId = null;
        LastSwitch = _switch.SelectAsync(machineId, "panel");
        _ = LastSwitch.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result.Outcome == SwitchOutcome.Unconfirmed)
                OnUi(() => { _unconfirmedId = machineId; Refresh(_state.Current); });
        }, TaskScheduler.Default);
    }

    /// <summary>0 for the top button, 1 for the bottom, null for the gap.</summary>
    internal int? ButtonAt(double y)
    {
        if (Buttons.Count < 2 || ViewHeight <= 0) return Buttons.Count == 1 ? 0 : null;
        var each = (ViewHeight - Gap * (Buttons.Count - 1)) / Buttons.Count;
        for (var i = 0; i < Buttons.Count; i++)
        {
            var top = i * (each + Gap);
            if (y >= top && y <= top + each) return i;
        }
        return null;
    }

    private void OnChanged(object? sender, KvmStateDto s) => OnUi(() =>
    {
        // A later report that settles the selection clears "not confirmed" (design/02 state diagram).
        if (s.Confidence == SelectionConfidence.Confirmed && s.SwitchingTo is null) _unconfirmedId = null;
        Refresh(s);
    });

    internal void Refresh(KvmStateDto s)
    {
        if (s.Machines.Count == 0)
        {
            ErrorTitle = "KVM not set up";
            SetError("No PCs are configured. Add them on the admin site's KVM page.");
            return;
        }
        Buttons = s.Machines.Select(m => KvmButtonState.From(s, m, _unconfirmedId, BadgesFor(m.Id))).ToList();
        LastUpdated = s.AsOf;
        ErrorMessage = null;
        Status = WidgetStatus.Ok;
    }

    public override ValueTask DisposeAsync()
    {
        _state.Changed -= OnChanged;
        if (_slack is not null) _slack.Changed -= OnBadgeSourceChanged;
        if (_claude is not null) _claude.Changed -= OnBadgeSourceChanged;
        return base.DisposeAsync();
    }
}
