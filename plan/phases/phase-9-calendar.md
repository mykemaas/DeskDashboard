# Phase 9: Calendar / next meeting

**Status:** 🚧 In progress (started 2026-11-27) · **Roadmap:** [07-roadmap.md § Phase 9+](../07-roadmap.md) · **Backlog entry:** [04-widgets.md § Future widget backlog](../04-widgets.md#future-widget-backlog)

## Goal

A widget with the next meeting: its title and time, a countdown that changes colour in the last 5 minutes and while it's on, the one after it, and a **Join** button for Teams and Zoom meetings. Tap for today's agenda. Meetings come from **Work's Outlook** (read on the PC by its agent) and **a personal calendar** (a secret ICS link the Pi fetches), merged.

**Exit criteria:** on the Work page, the widget shows Work's next Outlook meeting and the next personal one in order, counts down, turns amber 5 minutes before, and **Join** opens the Teams meeting on Work. A change in Outlook shows within about 2 minutes; a change in the personal calendar within about 10.

## Decisions before starting (2026-11-27)

| Decision | Value | Reason |
|---|---|---|
| Calendars | **Work and personal**, merged | Your answer |
| Work's source | **Classic Outlook on the Work PC, read by the agent** (Outlook's object model, while Outlook is running) | Your answer: classic Outlook. No sign-in, app registration, IT approval or publish link (corporate tenants often block Graph consent and calendar publishing). The PC decides what leaves it, like Slack |
| Personal source | **A secret ICS link** entered on the admin site's Integrations page, fetched by the Pi every 10 min | Google, iCloud and Outlook.com all offer one; nothing to install. The link is a secret: stored in settings.json, shown masked |
| What reaches the panel | **Title and time** (start, end, all day, tentative) and whether there's a Teams/Zoom/Meet/Webex link; no attendees, body or location | Your answer. A per-PC switch can hide titles too ("Busy") |
| Join | The panel sends **the meeting's id**; the agent opens the link it found itself | The same boundary as launchers: the Pi never sends a URL or command line to a PC |
| ICS meetings | No Join | The Pi can't open a link itself, and sending one to a PC would cross that boundary; personal calendars rarely need it |
| Recurrence and time zones | **Ical.Net** for ICS; Outlook expands its own recurrences (`IncludeRecurrences`) | Writing RRULE expansion by hand is where calendar bugs live |
| Window | Now − 1 h to the end of tomorrow | Enough for "next" and today's agenda, and "tomorrow at 9" when today is done |

## Tasks

### 9.1 Contracts and the Pi's state
- [x] `CalendarDto` (events, as-of, status), `CalendarEventDto` (id, title, start, end, all day, tentative, join provider); `IAgentHub.Calendar`, `IAgentClient.JoinMeeting(id)`.
- [x] `CalendarState`: events per source (each PC, each ICS feed), the next meeting, today's agenda; changed events.
- [x] Hub: `Calendar` stores a PC's meetings; `JoinMeeting` through `PcControlService`.

### 9.2 Agent: Outlook
- [x] Read today's and tomorrow's appointments from classic Outlook (STA, only while Outlook runs: never starts it), skip cancelled ones, find the join link in the body or location (Teams, Zoom, Meet, Webex), keep it on the PC.
- [x] Push on connect and when something changes (checked every 2 min and on resume); `JoinMeeting(id)` opens the link.
- [x] Integrations page: a Calendar section (status: Outlook running, meetings today, next; on/off; show titles).

### 9.3 Pi: ICS feeds
- [x] `Calendar:Feeds` (name, URL) in settings.json; fetched every 10 min (and on save) with Ical.Net, recurrences and time zones expanded for the window; status per feed (last fetch, count, error).
- [x] Admin Integrations page: add, remove and test feeds (URL masked); every source's status.

### 9.4 The widget
- [x] Next meeting: source dot (Work, personal), title (or "Busy"), time, countdown ("in 12 min", "now · 18 min left"); amber in the last 5 min, accent while on; **Join** from 10 min before; "Then: 11:30 Design review"; all-day line; nothing left today → tomorrow's first.
- [x] Tap: today's (and tomorrow's) agenda overlay, past ones dimmed, Join where it applies.
- [x] On the Work page by default; snapshot tests.

### 9.5 Exit test
- [ ] As in the exit criteria, on the panel with Work's Outlook and your personal calendar.

## Notes and surprises

- **Widget times use the time provider's zone**, not `ToLocalTime()`: a snapshot rendered on this PC (Eastern) and on Linux CI (UTC) must match, and the panel's clock already works that way.
- **The Pi's settings.json can't be read over SSH** (it's the service's): if a custom layout is saved there, the new widget only shows once it's added on the admin Layout page.
- Tests: `CalendarState` (lead and then, overlaps, a day's list across midnight, change events, refusals, feeds removed), `IcsReader` (a daily series in America/New_York with an EXDATE, a cancelled event, an all-day event, the window), the feed service keeping the last meetings on a failed fetch (7); Outlook mapping (cancelled left out, tentative, titles hidden, join links kept on the PC), join-link patterns, pushes on change, Join by id and refusing unknown ids, off on this PC (9); countdowns, phases, sources, the widget leading and joining through its PC, empty states, the agenda (8); snapshots day and night (2).

## Docs to update when done

| Doc | What changes |
|---|---|
| [04-widgets.md](../04-widgets.md) | Calendar out of the backlog, as built |
| [05-kvm-agent.md](../05-kvm-agent.md) | The Outlook collector |
| [10-web-admin.md](../10-web-admin.md) | Calendar feeds on Integrations |
| [docs/](../../docs/) | Setting up the calendar |
| [07-roadmap.md](../07-roadmap.md) | Phase 9 ticked |
