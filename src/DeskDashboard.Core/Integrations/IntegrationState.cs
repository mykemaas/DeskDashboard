using System.Collections.Concurrent;
using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Integrations;

/// <summary>Display-only settings for Slack and Claude Code on the panel (the admin site's Integrations page).</summary>
public sealed class IntegrationOptions
{
    public const string SectionName = "Integrations";

    public SlackDisplayOptions Slack { get; set; } = new();
    public ClaudeDisplayOptions Claude { get; set; } = new();
}

public sealed class SlackDisplayOptions
{
    /// <summary>The arrival banner (badges always count).</summary>
    public bool Banners { get; set; } = true;

    /// <summary>Banners only for direct messages (mentions still count on the badge).</summary>
    public bool DmsOnly { get; set; }

    public int BannerSeconds { get; set; } = 6;

    /// <summary>
    /// The banner's quiet rules (plan/12-slack.md § Quiet rules): only DMs and mentions (or DMs only), never while a
    /// context panel is showing (it would cover the meeting buttons), not in night mode or while the screen is off
    /// (<paramref name="quiet"/>; badges still update), and not when banners are off.
    /// </summary>
    public bool ShouldBanner(SlackItem item, bool contextPanelShown, bool quiet = false) =>
        Banners && !contextPanelShown && !quiet && item.Notification.IsDirectOrMention &&
        (!DmsOnly || item.Notification.Kind == SlackKind.DirectMessage);
}

public sealed class ClaudeDisplayOptions
{
    /// <summary>Home and Work use the same Claude account: show one pair of limit meters, the newest reading.</summary>
    public bool SameAccount { get; set; }

    public int WarnPercent { get; set; } = 75;
    public int DangerPercent { get; set; } = 90;
}

/// <summary>A Slack notification the Pi holds, with the PC it came from and whether it's been seen on the panel.</summary>
public sealed record SlackItem(string MachineId, SlackNotificationDto Notification, bool Seen);

/// <summary>
/// Slack notifications from each PC (plan/12-slack.md): the latest <see cref="MaxPerMachine"/> per PC and each PC's
/// unseen counts, **in memory only** (never written to the SD card; gone after a restart).
/// </summary>
public sealed class SlackState(ILogger<SlackState>? logger = null)
{
    public const int MaxPerMachine = 50;

    private readonly object _gate = new();
    private readonly Dictionary<string, List<SlackItem>> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SlackSummaryDto> _summaries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>A PC's counts or items changed (machine id). Any thread.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>A new notification arrived (for the banner). Any thread.</summary>
    public event EventHandler<SlackItem>? Arrived;

    public SlackSummaryDto Summary(string machineId) => _summaries.GetValueOrDefault(machineId) ?? new SlackSummaryDto(0, 0);

    /// <summary>Every PC's items, newest first.</summary>
    public IReadOnlyList<SlackItem> Feed()
    {
        lock (_gate) return [.. _items.Values.SelectMany(l => l).OrderByDescending(i => i.Notification.At)];
    }

    public SlackItem? Find(string machineId, string id)
    {
        lock (_gate) return _items.GetValueOrDefault(machineId)?.FirstOrDefault(i => i.Notification.Id == id);
    }

    public string? Add(string machineId, SlackNotificationDto n)
    {
        if (n.Validate() is { } problem) return problem;
        SlackItem item;
        var replaced = false;
        lock (_gate)
        {
            var list = _items.TryGetValue(machineId, out var l) ? l : _items[machineId] = [];
            var existing = list.FindIndex(i => i.Notification.Id == n.Id);
            if (existing >= 0)
            {
                // Resent after a reconnect (no banner), or after the PC changed what it shares (previews): keep the newer copy.
                if (list[existing].Notification == n) return null;
                list[existing] = list[existing] with { Notification = n };
                item = list[existing];
                replaced = true;
            }
            else
            {
                item = new SlackItem(machineId, n, Seen: false);
                list.Add(item);
            }
            list.Sort((a, b) => a.Notification.At.CompareTo(b.Notification.At));
            if (list.Count > MaxPerMachine) list.RemoveRange(0, list.Count - MaxPerMachine);
        }
        // Only fresh ones get a banner: an agent reconnecting resends its recent history.
        if (!replaced && DateTimeOffset.UtcNow - n.At < TimeSpan.FromMinutes(2)) Arrived?.Invoke(this, item);
        Changed?.Invoke(this, machineId);
        return null;
    }

