namespace DeskDashboard.Contracts;

// ---- Slack (plan/12-slack.md § Contracts) ------------------------------------------------------------------

public enum SlackKind { DirectMessage, Mention, Thread, Keyword, Other }

/// <summary>
/// One Slack notification from a PC. The PC decides what leaves it: <see cref="Preview"/> is null unless that PC has
/// previews on. <see cref="CanOpen"/>: the PC can open exactly this conversation (it has its deep link).
/// </summary>
public sealed record SlackNotificationDto(
    string Id,
    string Workspace,
    string Conversation,
    string Sender,
    string? Preview,
    SlackKind Kind,
    DateTimeOffset At,
    bool CanOpen)
{
    public const int MaxPreview = 120;

    public string? Validate() =>
        string.IsNullOrWhiteSpace(Id) || Id.Length > 64 ? "A Slack notification needs an id of at most 64 characters." :
        Workspace.Length > 80 || Conversation.Length > 80 || Sender.Length > 80 ? "Slack names are at most 80 characters." :
        Preview?.Length > MaxPreview ? $"Previews are at most {MaxPreview} characters." :
        null;

    public bool IsDirectOrMention => Kind is SlackKind.DirectMessage or SlackKind.Mention;
}

/// <summary>
/// A PC's Slack state: notifications unseen since Slack was last in front there. <see cref="Status"/> is null when
/// collecting works, otherwise why not ("Slack notifications are off", "Can't read Windows' notifications: …").
/// </summary>
public sealed record SlackSummaryDto(int Unseen, int UnseenMentionsAndDms, bool? DoNotDisturb = null, string? Status = null)
{
    public string? Validate() =>
        Unseen < 0 || UnseenMentionsAndDms < 0 || UnseenMentionsAndDms > Unseen ? "Bad Slack counts." :
        Status?.Length > 200 ? "The Slack status is at most 200 characters." : null;
}

// ---- Claude Code usage (plan/13-claude-code-usage.md § Contracts) ------------------------------------------

public enum ClaudeMode { Subscription, GatewaySpend, ApiSpend, CloudSpend, NotSignedIn, NotConnected }

/// <summary>A rolling limit window (5-hour session, 7-day week): % used and when it resets.</summary>
public sealed record UsageWindow(double UsedPercent, DateTimeOffset ResetsAt);

/// <summary>
/// Spend against a limit or budget. <see cref="LimitSource"/>: "gateway" (the gateway's own limit), "budget" (yours,
/// set on the PC) or "none". <see cref="Period"/>: e.g. "2026-11" or the gateway's period name.
/// </summary>
public sealed record SpendReading(decimal UsedUsd, decimal? LimitUsd, string Period, bool IsEstimate, string LimitSource,
    DateTimeOffset? ResetsAt = null, decimal? TodayUsd = null);

/// <summary>An active Claude Code session. <see cref="SessionKey"/> is a hash of the session id, never the id itself.</summary>
public sealed record ClaudeSessionDto(string SessionKey, string? Name, string Model, double? ContextPercent, decimal? CostUsd,
    DateTimeOffset LastActivity);

/// <summary>A PC's Claude Code usage. <see cref="Sources"/>: what it came from, e.g. "statusline+otel".</summary>
public sealed record ClaudeUsageDto(
    ClaudeMode Mode,
    string? Platform,
    DateTimeOffset AsOf,
    UsageWindow? Session,
    UsageWindow? Week,
    SpendReading? Spend,
    IReadOnlyList<ClaudeSessionDto> ActiveSessions,
    string Sources,
    string? Status = null)
{
    public const int MaxSessions = 20;

    public string? Validate()
    {
        if (ActiveSessions.Count > MaxSessions) return $"At most {MaxSessions} sessions.";
        foreach (var w in new[] { Session, Week })
            if (w is { UsedPercent: < 0 or > 1000 }) return "A usage window's percentage is out of range.";
        if (Spend is { UsedUsd: < 0 }) return "Spend can't be negative.";
        if (Sources.Length > 64 || Platform?.Length > 32 || Status?.Length > 200) return "Text fields too long.";
        return ActiveSessions.Any(s => s.SessionKey.Length is 0 or > 32 || s.Model.Length > 64 || s.Name?.Length > 80)
            ? "A session has a bad key, model or name." : null;
    }
}
