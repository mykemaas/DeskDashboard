# 12: Slack

## Goal

- **Notifications:** see Slack DMs and mentions from **both PCs** on the panel, including from the PC you're not using: a count on each PC's KVM button, a short banner when one arrives, and a feed you can open.
- **Huddles:** a context panel with huddle controls (mute, camera, leave) while you're in a Slack huddle on the selected PC, like Zoom and Teams ([11](11-context-panels.md)).

Each PC has its own Slack: typically the work workspace on Work and personal workspaces on Home. As with launchers and panels, **everything is configured on each PC**, and each PC decides what leaves it.

## Where notifications come from

**As built (Phase 5B):** source A reads **Windows' notification database** (`%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db`, read-only) instead of using the notification listener, which needs package identity (a signed sparse MSIX, so admin or Developer Mode). The toasts there are the same ones the listener would see, and their `launch` value is a full `slack://channel?…` deep link, so "Open in Slack" works with source A too. The format is undocumented: if a Windows update changes it, the panel says "Can't read Windows' notifications" for that PC. Source B isn't built. Settings are in `integrations.json` on each PC (the editor's Integrations page). See [phase-5b](phases/phase-5b-slack-claude.md).

The agent on each PC collects Slack notifications from one of two sources, chosen in its editor:

| | A: Windows notifications (default) | B: Slack API (optional) |
|---|---|---|
| How | The agent reads the toasts Slack desktop posts to Windows, using Windows' **notification listener** (`UserNotificationListener`), filtered to the Slack app | A personal Slack app with a **user token** and Socket Mode receives DM and mention events in real time |
| Sees | Exactly what Slack would pop up for you: DMs, mentions, keywords and threads, following your Slack notification preferences | Every DM and mention event, plus unread counts and Do Not Disturb state |
| Needs | Slack desktop set to use Windows notifications (the default). One-time "allow access to notifications" consent. The agent needs package identity (a sparse MSIX package), which the installer registers. | A Slack app installed in the workspace. Work workspaces often require admin approval. The token is stored only on that PC, encrypted with DPAPI. |
| Extras | Nothing else | "Open in Slack" deep links (`slack://channel?team=…&id=…`), mark as read, DND state |
| Misses | Notifications Slack suppresses: you're looking at that channel, you're in DND, or Windows Do Not Disturb is on. The panel then shows nothing, which matches what Slack decided. | Nothing, but it's more work to set up |

A is the default because it needs no Slack admin approval and no tokens, and it respects your existing Slack preferences. *(Phase 5B: the listener spike was replaced by reading the notification database, which needs no package, consent or admin; see As built above. Home's toasts carried sender, conversation, text and a deep link.)*

### What leaves the PC

| Field | Sent to the Pi | Notes |
|---|---|---|
| Workspace, conversation name, sender, time, kind (DM, mention, thread, keyword) | Yes | Parsed from the toast title, or from the event in source B |
| Message text (preview) | **Only if `ShowPreview` is on** for that PC | Off by default on Work. The first 120 characters. |
| Unseen count | Yes | See below |

The Pi keeps notifications **in memory only** (the latest 50 per PC). They're never written to the SD card, and they're cleared on restart.

### Unseen count

- It counts notifications that arrived since you last **looked at Slack on that PC**: the agent resets it to 0 whenever a Slack window is in the foreground on that PC.
- Opening the Slack feed on the panel also clears it for both PCs.
- With source B, the count can instead be Slack's own unread-mention count (`UseSlackUnreadCount`).

## On the panel

| Where | What | Mockup |
|---|---|---|
| **KVM buttons** | A Slack badge with the unseen count, on each PC's button. A Mention or DM count shows in the PC's accent colour; other kinds show in grey. | [design/mockups/12-slack.html](design/mockups/12-slack.html) |
| **Banner** | When a DM or mention arrives: a 64 px banner slides down over the top of the page for 6 s, showing the PC chip, sender, conversation and (if enabled) the preview. Tap it to open the feed. Only one banner at a time; a burst shows "+3 more". | same |
| **Slack widget** | On the **Work page** (page 3): a feed of recent notifications from both PCs, newest first, each with its PC chip | same |
| **Feed overlay** | Tap a badge, banner or the widget's header: the full feed. Tap an item: **Open in Slack on Work** (focuses Slack on that PC; with source B, opens that conversation) | same |
| **Huddle panel** | A context panel while you're in a huddle on the selected PC | [11](11-context-panels.md#slack-huddle-profile) |

**Quiet rules:**
- Banners are suppressed in night mode and while the screen is off. Badges still update. *(Built in Phase 6.)*
- A notification never wakes the screen. Only PCs waking and context panels do that.
- Banners are suppressed while a context panel for a call (Zoom, Teams, huddle) is showing, so they don't cover the meeting buttons.
- The admin site's Integrations page can turn banners off, or limit them to DMs.

## Huddle context panel

The profile is in [11](11-context-panels.md#slack-huddle-profile). Like Teams, it matches `slack.exe` with `MicInUse`, so it appears only while you're in a huddle, not whenever Slack is open.

## Contracts

```csharp
enum SlackKind { DirectMessage, Mention, Thread, Keyword, Other }

record SlackNotificationDto(string MachineId, string Id, string Workspace, string Conversation,
                            string Sender, string? Preview, SlackKind Kind, DateTimeOffset At,
                            bool CanOpen);          // CanOpen: source B deep link available

record SlackSummaryDto(string MachineId, int Unseen, int UnseenMentionsAndDms, bool? DoNotDisturb);

// Agent → Pi (hub):  SlackNotification(SlackNotificationDto)   SlackSummary(SlackSummaryDto)
// Pi → Agent (hub):  OpenSlack(notificationId?) → Ok | NotAvailable;   SlackSeen()   // panel feed opened
```

## Configuration (agent, per PC)

```json
"Slack": {
  "Enabled": true,
  "Source": "WindowsNotifications",      // or "SlackApi"
  "ShowPreview": false,
  "Kinds": [ "DirectMessage", "Mention", "Thread", "Keyword" ],
  "SlackApi": { "UserTokenProtected": "<DPAPI blob>", "AppTokenProtected": "<DPAPI blob>" }
}
```

The Pi-side settings (Integrations page, [10](10-web-admin.md)) are display-only: banners on or off, DMs only, banner duration, and whether the Slack widget appears on the Work page.

## Risks

See R23 and R24 in [08](08-risks-and-open-questions.md).