    public string? SetSummary(string machineId, SlackSummaryDto summary)
    {
        if (summary.Validate() is { } problem) return problem;
        if (Summary(machineId) == summary) return null;
        _summaries[machineId] = summary;
        if (summary.Unseen == 0) MarkSeenLocally(machineId);
        Changed?.Invoke(this, machineId);
        return null;
    }

    /// <summary>The panel's feed was opened: everything shown is seen (the PCs are told separately).</summary>
    public void MarkAllSeen()
    {
        string[] machines;
        lock (_gate) machines = [.. _items.Keys];
        foreach (var m in machines) MarkSeenLocally(m);
        foreach (var m in _summaries.Keys.ToList()) _summaries[m] = _summaries[m] with { Unseen = 0, UnseenMentionsAndDms = 0 };
        foreach (var m in machines.Union(_summaries.Keys, StringComparer.OrdinalIgnoreCase)) Changed?.Invoke(this, m);
    }

    private void MarkSeenLocally(string machineId)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(machineId, out var list)) return;
            for (var i = 0; i < list.Count; i++) list[i] = list[i] with { Seen = true };
        }
    }
}

/// <summary>A usage window as the panel shows it: after its reset time it reads 0 %, muted, until a new reading.</summary>
public sealed record WindowView(double UsedPercent, DateTimeOffset ResetsAt, bool Muted);

/// <summary>What the panel shows for one PC's Claude Code usage, after resets and the "same account" merge.</summary>
public sealed record ClaudeUsageView(string MachineId, ClaudeUsageDto Usage, WindowView? Session, WindowView? Week, TimeSpan Age);

/// <summary>
/// Each PC's latest Claude Code usage (plan/13-claude-code-usage.md § Freshness and resets). A window whose reset time
/// has passed shows as reset (0 %, muted); with <see cref="ClaudeDisplayOptions.SameAccount"/> both PCs show the newest
/// limit reading either of them has.
/// </summary>
public sealed class ClaudeUsageState(ILogger<ClaudeUsageState>? logger = null)
{
    private readonly ConcurrentDictionary<string, ClaudeUsageDto> _usage = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public event EventHandler<string>? Changed;

    public ClaudeUsageDto? Get(string machineId) => _usage.GetValueOrDefault(machineId);

    public string? Set(string machineId, ClaudeUsageDto usage)
    {
        if (usage.Validate() is { } problem) return problem;
        var before = Get(machineId);
        _usage[machineId] = usage;
        if (before?.Mode != usage.Mode) _logger.LogInformation("{Machine}: Claude Code {Mode}", machineId, usage.Mode);
        Changed?.Invoke(this, machineId);
        return null;
    }

    public ClaudeUsageView? View(string machineId, DateTimeOffset now, bool sameAccount)
    {
        if (Get(machineId) is not { } u) return null;
        var source = u;
        if (sameAccount && u.Mode is ClaudeMode.Subscription)
        {
            source = _usage.Values.Where(x => x.Mode is ClaudeMode.Subscription && (x.Session ?? x.Week) is not null)
                .OrderByDescending(x => x.AsOf).FirstOrDefault() ?? u;
        }
        return new ClaudeUsageView(machineId, u, Window(source.Session, now), Window(source.Week, now), now - u.AsOf);
    }

    public static WindowView? Window(UsageWindow? w, DateTimeOffset now) =>
        w is null ? null : w.ResetsAt <= now ? new WindowView(0, w.ResetsAt, Muted: true) : new WindowView(w.UsedPercent, w.ResetsAt, Muted: false);
}
