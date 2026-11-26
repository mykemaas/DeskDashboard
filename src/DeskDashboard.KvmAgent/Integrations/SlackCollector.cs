using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Web;
using System.Xml.Linq;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Panels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>A Slack toast as Windows stored it: its row order, the toast XML and its arrival time.</summary>
public sealed record RawToast(long Order, string Xml, DateTimeOffset At);

/// <summary>Where Slack's toasts come from; a seam so the collector can be tested.</summary>
public interface ISlackToastSource
{
    /// <summary>Slack toasts with <see cref="RawToast.Order"/> greater than <paramref name="afterOrder"/>, oldest first.</summary>
    IReadOnlyList<RawToast> ReadAfter(long afterOrder, int limit);

    /// <summary>The newest toast's order (0 if none).</summary>
    long LatestOrder();
}

/// <summary>
/// Windows' notification database (<c>%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db</c>), opened
/// read-only (plan/phases/phase-5b-slack-claude.md § Decisions). The format is undocumented: any change shows up as an
/// exception, which the collector reports as its status rather than failing silently.
/// </summary>
public sealed class WpnDatabaseSource(string? path = null) : ISlackToastSource
{
    /// <summary>Slack's app ids: the Microsoft Store package and the classic installer. Not Phone Link's mirrored Slack.</summary>
    private const string SlackHandlers = "(h.PrimaryId LIKE 'com.tinyspeck.slackdesktop%' OR h.PrimaryId LIKE 'com.squirrel.slack.slack%')";

    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    public IReadOnlyList<RawToast> ReadAfter(long afterOrder, int limit)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT n.[Order], n.Payload, n.ArrivalTime FROM Notification n JOIN NotificationHandler h ON n.HandlerId = h.RecordId
            WHERE n.Type = 'toast' AND n.[Order] > $after AND {SlackHandlers} ORDER BY n.[Order] LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$after", afterOrder);
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<RawToast>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var payload = r.GetValue(1) switch { byte[] b => System.Text.Encoding.UTF8.GetString(b), string s => s, _ => "" };
            var at = r.IsDBNull(2) ? DateTimeOffset.Now : DateTimeOffset.FromFileTime(r.GetInt64(2));
            list.Add(new RawToast(r.GetInt64(0), payload, at));
        }
        return list;
    }

    public long LatestOrder()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT IFNULL(MAX(n.[Order]), 0) FROM Notification n JOIN NotificationHandler h ON n.HandlerId = h.RecordId WHERE {SlackHandlers}";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}

/// <summary>What a Slack toast says, before the PC decides what to send.</summary>
public sealed record ParsedToast(string Workspace, string Conversation, string Sender, string Text, SlackKind Kind, string? DeepLink);

/// <summary>
/// Reads Slack's toast XML (shapes checked on Home, 2026-11-25): <c>launch</c> =
/// <c>slack://channel?id=&lt;conv&gt;&amp;message=…&amp;team=…</c>; <c>header/@title</c> = workspace; first text =
/// sender (DM, <c>D…</c>) or <c>#channel</c>; second text = the message, or <c>Sender: message</c> in channels.
/// </summary>
public static partial class SlackToastParser
{
    public static ParsedToast? Parse(string xml)
    {
        XElement toast;
        try { toast = XElement.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
        var texts = toast.Descendants("text").Select(t => t.Value.Trim()).ToList();
        if (texts.Count == 0) return null;
        var launch = toast.Attribute("launch")?.Value;
        string? convId = null;
        var thread = false;
        if (launch is not null && Uri.TryCreate(launch, UriKind.Absolute, out var uri) && uri.Scheme == "slack")
        {
            var q = HttpUtility.ParseQueryString(uri.Query);
            convId = q["id"];
            thread = q["thread_ts"] is not null;
        }
        else
        {
            launch = null;
        }
        var workspace = toast.Element("header")?.Attribute("title")?.Value ?? "";
        var first = texts[0];
        var body = texts.Count > 1 ? string.Join(" ", texts.Skip(1)) : "";
        var isChannel = first.StartsWith('#') || convId?.StartsWith('C') == true;
        string sender, conversation;
        if (isChannel)
        {
            conversation = first;
            var m = SenderPrefix().Match(body);
            sender = m.Success ? m.Groups[1].Value : "";
            if (m.Success) body = body[m.Length..];
        }
        else
        {
            sender = first;
            conversation = convId?.StartsWith('G') == true ? "Group message" : "Direct message";
        }
        var kind =
            thread || first.Contains("thread", StringComparison.OrdinalIgnoreCase) ? SlackKind.Thread :
            !isChannel ? SlackKind.DirectMessage :
            body.Contains('@') ? SlackKind.Mention :
            SlackKind.Keyword;
        return new ParsedToast(workspace, conversation, sender, body, kind, launch);
    }

    [GeneratedRegex(@"^([^:\n]{1,60}): ")]
    private static partial Regex SenderPrefix();
}

/// <summary>
/// Slack notifications on this PC (plan/12-slack.md, source A): polls Windows' notification database every
/// <see cref="PollInterval"/> for new Slack toasts and tells the Pi about the kinds you chose (the text only if previews
/// are on). Counts what arrived since Slack was last in front here; that, or the panel's feed opening, resets it.
/// </summary>
public sealed class SlackCollector : IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private const int Recent = 10;

