using System.Globalization;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Ui;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>An integration's header on the Integrations page (agent design 05): what it's doing, a pill, and a problem in plain words.</summary>
/// <summary>The status line relay's note of its last run (ddstatus-last.txt): when, whether the agent got it, and whether it had limits.</summary>
public sealed record RelayRun(DateTimeOffset At, bool Delivered, bool HadLimits)
{
    public static string MarkerPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDashboard", "KvmAgent", "ddstatus-last.txt");

    public static RelayRun? Parse(string? text)
    {
        var lines = text?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines is { Length: >= 3 } && DateTimeOffset.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? new RelayRun(at, lines[1] == "delivered", lines[2] == "limits") : null;
    }

    public static RelayRun? Read()
    {
        try { return File.Exists(MarkerPath) ? Parse(File.ReadAllText(MarkerPath)) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>"1 min ago · delivered · with limits".</summary>
    public string Describe(DateTimeOffset now) =>
        $"Last ran {AgentStatus.Ago(At, now)} · {(Delivered ? "delivered" : "the agent wasn't listening")} · {(HadLimits ? "with limits" : "no limits in it")}";
}

public sealed record IntegrationLine(string Subtitle, string Pill, StatusTone Tone, string? ProblemTitle = null, string? Problem = null);

/// <summary>Status first (Phase 8.6): computed from the settings and the collectors' state; no UI.</summary>
public static class IntegrationStatus
{
    public static IntegrationLine Slack(SlackSettings s, SlackSummaryDto? summary, string? problem, DateTimeOffset? lastAt, DateTimeOffset now)
    {
        if (!s.Enabled) return new("Off: the panel doesn't see this PC's Slack", "Off", StatusTone.Neutral);
        if (problem is not null)
            return new("Windows' notification store couldn't be opened", "Can't read", StatusTone.Bad,
                "Can't read Windows' notifications.",
                $"The store is locked, or its format changed after a Windows update. Slack still works; the panel just won't see it. ({problem})");
        var sub = "Reading the notifications Slack shows on this PC" + (lastAt is { } t ? $" · last one {AgentStatus.Ago(t, now)}" : " · none yet");
        if (s.Kinds.Count == 0) return new(sub, "Nothing chosen", StatusTone.Warn, "Nothing to tell the panel.", "Choose at least one kind of message below.");
        var pill = summary is null || summary.Unseen == 0 ? "Nothing unread"
            : $"{summary.Unseen} unread{(summary.UnseenMentionsAndDms > 0 ? $" · {summary.UnseenMentionsAndDms} DM or mention" : "")}";
        return new(sub, pill, summary?.UnseenMentionsAndDms > 0 ? StatusTone.Info : StatusTone.Ok);
    }

    public static IntegrationLine Claude(ClaudeSettings s, ClaudeUsageDto? usage, bool managedStatusLine, string? otlpProblem, bool relayInstalled, DateTimeOffset now,
        RelayRun? lastRun = null)
    {
        var mode = s.Mode ?? usage?.Mode;
        var how = mode is { } m && m is not (ClaudeMode.NotConnected) ? $"{ModeWords(m)}{(s.Mode is null ? " (detected)" : "")}" : null;
        var sessions = usage?.ActiveSessions.Count ?? 0;
        var parts = new List<string> { s.Connected ? "Connected" : "Not connected" };
        if (how is not null) parts.Add(how);
        if (sessions > 0) parts.Add($"{sessions} session{(sessions == 1 ? "" : "s")} running");
        var sub = string.Join(" · ", parts);

        if (managedStatusLine)
            return new(sub, "Managed", StatusTone.Warn, "Your organisation's settings set Claude Code's status line.",
                "The relay can't be added here, so session and week limits can't be read. The panel shows cost only (when the cost events can be sent).");
        if (!relayInstalled)
            return new(sub, s.Connected ? "Relay missing" : "Not connected", StatusTone.Warn, $"{ClaudeConnector.RelayFileName} isn't next to the agent.",
                "Install the agent again from the admin site's package; it carries the relay.");
        if (!s.Connected) return new(sub, "Not connected", StatusTone.Neutral);
        if (otlpProblem is not null)
            return new(sub, "Cost events off", StatusTone.Warn, "The agent can't receive cost events.", otlpProblem);
        if (mode == ClaudeMode.NotSignedIn) return new(sub, "Not signed in", StatusTone.Warn, "Claude Code isn't signed in on this PC.", "Run claude in a terminal and sign in.");
        if (usage?.Session is { } session)
        {
            var worst = Math.Max(session.UsedPercent, usage.Week?.UsedPercent ?? 0);
            var tone = worst >= 95 ? StatusTone.Bad : worst >= 80 ? StatusTone.Warn : StatusTone.Ok;
            return new(sub, $"Session {Pct(session.UsedPercent)}{(usage.Week is { } w ? $" · week {Pct(w.UsedPercent)}" : "")}", tone);
        }
        if (usage?.Spend is { } spend)
        {
            var text = $"${spend.UsedUsd.ToString("0.00", CultureInfo.InvariantCulture)}{(spend.LimitUsd is { } l ? $" of ${l.ToString("0", CultureInfo.InvariantCulture)}" : "")} {AgentStatus.PeriodWords(spend.Period)}{(spend.IsEstimate ? " (est.)" : "")}";
            if (mode == ClaudeMode.Subscription)
                return NoLimits(sub, lastRun, now, $"Meanwhile the panel shows this month's usage at API prices ({text}).");
            var over = spend.LimitUsd is { } lim && lim > 0 ? (double)(spend.UsedUsd / lim) * 100 : 0;
            return new(sub, text, over >= 95 ? StatusTone.Bad : over >= 80 ? StatusTone.Warn : StatusTone.Ok);
        }
        return new(sub, "No readings yet", StatusTone.Neutral, null,
            usage?.Status ?? "Start a Claude Code session on this PC; its usage shows here within a minute.");
    }

    /// <summary>Why a subscription shows no session and week limits, from the relay's note of its last run.</summary>
    private static IntegrationLine NoLimits(string sub, RelayRun? run, DateTimeOffset now, string meanwhile) => run switch
    {
        null => new(sub, "No limits yet", StatusTone.Warn, "Claude Code hasn't run the status line on this PC yet.",
            $"It runs in a terminal session (not VS Code or the desktop app) once Claude has replied, in sessions started after Connect. {meanwhile}"),
        { Delivered: false } => new(sub, "No limits yet", StatusTone.Warn, $"The status line ran {AgentStatus.Ago(run.At, now)}, but the agent wasn't listening.",
            $"It should arrive with the next reply. If it doesn't, restart the agent. {meanwhile}"),
        { HadLimits: false } => new(sub, "No limits yet", StatusTone.Warn, $"The status line ran {AgentStatus.Ago(run.At, now)}, without limits in it.",
            $"Claude Code adds session and week limits to the status line after the first reply in a session; older versions don't send them (update Claude Code). {meanwhile}"),
        _ => new(sub, "No limits yet", StatusTone.Warn, $"Limits came {AgentStatus.Ago(run.At, now)}; they show again with the next reply.", meanwhile),
    };

    /// <summary>The calendar's header (Phase 9): Outlook read or why not, and the next meeting.</summary>
    public static IntegrationLine Calendar(CalendarSettings s, CalendarDto? last, DateTimeOffset now)
    {
        if (!s.Enabled) return new("Off: the panel doesn't see this PC's meetings", "Off", StatusTone.Neutral);
        if (last is null) return new("Reading Outlook…", "Starting", StatusTone.Neutral);
        if (last.Status is { } problem)
            return new(problem, problem.Contains("running", StringComparison.Ordinal) ? "Outlook closed" : "Can't read", StatusTone.Warn,
                problem.Contains("running", StringComparison.Ordinal) ? "Outlook isn't running." : "Outlook didn't answer.",
                problem.Contains("running", StringComparison.Ordinal) ? "The agent reads classic Outlook while it's open (it never starts it). Open Outlook and the meetings show within 2 minutes." : problem);
        var today = last.Events.Count(e => !e.AllDay && e.Start.Date == now.Date);
        var next = last.Events.Where(e => !e.AllDay && e.End > now).OrderBy(e => e.Start).FirstOrDefault();
        var sub = $"Reading Outlook · {today} meeting{(today == 1 ? "" : "s")} today";
        if (next is null) return new(sub, "Nothing more today", StatusTone.Ok);
        var when = next.Start <= now ? "Now" : next.Start.Date == now.Date ? next.Start.ToString("t", CultureInfo.CurrentCulture) : $"Tomorrow {next.Start:t}";
        return new(sub, $"{when}{(s.ShowTitles && next.Title.Length > 0 ? $" · {(next.Title.Length > 28 ? next.Title[..27] + "…" : next.Title)}" : "")}", StatusTone.Info);
    }

    /// <summary>The budget is only shown against spend you pay per use.</summary>
    public static bool BudgetApplies(ClaudeMode? mode) => mode is ClaudeMode.ApiSpend or ClaudeMode.CloudSpend;

    public static string ModeWords(ClaudeMode mode) => mode switch
    {
        ClaudeMode.Subscription => "Claude subscription",
        ClaudeMode.GatewaySpend => "gateway spend limit",
        ClaudeMode.ApiSpend => "API key",
        ClaudeMode.CloudSpend => "Bedrock, Vertex or Foundry",
        ClaudeMode.NotSignedIn => "not signed in",
        _ => "not connected",
    };

    private static string Pct(double v) => v.ToString("0", CultureInfo.InvariantCulture) + "%";
}
