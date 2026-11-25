# Phase 5: Context panels

**Status:** ✅ Done (2026-11-25; the Teams spike and Teams exit test carried forward) · **Roadmap:** [07-roadmap.md § Phase 5](../07-roadmap.md)

## Goal

When an app with a profile is in use on the PC that has the KVM, a panel of big buttons for it slides in on the dashboard (Zoom, Teams, VS Code, StarCraft II cheats). Matching happens on the PC; the Pi only shows buttons and sends "button X was tapped". See [11-context-panels.md](../11-context-panels.md).

**Exit criteria (from the roadmap):** join a Zoom meeting on Work, and the Zoom panel slides in within about 2 s. Tap Mute and Zoom toggles mute. Join a Teams meeting, and the Teams panel slides in. Tap Camera, and the camera toggles while focus returns to the window you were in. Start an SC2 campaign mission on Home, switch the KVM, and the SC2 cheats panel replaces it. Tapping "+5000 minerals" adds the minerals.

## Prerequisites

- Phase 4: the hub's command channel (SignalR client results with `CommandResult`), the agent's action model (`AgentAction`, `ActionRunner`, `InputSender` with scan codes), icon transfer by hash (`IconDto`, the Pi's icon cache), the agent editor window, page swipe and `ui:Swipe.NoSwipe`.
- Design: [design/02 § Context panel](../design/02-components.md#context-panel-contextpanel), [§ Tile](../design/02-components.md#tile-launcher-and-panel-button), [design/03 § Layers](../design/03-screens-and-flows.md#layers) and [§ A context panel follows the KVM](../design/03-screens-and-flows.md#a-context-panel-follows-the-kvm), mockups [05-context-zoom](../design/mockups/05-context-zoom.html), [05b-context-teams](../design/mockups/05b-context-teams.html), [06-context-sc2](../design/mockups/06-context-sc2.html).

## Task order

```mermaid
flowchart TD
    C["5.1 Contracts: profiles, buttons, InvokeButton"] --> M["5.2 Agent: panels.json, window watcher, matcher"]
    M --> I["5.3 Agent: invoke, focus options, templates"]
    I --> E["5.4 Agent editor: Panels tab"]
    C --> S["5.5 Pi: ContextPanelService"]
    S --> U["5.6 Panel: context layer"]
    S --> AD["5.7 Admin: active profiles, display settings"]
    I --> SP["5.8 Spikes: SC2, Teams (on the PCs)"]
    U --> X["5.9 On the panel, exit test"]
    E --> X
    SP --> X
    AD --> X
```

## Tasks

### 5.1 Contracts ✅

**Why:** the agent → Pi profile message and the Pi → agent button command, shared by both sides.

**Steps:**
- [x] `PanelButtonStyle { Default, Positive, Danger }`; `PanelButtonDto(Id, Label, Icon, Confirm, Toggle, Style)`; `PanelGroupDto(Name, Buttons)`; `PanelProfileDto(Id, Name, Groups, HeaderNote, Hint, NotifyWhenNotSelected)`, with validation. A flat `Buttons` list travels as one group with an empty name.
- [x] Button icons: a built-in icon name (`mic-off`), `png:<hash>` (a custom PNG sent once with the existing `Icon` message), or a short text such as an emoji.
- [x] Agent → Pi `ActiveProfile(ActiveProfileDto)` (the profile, or none) on connect and on every change; Pi → agent `InvokeButton(profileId, buttonId)` → `CommandResult`, with new outcomes `NotActive` and `NotForeground`.
- [x] Round-trip and validation tests.

**As built:** [Panels.cs](../../src/DeskDashboard.Contracts/Panels.cs) (ids like launcher ids, at most 8 groups and 64 buttons, labels ≤ 40 characters, unique button ids across groups, named groups when there's more than one); `IAgentHub.ActiveProfile`, `IAgentClient.InvokeButton`; `CommandOutcome.NotActive` / `NotForeground`. 8 contract tests. The Pi side came forward from 5.5: `ContextPanelState` and the hub method, with a hub test.

### 5.2 Agent: panels.json, window watcher, matcher ✅

**Steps:**
- [x] `panels.json` next to the config (like `launchers.json`), watched and reloaded; a bad edit keeps the last good profiles. Validation: ids, the title regex compiles, every action parses.
- [x] Window watcher: `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` for an immediate re-check, plus a 500 ms scan of visible top-level windows (process name, title, package family for packaged apps such as new Teams).
- [x] `MicInUse`: the microphone privacy records under `HKCU\…\CapabilityAccessManager\ConsentStore\microphone` (`NonPackaged` by exe path, packaged apps by package family): in use while `LastUsedTimeStop` is 0.
- [x] `ProfileMatcher` (pure, tested): `Foreground` and `WindowExists` modes, optional title regex and `MicInUse`, highest `Priority` wins, ties go to the most recently foreground app; **1.5 s debounce** before a change is published.
- [x] Publish the active profile (and any custom icons first) on change and on every hub (re)connect.
- [x] CLI `KvmAgent panels [--watch]`: the profiles, and the active profile as it changes, with the windows and microphone users it saw (for the spikes).

**As built:** `Panels/` in the agent. [PanelProfile.cs](../../src/DeskDashboard.KvmAgent/Panels/PanelProfile.cs) (the panels.json model; `CompiledProfile` compiles the title regex with a 50 ms timeout and parses every action up front; `PanelIcons` turns a PNG file icon such as `custom:minerals.png`, relative to the config folder, into `png:<hash>`), [PanelStore.cs](../../src/DeskDashboard.KvmAgent/Panels/PanelStore.cs) (beside launchers.json in `%LOCALAPPDATA%\DeskDashboard\KvmAgent`, not `%ProgramData%` as 11 said: the agent is per-user), [ProfileMatcher.cs](../../src/DeskDashboard.KvmAgent/Panels/ProfileMatcher.cs), [WindowSystem.cs](../../src/DeskDashboard.KvmAgent/Panels/WindowSystem.cs) (`EnumWindows` for visible, uncloaked windows; process names and package families cached per pid; `RegistryMicUsage`; `ForegroundHook`), [PanelService.cs](../../src/DeskDashboard.KvmAgent/Panels/PanelService.cs) (scan every 500 ms and on every foreground change, 1.5 s debounce in both directions, publish "none" once at start). Checked on Home: `panels --watch` lists the profiles, follows the foreground window and reads the microphone records ("nobody").

### 5.3 Agent: invoke, focus options, templates ✅

**Steps:**
- [x] `InvokeButton`: unknown or inactive profile → `NotActive`; unknown button → `NotFound`.
- [x] `Foreground` profiles: refuse with `NotForeground` unless the profile's window is still in front (a late tap can't type into the wrong app). `WindowExists` profiles send without focus (Zoom's global shortcuts, `Win+Alt+K`).
- [x] Focus options on Keys/Text/Chat: `"Focus": "Profile"` brings the profile's window forward (restored if minimised; `AttachThreadInput` + the Alt-key workaround), then checks it's in front or refuses with `NotForeground`; `"RestoreFocus": true` gives focus back afterwards (and minimises again); `FocusSettleMs` (default 150).
- [x] `"Game": true` profiles send Keys/Text/Chat as scan codes.
- [x] Starter templates embedded in the agent: Zoom, Microsoft Teams (meeting), Slack huddle, VS Code, StarCraft II Cheats (all codes from 11, in five groups, header note "Cheats disable achievements").
- [x] Tests with fakes: refusal rules, focus and restore order, scan codes for games.

**As built:** `PanelService.InvokeAsync` re-scans the windows before every button: the profile must be the published one **and still match now** (so a tap that arrives between Alt-Tab and the debounce is refused rather than typed into the wrong app). Focus uses `SetForegroundWindow`, then the Alt-key workaround, then `AttachThreadInput`; it checks the window is really in front after `FocusSettleMs`. Restoring re-minimises the app's window first, then focuses the previous window. One button at a time. `AgentAction` gained `FocusProfile`, `RestoreFocus`, `FocusSettleMs`, `SendsInput` and `WithScanCodes()`. Templates are [Panels/Templates/*.json](../../src/DeskDashboard.KvmAgent/Panels/Templates) (embedded): icon names are the panel's own (`share`, `users`, `gem`, `fuel` rather than 11's `screen`, `people`, custom PNGs); Teams' and Slack's Leave got `Style: Danger` and a header hint about the focus switch. 22 agent tests (store, templates, matcher, debounce, icons, refusals, focus order, key recorder).

### 5.4 Agent editor: Panels tab ✅

**Steps:**
- [x] The editor's Panels entry opens a profile list: add blank, **from a running app** (fills process and title), **from a template**, remove, reorder.
- [x] Profile properties: name, id, process, title regex, mode, microphone in use, priority, game, header note.
- [x] Buttons: group (tab), label, icon (built-in name, emoji or PNG), action type and value, focus and restore focus, confirm, toggle, style; reorder; **record keys** (press the combo); **Test** (runs the action after a 3 s countdown, so you can switch to the app).
- [x] Explicit Save (Ctrl+S), as for launchers; the watcher pushes the change to the Pi.

**As built:** [Editor/PanelsPage.cs](../../src/DeskDashboard.KvmAgent/Editor/PanelsPage.cs), shown by the editor's Panels entry; Save, Revert and the close prompt cover both pages. Add ▾ offers a blank profile, one from a running app (a window picker that fills the process), and each template (a deep copy with a free id). Buttons are edited as a flat list with a Tab name each, written back as `Buttons` (no tab names) or `Groups`. The action editor changes only the type, value and focus options and keeps any other options (`DelayMs`, `CharDelayMs`, …); Multi actions show read-only ("edit panels.json"). **Record…** captures a chord (Win combos can't be captured; type them). **Test in 3 s** runs the action with the profile's scan-code setting but without the focus options. `KvmAgent editor panels` opens on this page. Checked on Home by screenshot with the templates in a temp folder (after widening the profile column so its toolbar doesn't wrap).

### 5.5 Pi: ContextPanelService ✅

**Steps:**
- [x] `ContextPanelState` (Core): each PC's active profile, cleared when the PC goes offline.
- [x] `IPcControl.InvokeButtonAsync(machine, profile, button)` through the same command path (5 s timeout, Offline at once).
- [x] Settings `ContextPanels`: `Enabled`, `Width` (Wide, Half, Full), `AutoShow` (or show only the edge tab).
- [x] `GET /api/v1/panels` (Control): each PC's active profile; `POST /api/v1/pc/{id}/panel/{profile}/{button}` for testing.
- [x] Tests: follows the selected PC, offline clears, invoke routing.

**As built:** no separate service: [ContextPanelState](../../src/DeskDashboard.Core/ContextPanels/ContextPanelState.cs) holds the profiles and `PcControlService` sends `InvokeButton` like the other commands. Also `POST /api/v1/ui/panel/{minimise|restore|dismiss|tab/n|page/next|prev}` (Control) to drive the panel for testing and screenshots.

### 5.6 Panel: the context layer

**Steps:**
- [x] `ContextPanelViewModel` (Core): the shown profile is the selected PC's active profile; states Hidden, Shown, Minimised, Dismissed (until the profile ends); remembers the tab per profile; pages of up to 10 tiles; two-tap confirm (2 s); ✓ / ⚠ badges (1.5 s); arriving closes any overlay.
- [x] View per [design/02 § Context panel](../design/02-components.md#context-panel-contextpanel): Wide/Half/Full placement, 4 px left border in the PC's accent, header (minimise, name, PC chip, tabs, note or hint), tiles sharing the width, toggle badge, Danger/Positive styles, armed state "Tap again to …".
- [x] Slide in from the right (~250 ms) with a compositor animation (as the page slide); minimise to a 44 × 168 edge tab; swipe right on the panel dismisses it; page dots hide under a panel.
- [x] Headless tests: states, follows the KVM, confirm, tabs, paging.
- [ ] *(Carried to Phase 6)* an arriving panel wakes the screen (there is no screen-power service yet).

**As built:** [ContextPanelViewModel](../../src/DeskDashboard.Core/ContextPanels/ContextPanelViewModel.cs) (Core; follows a confirmed or inferred selection only), [ContextLayer](../../src/DeskDashboard.App/Views/ContextLayer.cs) and [ContextPanelView](../../src/DeskDashboard.App/Views/ContextPanelView.axaml) (App), `EqualRow` (Core/UI) for the tiles, 53 icons added from the mockups' sprite (plus play and stop). The panel and the edge tab are placed by layout and slid by a compositor implicit animation, as the page slide. A swipe right turns back a page or, on the first page, dismisses; a swipe left turns the page; the drag takes the pointer so the tile underneath isn't tapped. With the edge tab showing, the pages get 44 px less width so the tab doesn't cover the KVM card. The minimise button is a right chevron (the panel goes to the right edge) and the tab has a left one. 8 headless tests. **Checked on the dev PC** with a fake agent and `/api/v1/screenshot`: Zoom (8 tiles), SC2 (tabs, toggle badges, red Danger icons, header note), the edge tab. Two bugs found that way: the accent border needs the theme variant to find the brush (`TryFindResource(key, ActualThemeVariant, …)`), and the edge tab's vertical name needed an ellipsis.

### 5.7 Admin: active profiles, display settings

- [x] A **Context panels** page: each PC's active profile (name, buttons, Test per button), and the display settings (enabled, width, auto-show).

**As built:** [ContextPanels.razor](../../src/DeskDashboard.Admin/Components/Pages/ContextPanels.razor) at `/panels`. Test presses skip the panel's two-tap confirm; Foreground profiles answer `NotForeground` unless the app is in front. `NotifyWhenNotSelected` (the KVM-button ring and toast for a call on the other PC) is carried in the contract but not shown yet: it belongs to the optional incoming-call profile, after the Teams spike, and there is no toast component yet.

### 5.8 Spikes (on the PCs, with you)

**SC2 (Home):**
- [x] SC2 accepts the agent's scan-code chat typing at a 10 ms character delay, from a normal-privilege agent. **Checked by you on Home (2026-11-25): everything worked.**
- [x] Each cheat code in the current client. **You reported every button working on Home (2026-11-25).** Which campaigns were tried wasn't recorded; note any code that fails later in another campaign.

**Teams (Work):** *(Carried: Teams spike and Teams exit test, when you're next in a Teams meeting on Work.)*
- [ ] The default shortcuts in new Teams: `Ctrl+Shift+O` camera, `Ctrl+Shift+E` share, `Ctrl+Shift+K` raise hand, `Ctrl+Shift+P` blur, `Ctrl+Shift+H` leave.
- [ ] `Win+Alt+K` mutes Teams without focusing it.
- [ ] `MicInUse` tracks meetings and calls, including while muted (`KvmAgent panels --watch` shows the microphone users).
- [ ] Focus and restore works without visible problems.
- [ ] A reliable signal for the incoming-call notification (window title or UI Automation), for the optional `teams-incoming` profile.

### 5.9 On the panel, and the exit test

- [x] Update both agents from the admin site's package; import the templates in the editor (Zoom on Work, SC2 on Home; Teams still to add).
- [x] The exit test (above). Record the time from joining a meeting to the panel appearing. **Zoom: about 2 s** (your observation). Teams carried.

## Results

| Item | Value |
|---|---|
| Join meeting → panel visible (Work) | About 2 s (Zoom, your observation, 2026-11-25) |
| Panel tap → key sent (Zoom mute) | All Zoom buttons worked on Work (your test, 2026-11-25); not timed |
| Teams focus switch and back, visible time | Not tested yet (carried) |
| SC2 chat typing: codes working / total | All buttons worked (your test on Home, 2026-11-25) |
| Panel slide frame rate on the Pi | Not measured (same compositor animation as the page slide, 62–69 fps in Phase 4.6) |

## Decisions made

| Decision | Value | Reason |
|---|---|---|
| Where panels.json lives | Beside launchers.json (`%LOCALAPPDATA%\DeskDashboard\KvmAgent`) | The agent is per-user; one folder for its config |
| Foreground check | Only for `Foreground` profiles (and after `Focus: Profile`) | `WindowExists` profiles exist precisely to work while another app is in front (Zoom's global shortcuts, `Win+Alt+K`) |
| Invoke re-check | Re-scan the windows before every button | The 1.5 s debounce means the published profile can be stale; a tap right after Alt-Tab must not type into the new app |
| Paging vs. dismiss | Swipe right turns back a page, dismisses on the first page | Both use the same direction in the design |
| Panel service | No separate `ContextPanelService`: state in `ContextPanelState`, commands through `PcControlService` | The command path (timeouts, offline) already exists |

## Notes and surprises

- **Theme brushes need the theme variant** (5.6): `TryFindResource("WorkBrush", out …)` from code finds nothing, because the palette lives in theme dictionaries; `TryFindResource(key, ActualThemeVariant, out …)` does. XAML's `DynamicResource` handles this itself.
- **Every stop of the dashboard ended in SIGABRT** (found in the deploy logs; there since Phase 4.6): after the UI closed, the host disposed `DashboardViewModel`, whose `Pages.Clear()` made `PagesHost` rebuild its controls from a pool thread. `PagesHost` now posts off-thread changes to the UI thread (dropped once it has stopped). Restarts now log "Host stopped" and exit cleanly.
- **`panels --watch` prints the foreground window's title**, on the PC's own console. It's a local diagnostic; don't paste its output anywhere you wouldn't paste your window titles.

## Exit criteria

- [x] Join a Zoom meeting on Work, and the Zoom panel slides in within about 2 s. Tap Mute and Zoom toggles mute. **Passed 2026-11-25** (all Zoom buttons worked).
- [ ] Join a Teams meeting, and the Teams panel slides in. Tap Camera, and the camera toggles while focus returns to the window you were in. *(Carried: Teams spike and Teams exit test, when you're next in a Teams meeting on Work.)*
- [x] Start an SC2 campaign mission on Home, switch the KVM, and the SC2 cheats panel replaces it. Tapping "+5000 minerals" adds the minerals. **Passed 2026-11-25** (everything worked).

## Docs to update when done

| Doc | What changes |
|---|---|
| [11-context-panels.md](../11-context-panels.md) | As built; verified shortcuts and cheat codes; the incoming-call signal |
| [05-kvm-agent.md](../05-kvm-agent.md) | panels.json, window watcher, editor Panels tab |
| [10-web-admin.md](../10-web-admin.md) | Context panels page |
| [design/02-components.md](../design/02-components.md) | Spec changes found on the panel |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | Focus-stealing and SC2 input risks |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 5 |
