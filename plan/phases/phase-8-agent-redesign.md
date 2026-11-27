# Phase 8: Agent redesign

**Status:** ✅ Done (2026-11-25 to 27; exit test passed 2026-11-27) · **Roadmap:** [07-roadmap.md § Phase 8](../07-roadmap.md) · **Design:** [agent-design/](../agent-design/README.md)

## Goal

The Windows agent's UI rebuilt on Avalonia 12 to the approved design: a status flyout and shorter menu in the tray, one main window (Overview, Launchers, Panels, Integrations, Settings, About & logs), a setup wizard, Windows notifications, and self-update from the Pi. The agent's non-UI code (`AgentCore`, collectors, stores, actions) stays as it is, behind view models.

**Exit criteria (from the roadmap):** on both PCs, the agent installs with the wizard, every setting that was hand-edited is editable in the window, and an update published on the Pi is offered and installed with one click.

## Prerequisites

- The design and its decisions ([agent-design/README.md](../agent-design/README.md) § Decisions): Avalonia 12; hotkey default `Ctrl+Alt+Win+K`, editable; self-update offered and done on a click; tray double-click opens the window.
- Phase 7's CI: the Windows job builds and tests the agent on every agent change.

## Decisions before starting (2026-11-25)

| Decision | Value | Reason |
|---|---|---|
| Order | **Shell first, pages one by one.** The new tray, flyout and window come first; pages not yet ported open the existing WinForms editor from the new window until they're replaced; WinForms is removed last | The agent keeps working on both PCs after every step |
| The hidden message window | Plain Win32 (`CreateWindowEx(HWND_MESSAGE)` + a `WndProc`), not WinForms | Avalonia's message loop on the UI thread dispatches to any window there; USB, power, display-state and hotkey messages keep arriving without WinForms |
| Tray | Avalonia `TrayIcon` + `NativeMenu`; double-click detected from two clicks within the system double-click time; the flyout is a borderless, topmost window placed above the tray's corner of the work area, closed on deactivation | `TrayIcon` only reports single clicks |
| Notifications | Windows toasts through the Community Toolkit's compat layer (unpackaged apps; it registers the app's identity itself) | One action per toast, per the design |
| Shared look | Agent theme from the agent design's tokens (Fluent light/dark, accent = this PC's colour); panel previews reuse the panel's views from `DeskDashboard.Widgets` where practical | Design principle 3 |
| Self-update source | The Pi only: the hub reports the agent package version; a new agent-token endpoint serves this PC's package | Design § Self-update |

## Task order

```mermaid
flowchart TD
    U1["8.1 Pi: package version + agent download endpoint"] --> U2["8.9 Self-update in the agent"]
    S["8.2 Avalonia shell: message window, tray, flyout, window, Overview"] --> ST["8.3 Settings + hotkey + Find devices"]
    S --> L["8.4 Launchers"]
    S --> P["8.5 Panels"]
    S --> I["8.6 Integrations"]
    S --> A["8.7 About & logs"]
    S --> W["8.8 Setup wizard + uninstall"]
    S --> N["8.9 Notifications + self-update"]
    U1 --> N
    ST & L & P & I & A & W & N --> R["8.10 Remove WinForms"]
    R --> X["8.11 On both PCs: exit test"]
```

## Tasks