    private readonly IntegrationSettingsStore _settings;
    private readonly ISlackToastSource _source;
    private readonly IWindowSystem _windows;
    private readonly Func<string, object, Task> _push;
    private readonly Func<string, bool> _openUrl;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    /// <summary>The last few toasts as read, so a settings change (previews, kinds) can resend them as they now should be.</summary>
    private readonly List<(RawToast Raw, ParsedToast Parsed)> _recent = [];
    private ITimer? _timer;
    private long _lastOrder = -1;
    private int _unseen;
    private int _unseenImportant;
    private string? _status;
    private SlackSummaryDto? _lastSummary;

    public SlackCollector(IntegrationSettingsStore settings, ISlackToastSource source, IWindowSystem windows,
        Func<string, object, Task> push, Func<string, bool>? openUrl = null, ILogger? logger = null, TimeProvider? time = null)
    {
        _settings = settings;
        _source = source;
        _windows = windows;
        _push = push;
        _openUrl = openUrl ?? OpenWithShell;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        // Previews or kinds changed: resend the recent ones (the Pi replaces what it has), and the summary.
        _settings.Changed += (_, _) => _ = PublishAllAsync();
    }

    public SlackSummaryDto Summary
    {
        get
        {
            lock (_gate)
            {
                var status = !_settings.Current.Slack.Enabled ? "Slack notifications are off on this PC." : _status;
                return new SlackSummaryDto(_unseen, _unseenImportant, null, status);
            }
        }
    }

    public void Start() => _timer = _time.CreateTimer(_ => _ = PollAsync(), null, TimeSpan.Zero, PollInterval);

    /// <summary>When the newest Slack notification Windows stored arrived (the Integrations page: "last one 3 min ago").</summary>
    public DateTimeOffset? LastNotificationAt { get; private set; }

    /// <summary>Why the notifications can't be read right now, or null.</summary>
    public string? Problem { get { lock (_gate) return _status; } }

    private void Seen(RawToast t)
    {
        if (SlackToastParser.Parse(t.Xml) is not null && (LastNotificationAt is null || t.At > LastNotificationAt)) LastNotificationAt = t.At;
    }

