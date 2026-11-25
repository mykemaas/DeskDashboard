# Phase 5B: Slack and Claude Code usage

**Status:** ✅ Done (2026-11-25; code checked on the dev PC and both agents connected; the exit test on the PCs and the Team/Enterprise `rate_limits` spike carried forward) · **Roadmap:** [07-roadmap.md § Phase 5B](../07-roadmap.md)

## Goal

Slack DMs and mentions from both PCs on the panel (a badge on each PC's KVM button, a banner, a widget and a feed), and each PC's Claude Code usage (subscription windows, or estimated spend against a budget). See [12-slack.md](../12-slack.md) and [13-claude-code-usage.md](../13-claude-code-usage.md).

**Exit criteria (from the roadmap):** a Slack DM to Work while Home is selected shows a badge on Work and a banner, without the preview. Opening Slack on Work clears the badge. Running Claude Code on Home (subscription) shows its session and weekly meters with the right reset times. Work shows its usage in whichever mode it's signed in (you weren't sure which; every mode is built).

## Decisions before starting (2026-11-25)

| Decision | Value | Reason |
|---|---|---|
| Slack source | **Windows' notification database** (`%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db`, read-only), not the notification listener | The listener needs package identity: a signed sparse MSIX whose certificate is trusted on the PC (admin) or Developer Mode. Neither is on at Home, and the managed Work laptop may forbid both. The database needs nothing, but its format is undocumented: the agent reports "can't read Slack notifications" rather than failing silently. You chose this. |
| Slack API (source B) | Not built in 5B | Optional in 12; a work workspace usually needs admin approval |
| Usage and Cost Analytics API | Not built in 5B | Optional in 13; needs an admin key |
| Work's Claude Code mode | Unknown; all modes built and detected with `claude auth status` | Your answer |
| Agent-side settings | A new `integrations.json` beside launchers.json and panels.json, edited in the agent's editor | Per PC, like launchers; the downloaded appsettings.json stays the Pi's |