### 8.1 Pi: agent package version and download for agents ✅
- [x] `GET /api/v1/agent/package/info` → `AgentPackageInfo(Version, ExeSha256)` (from `agent/version.txt` and `KvmAgent.exe`; hash cached until the file changes).
- [x] `GET /api/v1/agent/package`: this PC's zip, the machine taken from the agent's token.
- [x] 4 tests (version and hash; each PC gets its own config and not the other's token; 401 without or with a wrong token). Deployed; `info` without a token answers 401.

**As built:** an endpoint the agent asks (on connect and every few hours, in 8.9) instead of a new field in the hub's KVM state: no contract change for every agent, and the same call works over plain HTTP.

### 8.2 Avalonia shell ✅
- [x] Agent on Avalonia 12 (Desktop, Fluent): `App`, theme from the agent design tokens (light/dark, accent = this PC's machine accent from the Pi, default by port).
- [x] Win32 window replacing `AgentWindow`'s WinForms form (USB arrival/removal, power, display state, session end, hotkey): done in 8.10, as a never-shown top-level window rather than a message-only one (see 8.10).
- [x] Tray: icon states (selected, other, switching, unknown, offline), menu (Switch to …, Open, Release stuck keys, Send test report, Open log, Exit), **left-click flyout**, **double-click opens the window**. *(Built; to be tried by hand on Home: clicks can't be scripted.)*
- [x] Main window: navigation pane, Overview (both PCs, Pi link, active panel, volume, Slack, Claude Code, quick actions with inline results). Pages not built yet open the existing editor.
- [x] Tests: tray state mapping, double-click detection, the status snapshot (7 tests).

**As built so far:** [Ui/AgentStatus.cs](../../src/DeskDashboard.KvmAgent/Ui/AgentStatus.cs) (everything the UI shows, computed in one place; `ClickSorter`), [Ui/AgentUi.cs](../../src/DeskDashboard.KvmAgent/Ui/AgentUi.cs) (app, theme tokens from the agent design, tray, flyout, window, Overview; code-built views), [Ui/AgentUiHost.cs](../../src/DeskDashboard.KvmAgent/Ui/AgentUiHost.cs). `run --open` opens the window at start; `run --snapshot file.png` renders it (development). Checked on Home by running the new build in place of the installed agent for a minute: real state shown (Home has the keyboard, Work display off, connected, volume, Slack, Claude Code). The old balloons on a failed hotkey switch are gone until notifications (8.9); the result shows in the window and flyout. Mica comes later (a solid background for now).

### 8.3 Settings ✅
- [x] Connection (address with status, token masked, **Change…/Replace…** dialog that checks address and token against the panel before saving, **Import package** from the .zip or its appsettings.json, refused if it's the other PC's), This PC (name), hotkey (recorder, Reset to default, registration status), KVM devices (list with present-now, role editable, remove, **Find devices** guide), start at sign-in, tray icon, advanced timing with Restart, settings file, Uninstall….
- [x] Writes appsettings.json safely: read fresh, change, validate (nothing written if invalid), `.bak` of the previous file, replaced in one move; other sections and unknown keys kept.
- [x] Live apply: hotkey re-registered, devices re-detected at once, name sent in a report, tray icon shown or hidden; a new address or token restarts the agent (`run --after <pid>`); timing applies at the next restart.
- [x] Tray icon off has a way back: install adds a Start menu entry **DeskDashboard Agent**, and starting the agent while it runs opens its window (a named event).
- [x] Tests: settings writer (kept sections, backup, invalid writes nothing, devices), hotkey text and problems, Find devices state machine (found, a blip ignored, nothing moved), package import (zip, json, not a package) (13 tests).
- [x] **Renaming goes through the Pi** (found by hand on Home: the first build saved the name only in the agent's config, and the panel kept "HOME"). The Pi owns the PCs' names (the admin KVM page edits them; the panel ignores the name in reports), so `PUT /api/v1/agent/name` (agent token, 1–16 characters) saves it into `Kvm:Machines` the way the admin page does, and the agent's config follows only after the Pi accepts it. The field shows the panel's name. 4 tests.
- [x] Tried by hand on Home: rename, hotkey recorder, Find devices (needs the KVM switched away and back), connection check. *(done in the exit test)*

**As built:** [Settings/AgentSettings.cs](../../src/DeskDashboard.KvmAgent/Settings/AgentSettings.cs) (file writer, hotkey text, device roles, `DeviceDiscovery`, package reader; no UI), [Settings/AgentSettingsController.cs](../../src/DeskDashboard.KvmAgent/Settings/AgentSettingsController.cs) (`IAgentSettings`: save and apply live, connection check against the agent-token `package/info` endpoint from 8.1, restart, sign-in task, uninstall; owns the hotkey's registration), [Ui/SettingsPage.cs](../../src/DeskDashboard.KvmAgent/Ui/SettingsPage.cs) (page and dialogs). The recorder uses a low-level keyboard hook while it's open, so Win combos can be recorded without Start opening, and the agent lets go of its own hotkey meanwhile. Find devices is `discover` as a state machine fed a USB snapshot every 500 ms: changed, then unchanged for 4 s, away and back; whatever left and came back is the KVM. Uninstall from the window deletes the task without stopping it (that would end the agent asking) and removes the program folder a few seconds after exit. `run --open settings` opens a page at start; `--snapshot` also renders the end of a long page (development).

### 8.4 Launchers ✅
- [x] Live preview of the panel's PC Controls tiles in the panel's own dark look (the widget's rule: 8 fit, the last becomes "More (n)" when some don't), selected launcher outlined.
- [x] Two groups, **On the panel** (in order) and **Under "More"**, with column headers; drag a row by its grip (or anywhere) to reorder or move between groups; the row's ⋯ menu has Test, Move up/down, Move under More / Put on the panel, Remove; double-click tests.
- [x] Details in plain words: name, Opens (+ Browse…), arguments, "If it's already running" as a segmented control, icon (Change… / Use its own), Advanced (Start in, the id), Test with its answer beside it, Remove.
- [x] **Add** menu: an app from the Start menu (new Avalonia app picker: search, icons load as you look, the button names the choice), a program or shortcut, a website or app link (checked as you type), a folder. Empty state with Add an app / Add a link.
- [x] Save bar under the page: "N unsaved changes in Launchers" with what changed ("Renamed …", "Moved … under More", "Changed the panel's order"), Undo (typing in one field is one step), Revert, Save (Ctrl+S). Leaving the page or closing the window with unsaved changes asks Save / Don't save / Cancel. A hand edit of launchers.json loads by itself unless there's unsaved work (then the save bar says so).
- [x] Tests: `LauncherDraft` (group order, drag within and between groups, up/down limits, undo coalescing, id and group protected, add/remove/save, the preview rule, kinds, link checks) (14 tests).
- [x] Tried by hand on Home: drag and drop, Add from the Start menu, save reaching the panel. *(done in the exit test)*

**As built:** [Launchers/LauncherDraft.cs](../../src/DeskDashboard.KvmAgent/Launchers/LauncherDraft.cs) (the page's working copy, no UI), [Ui/LaunchersPage.cs](../../src/DeskDashboard.KvmAgent/Ui/LaunchersPage.cs) (page, app picker, link dialog). Drag and drop is pointer-based on fixed-height rows rather than the OS drag-and-drop API: a reorder within one list doesn't need a data object, and it shows the insertion line exactly. Icons are the PNGs the panel gets (`IconExtractor`), cached by what they're drawn from. Pages with their own unsaved changes implement `IEditingPage` (the window shows its save bar outside the scrolling and asks before leaving); Panels (8.5) will use the same. "Running apps first" in the app picker comes with Panels, which needs running apps.

### 8.5 Panels ✅
- [x] Profile list with filter, a summary of when each shows ("Zoom.exe · while open, in a call"), **Active** on the one on the panel now; **New** makes one from a running app (using the matching template if there is one), the arrow offers a blank panel or a template; right-click to duplicate or remove.
- [x] **Buttons** tab: a live preview in the panel's dark look with the panel's own icons (the agent embeds the panel's Icons.axaml), tabs, header note and hint, Red/Green looks, the on/off dot and the 2× confirm mark; click a button to edit it, drag it onto another to move it; **Add button**. A list below with headers (grouped by tab), with a ⋯ menu (earlier, later, duplicate, remove).
- [x] Button editor in tasks: label, icon (**icon picker**: the panel's icons with search, emoji, or a PNG copied into the agent's folder; preview in the panel's look), tab, look, **When tapped** with a control per type (keys with the **key recorder**: Win combos and sequences through the low-level hook, a warning when it's the agent's own hotkey; game chat; text; a launcher picked by name; a web address checked as you type; volume set/up/down with a slider; mute toggle/on/off; **several steps** with a wait before each), "Before pressing" (whatever's in front / bring the app forward, then give focus back), on the panel (on/off dot, tap twice), Timing (wait before, between characters, after focusing), the action's own problem shown live, **Test in 3 s** run exactly as a tap on the panel (focus included) through `PanelService.TestAsync`.
- [x] **When it shows**: app (+ pick a running app), in front / open, only during a call, more conditions (window title pattern checked as you type, priority, game), and a **live check** every 2 s: "Matches now" or why not ("Zoom.exe isn't running", "isn't using the microphone").
- [x] **Panel details**: name, header note, hint, "tell me on the other PC" (`NotifyWhenNotSelected`, in the file but not in the old editor), tabs with **Put all on one page**, duplicate, remove.
- [x] Save bar with what changed ("Zoom › Mute", "Zoom › when it shows"), undo, revert; validation messages name the panel and button instead of their ids; the same leave/close guard as Launchers.
- [x] The launcher app picker now lists running apps first, then the Start menu (agent design 08 § C).
- [x] Tests: `PanelDraft` (saved copy untouched, dirty by JSON, moves take the target's tab, tabs made and cleared, add/duplicate/remove with fresh ids, templates copied, undo, reload of our own save, words), `ButtonAction` (round trip with unknown options kept, type change, steps), `KeySequence` (12 tests).
- [x] **Fixed after the first try on Home: clicking another panel crashed the agent.** The Buttons tab re-added its preview and list controls, which the previous tab still held ("The Control already has a parent"); and an unhandled exception on the UI thread ended the whole process. Now each build makes fresh controls (Launchers caches its split view instead), UI-thread exceptions are logged and handled so the agent keeps running, and headless UI tests open every panel, tab and button and empty and refill Launchers (3 tests; they fail with the bug put back).
- [x] Tried by hand on Home: the recorder (sequence and Win combo), Test in 3 s with focus, drag on the preview, a template saved and shown on the panel. *(done in the exit test)*

**As built:** [Panels/PanelDraft.cs](../../src/DeskDashboard.KvmAgent/Panels/PanelDraft.cs) (`PanelDraft`, `ButtonAction`, `KeySequence`; no UI), [Ui/PanelsPage.cs](../../src/DeskDashboard.KvmAgent/Ui/PanelsPage.cs) (page, `PanelIconSet`, icon picker, key recorder, running-app picker), `PanelService.TestAsync`/`Check` (the tap's focus logic factored out so Test and the panel share it). Differences from the mockup: profiles have no on/off switch (panels.json has no such field; remove or rename the app instead), and profiles show a coloured letter rather than the app's icon. The window now opens at 1320 × 860 to fit the three columns. Learned: a button can't be outside the tabs once a panel has tabs (panels.json has either Buttons or Groups), so clearing one button's tab puts it in the first tab, and "Put all on one page" is how to go back.

### 8.6 Integrations ✅
- [x] Status first: each integration's header says what it's doing now with a pill (Slack: "Reading the notifications Slack shows on this PC · last one 3 min ago", "2 unread · 1 DM or mention"; Claude Code: "Connected · Claude subscription (detected) · 1 session running", "Session 42% · week 18%", coloured at 80 % and 95 %), and problems in plain words with what to do (Slack's store unreadable with **Try again** and **Copy details**; no limits without a terminal session; managed status line; relay missing; cost events port busy; not signed in).
- [x] Slack: on/off in the header, message text, the kinds as chips. Claude Code: Connect / Disconnect, the session and week meters with reset times, "Show usage as" (Automatic names what it detected), the monthly budget enabled only for API-key or cloud usage, and **How it connects** (relay installed, cost events, the settings backup with Open folder).
- [x] The cost-events switch now applies at once while connected (`ClaudeConnector.SetTelemetry`: adds or removes only the agent's own env keys in ~/.claude/settings.json, never telemetry set up elsewhere); before, it waited silently for the next Connect.
- [x] Changes apply at once (no save bar); the page refreshes every 5 s and on each change, except while you're typing in a field.
- [x] Tests: the status lines for both (7 cases), the budget rule, the live telemetry switch (on, off, not connected, other settings kept), and a headless open of the page with settings changing (5 tests).
- [x] Tried by hand on Home. *(done in the exit test)*

**As built:** [Integrations/IntegrationStatus.cs](../../src/DeskDashboard.KvmAgent/Integrations/IntegrationStatus.cs) (headers and problems; no UI), [Ui/IntegrationsPage.cs](../../src/DeskDashboard.KvmAgent/Ui/IntegrationsPage.cs); `SlackCollector.LastNotificationAt` and `Problem`. With this page every part of the old editor has a replacement in the new window; the editor itself goes in 8.10.

### 8.7 About & logs ✅
- [x] Version, build time and where it runs (installed copy or not); **Copy diagnostics** (version, OS, paths, this PC, panel address and connection, token masked, KVM state, hotkey, devices, timing, update state, the last 200 log lines with the token scrubbed even if something logged it); **Open config folder**.
- [x] The update bar: "Update ready: x" with **Update now** and Later (also shows a failed update's reason), or "Up to date · checked 3 min ago" with **Check now**.
- [x] Today's log in the window, newest first: All / Warnings / Errors, search, warnings and errors tinted, **Open file**; re-read every 2 s and redrawn only when it grew. The tray's "Open log" now opens this page instead of the folder.
- [x] Tests: log lines parsed and junk skipped, newest-first filtering by level and words, diagnostics never carry the token (3); a headless open of the page (1).
- [x] Tried by hand on Home (arrives through the self-update). *(done in the exit test)*

**As built:** [Diagnostics/AgentLog.cs](../../src/DeskDashboard.KvmAgent/Diagnostics/AgentLog.cs) (`AgentLog`, `AgentDiagnostics`; no UI), [Ui/AboutPage.cs](../../src/DeskDashboard.KvmAgent/Ui/AboutPage.cs). ([mockups](../agent-design/mockups/index.html) 03–06), each replacing its WinForms page; the shared dialogs (key recorder with sequences and Win combos, icon picker, app picker) built once.

### 8.8 Setup wizard and uninstall ✅
- [x] The wizard replaces both install message boxes: **Welcome** (this PC's name and the panel from the package, the panel checked with the agent token before anything is installed; "Update the agent on this PC" when one is installed), **Install** (each step ticks off live: copy, settings, sign-in task, Start menu, Installed apps; then a test report with its time and the KVM devices present or not), **Done** ("Home is on the panel", the tray, the hotkey from the settings, **Set up launchers** which opens the agent on Launchers, handed to an agent that's already starting through a page-request file).
- [x] Problems: the test report not getting through ("Installed, with one problem": check the panel is on and the network is Private; **Try again** / Finish anyway); the install failing (why, Try again); no settings (how to download the package, or **I have the settings file…** for the zip or its appsettings.json). The agent started without settings now shows that page instead of exiting silently.
- [x] Already installed for this PC: the wizard keeps its settings (hotkey, devices, timing edited in Settings) and takes only the package's address and token, instead of the old installer's copying the package's settings over them.
- [x] Uninstall: Windows' **Installed apps** lists DeskDashboard Agent (per-user Uninstall key, no admin) and its Uninstall opens the same dialog as Settings (`uninstall --ui`); uninstalling puts Claude Code's settings back (status line, cost-events entries, project relays) and removes the Installed apps entry.
- [x] Tests: a headless open of the wizard with a package, without one, and with a package missing its token (1). The install itself was already covered; trying the wizard for real is part of 8.11.
- [x] Tried by hand: the wizard (from a downloaded package), and Uninstall from Installed apps. *(done in the exit test)*

**As built:** [Ui/SetupWindow.cs](../../src/DeskDashboard.KvmAgent/Ui/SetupWindow.cs) (`SetupApp`, `SetupWindow`), `Installer.Install(…, step)` (reports each step), `Installer.RegisterUninstall`/`RestoreClaudeCode`, `Program.TestReportResult`. `KvmAgent.exe setup --snapshot file.png` renders the Welcome page without installing (development).

### 8.9 Notifications and self-update ✅
- [x] Notifications: switch failed (from the hotkey), panel unreachable for more than a minute, hotkey taken, update ready (once per version), "Updating to x…", "Updated to x" after the restart, update failed; never the same one twice within 10 minutes (`NotificationGate`). One action each (Update now, Open, Settings, Details).
- [x] Update: the agent asks the Pi (`package/info`) 30 s after start, on every hub reconnect and every 3 h. A different build that's **newer by build time** is offered: in a notification, the tray menu ("Update to x") and an Overview card. **Update now** downloads this PC's package with the agent token, checks KvmAgent.exe's SHA-256 against what the Pi announced, and starts the new exe as `install --keep-config --after <pid> --updated <version>`; the agent exits. The installer waits for it, installs over it **keeping this PC's settings** (the package's appsettings.json is never extracted), leaves a note, and starts the new agent, which says "Updated to x" once. If the install fails, the old agent is started again and says why.
- [x] Build times: the agent exe carries its UTC build time (`BuildTime` assembly metadata); deploy.ps1 writes a third, UTC line to version.txt; `AgentPackageInfo` gained `BuiltAt`. Without them a Pi carrying an older build than the PC (as now: Home is ahead of the Pi between deploys) would be offered as an "update".
- [x] Only the installed copy updates itself: a development build run from elsewhere sees the offer but never installs.
- [x] Tests: newer-only rule, check with the agent token, up to date / no package / Pi down (the offer stays), a download with the wrong hash installs nothing, a matching one goes on to the installer, a development build never installs, extraction leaves the settings out, the installer's note said once, the notification gate (9 tests); the Pi reports the build time (1).
- [x] **Found on Home, 2026-11-26:** the first self-updating build was offered the Pi's older package (built before version.txt had a build time; the rule then said "no times: a different build counts"), and Update now downgraded Home to it. The mechanism itself worked end to end (download, hash check, install over the running agent in about a second, settings kept). Fixed: a package without a build time is never offered.
- [x] **Tried for real on Home, 2026-11-26:** a newer build deployed to the Pi was offered within a second of the hub reconnecting ("Update ready: 0.1.0+265eaff"); Update now took Home from 0635a9b to 265eaff, the new agent started at once and said "Updated to 0.1.0+265eaff"; settings, launchers and panels carried over. The next deploy (da0adf3, with About & logs) was offered the same way.

**As built:** [Updates/UpdateService.cs](../../src/DeskDashboard.KvmAgent/Updates/UpdateService.cs), [Ui/Notifications.cs](../../src/DeskDashboard.KvmAgent/Ui/Notifications.cs), `Program.InstallCli` (`--keep-config`, `--after`, `--updated`). **Decision changed:** notifications are the agent's own small window above the tray (in its theme, without taking focus, gone after 8 s unless the pointer is on it), not Windows toasts: toasts through the Community Toolkit need the agent to target a Windows SDK, which adds the WinRT projection to the exe, working against 8.10's size goal for a handful of notices. They don't go to the notification centre.

### 8.10 Remove WinForms ✅
- [x] `UseWindowsForms` off (agent and its tests); the old editor (Launchers & Panels form, Panels and Integrations pages, app picker, key recorder) and the WinForms tray deleted; the message-box installer gone.
- [x] `AgentWindow` is plain Win32 (`RegisterClassEx`/`CreateWindowEx`, a `WndProc` on the UI thread that Avalonia's message loop dispatches): USB device-interface notifications, display state, suspend/resume, session end (`WM_QUERYENDSESSION`, replacing `SystemEvents.SessionEnding`), the hotkey. A hidden top-level window (`WS_POPUP`, tool window), not message-only as planned: suspend/resume and session end are broadcast to top-level windows only.
- [x] WinForms' `Keys` names became the agent's own `Keys` enum (generated from WinForms: codes 1–0xFE, same names and aliases), so hotkeys, Keys actions and recorded keys read and write the same text.
- [x] System.Drawing stays, as the System.Drawing.Common package (no WinForms): `IconExtractor` (icons to PNG) and the tray icon's drawing (`TrayArt`, now a PNG for Avalonia's tray icon).
- [x] Per-monitor DPI from an app manifest (WinForms' `ApplicationHighDpiMode` went with it; the hidden window exists before Avalonia starts).
- [x] **Exe 61.9 MB → 49.2 MB** (below the 51.3 MB of the WinForms-only agent before Phase 8). 188 tests pass without WinForms; installed on Home: starts cleanly (no notification-registration warnings), hub connected, 50 MB working set.
- [x] Tried by hand on Home: the hotkey, a KVM switch, display off and on, sleep (2026-11-27).
- [x] **Found in the exit test: Exit and Restart never ended the agent** (since 8.2; updates worked only because the installer kills the old process). After the UI loop ended, the clean-up awaited on the UI thread, whose SynchronizationContext is Avalonia's dispatcher, which no longer runs: it waited forever. Now the clean-up runs on the thread pool with a 5 s deadline, and a last-resort exit follows. Also new: a **stop** signal (a named event; `KvmAgent.exe stop`), which the installer now uses before killing, so a replaced agent sends its goodbye report. Checked on Home: `stop` ends the agent in 0.4 s with "KvmAgent stopped" in the log.

### 8.11 On both PCs: exit test
- [x] Home: updates from the Pi with one click (four times, 2026-11-26); rename, launchers, panels and integrations edited in the window.
- [x] **Work:** installed from its package with the wizard.
- [x] **Both:** in Settings, the hotkey changed and Reset, the KVM devices list (Find devices), the tray icon off and back (Start menu entry), a timing value changed and **Restart** (which found the shutdown hang, fixed in 0837c6c), the connection check.
- [x] **Both:** a newer build deployed to the Pi (0837c6c) and taken with **Update now**.
- [x] **Home:** the hotkey, a KVM switch, display off and on, and sleep still reported after WinForms went (8.10).

**Exit test passed 2026-11-27.**

## Results

| Item | Value |
|---|---|
| Agent exe size before / after | 51.3 MB (WinForms) → 61.8 MB with Avalonia added (8.2; WinForms still in) → **49.2 MB** without WinForms (8.10) |
| Agent start time before / after | |

## Notes and surprises

- **WinForms and Avalonia in one project clash on names** (`Application`, `Button`, `Control`, `Color`, `Orientation`…): the UI files aliased them until WinForms went (8.10); the aliases stay as short names. A `using` alias can't beat a type in an enclosing namespace, so the old `TrayIcon` class had become `LegacyTrayIcon` (now `TrayArt`, drawing only).
- **The flyout first opened mid-screen:** with `SizeToContent` the window's height isn't known until after its first layout, so it was placed using a default height. It's now placed with the last known size before showing, and placed again on every size change while visible. The header icons use the Windows icon font (Segoe Fluent Icons, falling back to MDL2 Assets) rather than emoji and arrows, so they line up. Tray clicks were tried by hand on Home on 2026-11-26: the flyout works.
- **WinUI resource names** (`CardBackgroundFillColorDefaultBrush` and friends) don't exist in Avalonia's Fluent theme; the agent defines its own light/dark tokens from the agent design.

## Docs to update when done

| Doc | What changes |
|---|---|
| [05-kvm-agent.md](../05-kvm-agent.md) | ✅ UI as built; install, self-update, uninstall |
| [agent-design/README.md](../agent-design/README.md) | ✅ Status: built; § As built lists the differences from the mockups |
| [docs/agent-install.md](../../docs/agent-install.md) | ✅ The wizard, Settings, updates, uninstall, tray |
| [10-web-admin.md](../10-web-admin.md) | ✅ The agent-token endpoints (package info and download, rename) |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | ✅ Decisions changed while building |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 8 (after the exit test) |