    /// <summary>One poll: new toasts, and "is Slack in front" (which clears the count). Safe from any thread.</summary>
    public async Task PollAsync()
    {
        var settings = _settings.Current.Slack;
        if (!settings.Enabled)
        {
            await PushSummaryAsync();
            return;
        }
        List<SlackNotificationDto> fresh = [];
        try
        {
            if (_lastOrder < 0)
            {
                // Start after what's already there: old toasts aren't news. Keep the last few for the feed, though.
                _lastOrder = _source.LatestOrder();
                foreach (var t in _source.ReadAfter(Math.Max(0, _lastOrder - 200), 200).TakeLast(Recent))
                {
                    Remember(t, settings);
                    Seen(t);
                }
            }
            foreach (var t in _source.ReadAfter(_lastOrder, 50))
            {
                _lastOrder = t.Order;
                Seen(t);
                if (Remember(t, settings) is { } dto) fresh.Add(dto);
            }
            lock (_gate) _status = null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                if (_status is null) _logger.LogWarning("Can't read Windows' notification database: {Error}", ex.Message);
                _status = $"Can't read Windows' notifications: {ex.Message}";
            }
        }

        foreach (var n in fresh)
        {
            lock (_gate)
            {
                _unseen++;
                if (n.IsDirectOrMention) _unseenImportant++;
            }
            await _push(nameof(IAgentHub.SlackNotification), n);
        }
        if (SlackInFront()) ClearUnseen();
        await PushSummaryAsync();
    }

    /// <summary>Parses and keeps a toast; returns the notification if its kind is one you chose.</summary>
    private SlackNotificationDto? Remember(RawToast t, SlackSettings settings)
    {
        if (SlackToastParser.Parse(t.Xml) is not { } p) return null;
        lock (_gate)
        {
            _recent.Add((t, p));
            if (_recent.Count > Recent) _recent.RemoveAt(0);
        }
        return Build(t, p, settings);
    }

    /// <summary>
    /// What the Pi gets for a toast under the current settings, or null if its kind isn't wanted. With previews on, a
    /// toast without text (Slack itself set to hide message text) gets an empty preview, so the panel can say so.
    /// </summary>
    private static SlackNotificationDto? Build(RawToast t, ParsedToast p, SlackSettings settings)
    {
        if (!settings.Kinds.Contains(p.Kind)) return null;
        var preview = settings.ShowPreview ? Clip(p.Text, SlackNotificationDto.MaxPreview) : null;
        return new SlackNotificationDto(t.Order.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Clip(p.Workspace, 80), Clip(p.Conversation, 80), Clip(p.Sender, 80), preview, p.Kind, t.At, p.DeepLink is not null);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private bool SlackInFront()
    {
        try
        {
            var (_, fg) = _windows.Scan();
            return fg?.Process.Equals("slack.exe", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Slack was looked at here, or the panel's feed was opened.</summary>
    public void ClearUnseen()
    {
        lock (_gate) _unseen = _unseenImportant = 0;
    }

    public Task SeenAsync()
    {
        ClearUnseen();
        return PushSummaryAsync();
    }

    /// <summary>After a hub (re)connect: the summary and the recent notifications again (the Pi keeps them in memory only).</summary>
    public async Task PublishAllAsync()
    {
        var settings = _settings.Current.Slack;
        List<SlackNotificationDto> recent;
        lock (_gate) recent = settings.Enabled ? [.. _recent.Select(r => Build(r.Raw, r.Parsed, settings)).OfType<SlackNotificationDto>()] : [];
        foreach (var n in recent) await _push(nameof(IAgentHub.SlackNotification), n);
        await PushSummaryAsync(force: true);
    }

    private async Task PushSummaryAsync(bool force = false)
    {
        var s = Summary;
        lock (_gate)
        {
            if (!force && s == _lastSummary) return;
            _lastSummary = s;
        }
        await _push(nameof(IAgentHub.SlackSummary), s);
    }

    /// <summary>Opens that notification's conversation (its deep link), or just Slack.</summary>
    public CommandResult Open(string? notificationId)
    {
        string? link;
        lock (_gate) link = _recent.FirstOrDefault(r => r.Raw.Order.ToString(System.Globalization.CultureInfo.InvariantCulture) == notificationId).Parsed?.DeepLink;
        var ok = _openUrl(link ?? "slack://open");
        if (ok) ClearUnseen();
        return ok ? CommandResult.Done : new CommandResult(CommandOutcome.Failed, "Couldn't open Slack on this PC.");
    }

    private static bool OpenWithShell(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Dispose() => _timer?.Dispose();
}