**What the database looks like (checked on Home, shapes only, 2026-11-25):** `Notification` rows (`Order` autoincrement, `Payload` toast XML, `ArrivalTime` FILETIME) joined to `NotificationHandler.PrimaryId` = `com.tinyspeck.slackdesktop_8yrtsj140pw4g!Slack` (Store Slack; the desktop installer's id differs). The toast: `launch` = `slack://channel?id=<conv>&message=<ts>&team=<team>&origin=…` (a deep link, so "Open in Slack" works with this source too), `<header title>` = workspace, first text = sender (DM, conversation id `D…`) or `#channel` (`C…`/`G…`), second text = the message, or `Sender: message` in channels.

## Task order

```mermaid
flowchart TD
    C["5B.1 Contracts: Slack, Claude usage"] --> SA["5B.2 Agent: Slack collector"]
    C --> CA["5B.3 Agent: Claude Code collector, ddstatus relay, OTLP"]
    SA --> SP["5B.4 Pi: Slack state, badges, banner, widget, feed"]
    CA --> CP["5B.5 Pi: Claude usage state, widget, overlay, badge"]
    SP --> W["5B.6 Work page, admin Integrations page, agent editor"]
    CP --> W
    W --> X["5B.7 On the PCs, exit test"]
```

## Tasks

### 5B.1 Contracts ✅
- [x] `SlackKind`, `SlackNotificationDto`, `SlackSummaryDto`; agent → Pi `SlackNotification`, `SlackSummary`; Pi → agent `OpenSlack(notificationId?)`, `SlackSeen()`.
- [x] `ClaudeMode`, `UsageWindow`, `SpendReading`, `ClaudeSessionDto`, `ClaudeUsageDto`; agent → Pi `ClaudeUsage`.
- [x] Validation and round-trip tests (through the hub).

**As built:** [Integrations.cs](../../src/DeskDashboard.Contracts/Integrations.cs). Differences from 12/13: the machine id isn't in the DTOs (the hub knows it from the token); `SlackSummaryDto.Status` and `ClaudeUsageDto.Status` carry "why there's nothing" (e.g. "Can't read Windows' notifications", "Connect Claude Code in the agent's editor"); `SpendReading` gained `ResetsAt` and `TodayUsd` and dropped `ExactAsOf` (no Analytics API yet).

### 5B.2 Agent: Slack collector ✅
- [x] Poll the notification database read-only every 2 s for new Slack toasts (by `Order`); parse workspace, conversation, sender, kind, text and the deep link; the preview only if `ShowPreview` (off by default).
- [x] Unseen count: since Slack was last in front on this PC (reset when a Slack window is in front); `SlackSeen` from the panel resets it too.
- [x] `OpenSlack(id)`: open that notification's deep link (or just Slack); bring Slack forward.
- [x] On connect: the summary and the last few notifications again (the Pi keeps them in memory only).
- [x] Tests with synthetic toasts and a fake source.

**As built:** [Integrations/SlackCollector.cs](../../src/DeskDashboard.KvmAgent/Integrations/SlackCollector.cs) (`WpnDatabaseSource` via Microsoft.Data.Sqlite, read-only, Slack's Store and classic app ids but not Phone Link's mirrored Slack; `SlackToastParser`; the collector: starts after the toasts already there, keeps the last 10 for the feed, counts DMs and mentions separately, clears on Slack in front or `SlackSeen`, opens the deep link or `slack://open`). Kinds: DM from a `D…` conversation (`G…` = group message), thread from `thread_ts`, mention when a channel message contains `@`, otherwise keyword. Settings in [IntegrationSettings.cs](../../src/DeskDashboard.KvmAgent/Integrations/IntegrationSettings.cs) (`integrations.json`). CLI `KvmAgent slack` prints counts only. **On Home:** all 7 stored Slack toasts read, all with a deep link (5 DMs, 2 mentions).

### 5B.3 Agent: Claude Code collector ✅
- [x] `ddstatus.exe` (trimmed single-file; NativeAOT needs the C++ build tools, which this PC lacks): reads the status line JSON on stdin, sends it to the agent's named pipe (fire-and-forget, 50 ms cap), runs the user's own previous status line command with the same stdin and prints its output.
- [x] Connect / Disconnect: back up `~/.claude/settings.json` to `settings.json.ddbak`, set `statusLine` (keeping the old one in integrations.json), optionally the OTLP `env` keys unless telemetry is already set; Disconnect restores. Never touch managed settings; never read `.credentials.json`.
- [x] Pipe server; per-session readings (10 min active); account limits (newest reading wins).
- [x] Localhost OTLP/HTTP JSON receiver (127.0.0.1:4318): `claude_code.api_request` costs per session, day and month (persisted per month on the PC).
- [x] `claude auth status` every 10 min and on a new session → mode; `Claude:Mode` override; `MonthlyBudgetUsd`.
- [x] `ClaudeUsage` push on change, at most every 10 s.
- [x] Tests: status line parsing, settings wrap/restore, OTLP parsing, mode mapping, spend sums.

**As built:** [DeskDashboard.StatusRelay](../../src/DeskDashboard.StatusRelay/Program.cs) (`ddstatus.exe`, 16 MB, **~32 ms** per run with or without the agent). The user's own status line runs *after* the relay in the same shell instead of being started by it: the command becomes `"…/ddstatus.exe" --tee | (their command)`, so no guessing which shell Claude Code uses, and a stopped agent can't break it. Without a previous status line the command is the relay alone, which prints nothing. Agent: [ClaudeStatus.cs](../../src/DeskDashboard.KvmAgent/Integrations/ClaudeStatus.cs) (parser; `StatusPipeServer`, four listening instances, current user only), [ClaudeConnector.cs](../../src/DeskDashboard.KvmAgent/Integrations/ClaudeConnector.cs), [OtlpReceiver.cs](../../src/DeskDashboard.KvmAgent/Integrations/OtlpReceiver.cs) (a `TcpListener` on 127.0.0.1:4318: Content-Length, chunked, gzip; only `claude_code.api_request` cost, hashed session, model and time are kept), [ClaudeUsageCollector.cs](../../src/DeskDashboard.KvmAgent/Integrations/ClaudeUsageCollector.cs) (`claude-spend.json` per month: OpenTelemetry total and days, or each session's latest status-line cost). The installer copies `ddstatus.exe` beside the agent; the package carries it. CLI `KvmAgent claude`. 18 agent tests, including 20/20 relay messages reaching the pipe.

### 5B.4 Pi: Slack
- [x] `SlackState` (Core, in memory, latest 50 per PC); badges on the KVM buttons (DM/mention in accent, others grey); the banner with the quiet rules (night mode n/a yet, screen off n/a yet, call panels, admin settings); `slack` widget; feed overlay with **Open in Slack** on that PC.

### 5B.5 Pi: Claude Code usage
- [x] `ClaudeUsageState` (Core): resets after `resets_at`, staleness, "same account" merge; `claude-usage` widget (a row per PC), detail overlay; a KVM badge at ≥ 90 % of the session window.

### 5B.6 Work page, admin, agent editor
- [x] Page 3 `work`: `claude-usage` (620) + `slack` (*).
- [x] Admin **Integrations** page: Slack banners (on, DMs only, duration), "same Claude account", thresholds; each PC's Slack and Claude status read-only.
- [x] Agent editor **Integrations** page: Slack on/off, previews, kinds; Claude Code Connect/Disconnect, telemetry, mode override, monthly budget.

**As built (5B.4–5B.6):** [IntegrationState.cs](../../src/DeskDashboard.Core/Integrations/IntegrationState.cs) (`SlackState`, `ClaudeUsageState`, `IntegrationOptions` with the banner's quiet rules); KVM badges in `KvmWidgetViewModel`; [Slack](../../src/DeskDashboard.Widgets/Slack) widget (3 items) and feed overlay (opening it marks everything seen here and on the PCs; tapping an item opens it on its PC); [ClaudeUsage](../../src/DeskDashboard.Widgets/ClaudeUsage) widget (`MeterBar` in Core) and sessions overlay; [SlackBanner](../../src/DeskDashboard.App/Views/SlackBanner.cs); [Integrations.razor](../../src/DeskDashboard.Admin/Components/Pages/Integrations.razor) at `/integrations`; the agent's [IntegrationsPage](../../src/DeskDashboard.KvmAgent/Editor/IntegrationsPage.cs) (saves as you change it). Night mode and screen-off quiet rules wait for Phase 6. A tap on a KVM badge still switches the KVM (the badge isn't its own target); the feed opens from the banner or the Slack widget. 13 widget tests and a hub test. **Checked on the dev PC** with fake agents and made-up data: the Work page (Home's 92 % session in red, Work's $18.40 of $50 budget, the feed with PC tags and "Preview off on Work"), KVM badges, and the banner for a DM to Work while Home was selected. Fixed that way: the status line under badges now ends in an ellipsis, the banner's second line says "Preview off on Work", and the widget shows 3 items (a fourth was clipped).

### 5B.7 On the PCs, exit test
- [x] Update both agents; Connect Claude Code on each. *(Slack on Work carried.)*
  - Home, 2026-11-25: after restarting VS Code, telemetry arrived (agent log 13:41, $0.25 so far this month). `claude-spend.json` also holds the relay test's made-up $1.25 status line session from before tests had their own pipe; telemetry outranks it, and the file starts fresh next month.
- [ ] *(Carried)* The exit test; the Team/Enterprise `rate_limits` spike (Work is a subscription seat). Limits need a terminal `claude` session; Work also needs a VS Code restart to start sending telemetry.

## Results

| Item | Value |
|---|---|
| Slack toast → panel banner | |
| Status line relay start time (ddstatus) | ~32 ms median (trimmed single-file, warm), with or without the agent listening |

## Notes and surprises

- **Found by you after installing (2026-11-25): no Claude Code usage on either PC.** Both connected and reported Subscription, but nothing ever ran the relay: every Claude Code session on Home was hosted by VS Code (and the desktop app), and only the `claude` CLI in a terminal draws a status line, the one documented source of the session and week limits. Telemetry hadn't arrived either: Claude Code reads `env` only when a session starts, and every session predated Connect. Now a subscription without limit readings shows telemetry's active sessions and this month's usage valued at API prices ("Usage est.", labelled), and says that limits need a terminal session; the agent logs when status line readings and telemetry first arrive. Work turned out to be a subscription seat too.
- **Also found by you: Slack previews on Work still hidden after turning them on.** Notifications already on the Pi kept no preview (the Pi ignored the agent's resend of the same id), and changing the setting didn't resend anything. Now the Pi replaces a notification it already has (no second banner), and the agent resends its recent ones whenever the settings change. A toast with no text at all (Slack set to hide message text in its own notifications) now reads "No message text in Slack's notification", and `KvmAgent slack` counts toasts with text. Home's toasts all carry text; Work's cause is still to be confirmed there.
- **Tests and an installed agent share the pipe name:** the relay test sent 20 made-up readings to the real agent on Home once it was installed. Tests now use their own pipe name.

- **No NativeAOT here:** it needs Visual Studio's C++ build tools, which aren't on this PC. A trimmed, ReadyToRun single-file exe starts in ~32 ms, fine for a status line.
- **A pipe server must always be listening:** with one instance re-created per message, the relay found no pipe in the gap and dropped half the messages (5/10). Four concurrent instances: 20/20.
- **Avalonia styles can't target two control types in one selector** when setting a property only one of them shares (`TextBlock, ui|LineIcon` → `Foreground` on `Control`): split them.

## Docs to update when done

| Doc | What changes |
|---|---|
| [12-slack.md](../12-slack.md) | Source A is the notification database; as built |
| [13-claude-code-usage.md](../13-claude-code-usage.md) | As built |
| [05-kvm-agent.md](../05-kvm-agent.md) | integrations.json, collectors, ddstatus |
| [10-web-admin.md](../10-web-admin.md) | Integrations page |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | R23 (now the database's format), R25, R26 |
| [07-roadmap.md](../07-roadmap.md) | Tick 5B |
