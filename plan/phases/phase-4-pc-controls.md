# Phase 4: PC Controls: volume, mute, and launchers

**Status:** ✅ Done (2026-11-25) · **Roadmap:** [07-roadmap.md § Phase 4](../07-roadmap.md)

## Goal

A second page on the panel controls whichever PC has the KVM: its volume (a slider that follows changes made on the PC), mute, and that PC's own launchers. Launchers are configured on each PC, in the agent's editor, and the Pi only ever sends their ids.

**Exit criteria (from the roadmap):** while on Work, tap Zoom on the panel and Zoom opens on Work. Drag the volume slider and Work's volume follows. Switch to Home, and the panel shows Home's own launchers.

## Prerequisites

- Phase 3: both agents installed and connected over the hub (`/hubs/agent`), per-machine tokens, `KvmStateService` (which PC is selected), the admin site's per-PC agent package (how both PCs get the new agent).
- Design: [design/02 § Tile](../design/02-components.md#tile-launcher-and-panel-button), [§ Volume row](../design/02-components.md#volume-row), [§ Page dots](../design/02-components.md#page-dots), [design/03](../design/03-screens-and-flows.md) (Home ⇄ PC Controls by swipe, 30 s idle back to Home), mockups [04-pc-controls](../design/mockups/04-pc-controls.html) and [10-agent-editor](../design/mockups/10-agent-editor.html).
- [05 § Command channel](../05-kvm-agent.md#command-channel-pi--pc) and [11 § Action types](../11-context-panels.md#action-types-shared-with-launchers).

## Task order

```mermaid
flowchart TD
    C["4.1 Contracts: commands, audio, launchers"] --> A1["4.2 Agent: volume and mute"]
    C --> A2["4.3 Agent: action model, launchers, icons"]
    A2 --> E["4.4 Agent: Launchers editor"]
    C --> S["4.5 Pi: PcControlService"]
    A1 --> S
    A2 --> S
    P["4.6 Panel: pages, swipe, page dots"] --> W["4.7 PC Controls widget"]
    S --> W
    S --> AD["4.8 Admin PC Controls page"]
    W --> X["4.9 On the panel, exit test"]
    E --> X
    AD --> X
```

4.6 (pages) has no dependencies and can be done first, on the dev PC.

## Tasks

### 4.1 Contracts: commands, audio state, launcher lists ✅

**Why:** the Pi ⇄ PC messages for this phase, shared by both sides.

**Steps:**
- [x] `AudioStateDto(int Volume, bool Muted, string? DeviceName)`; agent → Pi `Audio(AudioStateDto)` on connect and on every change.
- [x] `LauncherDto(string Id, string Name, string? IconHash, bool OnPanel)` and `LauncherListDto(IReadOnlyList<LauncherDto>)`; agent → Pi `Launchers(...)` on connect and when `launchers.json` changes. Icons go once per hash: `Icon(string hash, byte[] png)` (64–96 px PNG), cached on the Pi by hash.
- [x] Pi → agent commands as **SignalR client results** (`Clients.Client(id).InvokeAsync<T>`): `SetVolume(int)`, `StepVolume(int)`, `SetMute(bool)`, `ToggleMute()`, `Launch(string id)`, each returning `CommandResult(Ok | Refused | NotFound | Failed, string? Message)`.
- [x] Round-trip tests.

**As built:** [PcControl.cs](../../src/DeskDashboard.Contracts/PcControl.cs) (`AudioStateDto`, `LauncherDto`, `LauncherListDto`, `IconDto`, `CommandResult` with `CommandOutcome` Ok / Refused / NotFound / Failed / Offline / Timeout, each with validation), `IAgentHub` gains `Audio`, `Launchers`, `Icon`; `IAgentClient` gains `SetVolume`, `StepVolume`, `SetMute`, `ToggleMute`, `Launch` (client results). The Pi-side store came forward from 4.5: `PcControlState` (Core) keeps each PC's audio and launchers, caches icons in `<DataDir>/icons/<hash>.png` (hash = 16 hex, so no path tricks), forgets the audio (not the launchers) when a PC goes offline. The hub accepts messages up to 1 MB (icons as base64; the default 32 KB would reject them). 8 tests (contracts and state) and 1 hub test with a 100 KB icon. The installed v0.1.0 agents keep working: the Pi sends no commands until 4.5.

### 4.2 Agent: volume and mute ✅

**Why:** the panel's slider and mute act on the PC's default output device, and follow changes made on the PC.

**Steps:**
- [x] Core Audio through a **thin COM interop** instead of NAudio (see Decisions).
- [x] Set, step (±5 %), mute; `OnVolumeNotification` pushes changes (debounced to ~10/s); follow default-device changes (`IMMNotificationClient`): speakers → headset re-subscribes and pushes the new device's state.
- [x] Ignore the echo of our own changes (or let it through: the Pi only displays it).
- [x] Tests for the command handling with a fake endpoint; check by hand that the Windows volume flyout and the panel stay in step.

**Record:** command → audible change latency, change on the PC → panel latency.

**As built:** [Audio/CoreAudio.cs](../../src/DeskDashboard.KvmAgent/Audio/CoreAudio.cs) (`IMMDeviceEnumerator` default render endpoint, `IAudioEndpointVolume` scalar volume and mute with its change callback, `IMMNotificationClient` re-attaching on default-device changes, the device's friendly name), created on a thread-pool (MTA) thread. [Audio/AudioService.cs](../../src/DeskDashboard.KvmAgent/Audio/AudioService.cs): the commands (clamped, ±step), pushes coalesced to one per 100 ms ending with the latest state, a forced push on every hub (re)connect; our own changes echo back as a push, which is fine (the Pi only displays it). `PiConnection.RegisterCommands` answers the Pi's `SetVolume`/`StepVolume`/`SetMute`/`ToggleMute`/`Launch` client results (Launch says NotFound until 4.3). New CLI `KvmAgent volume [n|mute|unmute]`. Pi: `GET /api/v1/pc/{id}` (Control) returns what it knows. 4 tests.

**On Home (2026-11-25):** reads "Speakers (Stage V2): 24%"; set 25 and back. Home's installed agent updated from the Pi's package: the Pi shows Home's audio, and a change on the PC reached the Pi's state in well under 0.3 s. Commands from the Pi are tested in 4.5; the headset switch in 4.9.

### 4.3 Agent: action model, launchers, icons ✅

**Why:** launchers are the first user of the shared action model; Phase 5's context panels reuse it ([11 § Action types](../11-context-panels.md#action-types-shared-with-launchers)).

**Steps:**
- [x] Action model: `Launch` (path or target + arguments + `IfRunning`), `Url`, `Keys` (chords, scan codes), `Text`, `Volume`, `Mute`, `Multi` (a sequence with delays). Executors for all of them; Phase 4's launchers use Launch and Url.
- [x] `launchers.json` in the config folder (`%LOCALAPPDATA%\DeskDashboard\KvmAgent\`), watched and reloaded; schema per [05 § Program launchers](../05-kvm-agent.md#program-launchers-separate-for-each-pc), plus `OnPanel` (panel or "More" only).
- [x] Launch through `ShellExecute`: exe, `.lnk`, URLs and URI schemes, `shell:AppsFolder\<AUMID>`, folders. `IfRunning`: `Launch` / `Activate` (bring the window forward; see R29) / `Ignore`.
- [x] **Unknown ids are refused** (`NotFound`); the Pi never sends paths.
- [x] Icons: `IShellItemImageFactory` at 96 px → PNG, hashed (SHA-256, first 16 hex); `"Icon": "path.png"` overrides.
- [x] Tests: id lookup and refusal, `IfRunning`, json reload, Multi sequencing (fake executors).

**As built:** `Actions/` ([AgentAction.cs](../../src/DeskDashboard.KvmAgent/Actions/AgentAction.cs): the JSON shape is an object whose type key carries the value, plus options; `KeyChord` parsing; [ActionRunner.cs](../../src/DeskDashboard.KvmAgent/Actions/ActionRunner.cs): every action ends in a `CommandResult`, Multi stops at the first failure, Chat is Enter → text → Enter; [InputSender.cs](../../src/DeskDashboard.KvmAgent/Actions/InputSender.cs): `SendInput`, virtual keys or scan codes, Unicode text). `Launchers/` ([LauncherStore.cs](../../src/DeskDashboard.KvmAgent/Launchers/LauncherStore.cs): launchers.json next to the config, watched, a bad edit keeps the last good list; [ShellLauncher.cs](../../src/DeskDashboard.KvmAgent/Launchers/ShellLauncher.cs): unknown id → NotFound, missing file → Refused, `IfRunning` for exe and .lnk targets, Activate falls back to launching if Windows refuses focus (R29), `IShellOps` seam; [IconExtractor.cs](../../src/DeskDashboard.KvmAgent/Launchers/IconExtractor.cs): `IShellItemImageFactory` at 96 px with alpha; [LauncherPublisher.cs](../../src/DeskDashboard.KvmAgent/Launchers/LauncherPublisher.cs): icons before the list, all icons on reconnect, new ones on change). The icon id is a hash of the target, icon override and the files' size and date, not of the PNG: the shell's rendering isn't byte-for-byte repeatable, so PNG hashes gave the Pi a new file after every restart. Shell work runs on an STA thread. CLI: `launchers [--icons folder]`, `launch <id>`. 40 tests (actions, runner, store, launcher rules, publisher).

**On Home (2026-11-25, in a temp folder, Home's real config untouched):** icons for an exe (Notepad), a Store app (Calculator), a folder and even a URL (the browser's icon), correct orientation and transparency; launching Notepad twice with `Activate` brought the first window forward; a missing exe was refused and an unknown id got NotFound. Through the Pi: `GET /api/v1/pc/home` showed the audio and the five launchers, and the four icons were cached in `/var/lib/deskdashboard/icons`.

### 4.4 Agent: "Launchers & Panels…" editor ✅

**Why:** launchers are configured on each PC and only there; editing JSON by hand shouldn't be required ([mockup 10](../design/mockups/10-agent-editor.html)).

**Steps:**
- [x] Tray menu → **Launchers & Panels…** opens a small WinForms window (one instance).
- [x] List with icon, name, target; add by **browsing** for an exe or `.lnk`, **picking a Start-menu app** (`shell:AppsFolder` enumeration, Store apps included), or typing a **URL**; edit name and arguments; `IfRunning`; **reorder** (the order is the panel's order); "on panel" vs "More only"; **Test** launches it now.
- [x] Saves `launchers.json` atomically; the watcher pushes the new list to the Pi.
- [x] The Panels tab is a placeholder until Phase 5.

**As built:** [Editor/LauncherEditorForm.cs](../../src/DeskDashboard.KvmAgent/Editor/LauncherEditorForm.cs) (side list with Launchers and a disabled Panels entry, the launcher list with icons, a properties pane: name, target + Browse, arguments, "If it's already running", "Show on the panel", icon + Browse/Clear, the id the panel sends) and [Editor/AppPickerForm.cs](../../src/DeskDashboard.KvmAgent/Editor/AppPickerForm.cs) (the Start menu's `shell:AppsFolder` list through Shell.Application, desktop and Store apps, a filter box, icons loaded four at a time). An explicit **Save** (Ctrl+S, prompt on close) rather than saving every keystroke, so a half-typed path never reaches the panel; a hand edit of launchers.json is picked up unless there are unsaved changes. **Test** runs the edited entry before saving (`ShellLauncher.Run`, not reachable from the Pi). Follows the system's light or dark theme (`Application.SetColorMode`, experimental in WinForms; the list has no column headers because dark mode draws them blank). Also `KvmAgent editor` opens it without the tray.

**On Home (2026-11-25, temp folder):** screenshots in dark mode after fixing an overflowing toolbar and properties pane; the picker listed this PC's desktop and Store apps with icons; adding 7-Zip from it and pressing Ctrl+S wrote `7-zip-file-manager` with its `shell:AppsFolder\{…}\7-Zip\7zFM.exe` target to launchers.json.

### 4.5 Pi: `PcControlService` ✅

**Why:** one place on the Pi that knows each PC's volume and launchers and sends commands to the right PC.

**Steps:**
- [x] Per machine: latest `AudioStateDto`, launcher list, icon cache (`<DataDir>/icons/<hash>.png`, served at `/api/v1/icons/{hash}` for the admin site).
- [x] Target: the selected PC by default, or an explicit one (the widget's long-press). Commands to an offline PC fail fast with a message; nothing is queued.
- [x] Hub: track each machine's connection id(s); call the newest; 5 s timeout per command.
- [x] Optional HTTP: `POST /api/v1/pc/{machineId}/volume|mute|launch/{id}` (Control policy) for testing and Stream Deck-style use.
- [x] Tests: routing to the selected PC, explicit target, offline refusal, unknown launcher id refused by the agent and surfaced, state updates.

**As built:** `IPcControl` (Core, so the widget needn't know SignalR) and [PcControlService](../../src/DeskDashboard.App/Kvm/PcControlService.cs) (App): target = the given PC or the selected one (confirmed or inferred); unknown PC → Refused, offline or unconnected → Offline at once ("Work is asleep"), no answer in 5 s → Timeout, a dropped connection or an agent without the command → Failed. `AgentConnections` tracks each PC's hub connections and commands go to the newest. HTTP: `POST /api/v1/pc/{id|selected}/volume/{n}`, `/volume/step/{d}`, `/mute/{on|off|toggle}`, `/launch/{launcherId}` (Control policy, typed results so an anonymous caller gets 401). The icon cache and `GET /api/v1/pc/{id}` came earlier (4.1, 4.2). 5 tests with a fake agent on the hub (routing, the PC's own answer, offline/unselected/unknown, timeout, HTTP).

**On the Pi (2026-11-25):** Home updated from the package. `POST /api/v1/pc/home/volume/25` then `/24`: Ok in **86 ms and 29 ms**, Home's volume followed; `launch/zoom` came back as Home's own `NotFound: No launcher 'zoom' on this PC.`; Home's real (empty) launcher list replaced the 4.3 test list. Work answered a harmless `volume/step/0` with Ok and reports its audio (Realtek, 70 %), so its installed agent already has 4.2's volume support.

### 4.6 Panel: pages, swipe, page dots *(brought forward from Phase 6)* ✅

**Why:** PC Controls lives on page 2 ([design/03](../design/03-screens-and-flows.md)): Home ⇄ PC Controls.

**Steps:**
- [x] Horizontal swipe on the page area (custom recogniser: > 60 px horizontal, mostly horizontal, < 600 ms), 300 ms slide with the design's ease, snaps; taps and long-presses inside widgets still work.
- [x] Page dots per [design/02 § Page dots](../design/02-components.md#page-dots); tapping them goes to the next page.
- [x] 30 s without input on another page → back to Home.
- [x] Layout: page `controls` = KVM (300 px, compact) + `pc-controls` (*).
- [x] Check on the Pi that the slide holds 60 fps (the design checklist item that moved to this phase), else fall back to a short fade.

**As built:** [PagesHost and PageDots](../../src/DeskDashboard.App/Views/PagesHost.cs) (App) and `DashboardViewModel` navigation (`GoTo`, `NextPageWrapping`, `GoHome`, `NoteActivity`, a 30 s idle timer that only runs off Home). Every page sits in one horizontal strip; a drag over 16 px that is at least 1.5× more horizontal than vertical captures the pointer (so the widget underneath loses its tap and long-press), past 60 px it turns the page, otherwise it springs back; the ends resist (30 %). The dots' tap area is ~24 px tall around 6 px dots. New layout page `controls`: a second KVM instance at 300 px + a placeholder for PC Controls (4.7). `POST /api/v1/ui/page/{n}` (Control) shows a page, for testing and the admin site. 3 tests (navigation, the idle return with fake time, Home never times out).

**60 fps check (the design checklist item):** a frame counter logs each slide. The first version slid with a UI-thread `DoubleTransition` on a `TranslateTransform`: **39–52 fps on the Pi** after warm-up, dips to 20. Moving the strip by layout and letting a **compositor implicit animation** on the visual's Offset do the slide gives **20–22 frames per 300 ms slide, 62–69 fps** (every render tick; the panel runs at 57.7 Hz). On the dev PC: drag, mid-drag, page 2, dots tap (wraps to Home), and the 30 s return all checked by screenshot.

### 4.7 PC Controls widget ✅

**Steps:**
- [x] Target header (PC name in its accent), volume row per [design/02 § Volume row](../design/02-components.md#volume-row) (mute 72, −/+ 64, slider fills, 40 px value; drag anywhere on the 56 px row; ≤ 10 updates/s, final value on release), launcher tiles (120 px, the PC's icons, ✓ / ⚠ corner badge for 1.5 s), **More** overlay (104 px tiles, two rows, scrolls sideways past 18).
- [x] Follows the KVM selection; **long-press the PC name** targets the other PC without switching (with a clear "Controlling Home" header) until the next KVM switch or 30 s idle.
- [x] Asleep or offline target: controls at 35 % with the reason ("Work is asleep"), never hidden.
- [x] Widget tests (headless): states, throttled slider, tap → `Launch(id)`, long-press target swap.

**As built:** [src/DeskDashboard.Widgets/PcControls](../../src/DeskDashboard.Widgets/PcControls): `PcControlsWidgetViewModel` (type `pc-controls`; options `Target`, `MaxLaunchers`, `ShowVolume`), the view, `LauncherTileFace`, `MoreLaunchersViewModel`/view, shared button and tile styles; `VolumeSlider` in Core (custom-drawn, the whole 56 px row is the hit area). The slider opts out of page swiping with a new `ui:Swipe.NoSwipe` attached property that `PagesHost` checks, so dragging it never turns the page. Volume changes are optimistic, and the PC's own pushes are ignored for 0.8 s after a local change so the thumb doesn't jump back mid-drag. The view sets `TileCapacity` from its width; More appears only when something doesn't fit (or is "More only") and lists every launcher in two rows filled left to right. An unknown volume shows "–" (never another PC's number); an online PC with no launchers shows a hint pointing at the tray editor. The long-press override lapses on a KVM switch or after 30 s without a command. New icons: volume, volume-x, minus, plus, check, more. 11 tests.

**Checked (2026-11-25):** on the dev PC with a real agent (Home's real volume, ten test launchers with real icons): the page, the More overlay (after fixing clipped two-line names), the long-press to Work (dimmed, "Work is offline · controls unavailable", volume "–"); a negative margin that clipped the left edge was removed. On the Pi, by `/api/v1/screenshot` with an agent token: the page with Home's 24 % and the empty-launchers hint.

### 4.8 Admin PC Controls page ✅

**Steps:**
- [x] Tabs for Home and Work: launchers read-only (icon, name, on panel or More), volume and mute with test buttons, test-launch per launcher.
- [x] The KVM page flags an agent older than the package on the Pi ("update available: download the package and run install.cmd"), since both agents need the Phase 4 version.

**As built:** [PcControls.razor](../../src/DeskDashboard.Admin/Components/Pages/PcControls.razor) (`/pc`, "PC Controls" in the menu): a tab per PC with online state, "Has the KVM", agent version; volume with the device name, mute, −/+, a slider and the value; launchers read-only (icon from `GET /api/v1/icons/{hash}`, name, id, panel or More) with **Test launch**. Agent builds now report `0.1.0+<short commit>` (`AgentVersion` in Contracts, from the informational version); the KVM page shows **update available** when a PC's agent differs from the package on the Pi. 9 tests for the version rules.

**On the Pi (2026-11-25):** after a full deploy and updating Home from the package, Home reports `0.1.0+f3f8f3b` (the package's build, no flag) and Work still `0.1.0` (flagged). `/pc` redirects to sign-in when signed out; a missing icon is 404.

### 4.9 On the panel, and the exit test ✅

- [x] Update both agents from the admin site's package.
- [x] Set up Zoom (Work) and a few launchers on Home in the editor.
- [x] **Exit test:** on Work, tap Zoom on the panel → Zoom opens on Work. Drag the slider → Work's volume follows (and the Windows flyout agrees). Switch to Home → the panel shows Home's launchers.
- [x] Volume keys on the PC move the panel's slider; muting on the PC shows on the panel.
- [ ] Headset unplugged/plugged: the panel follows the default device. *(Not tested on the panel; the default-device re-attach is in `CoreAudio`. Check when a headset is to hand.)*
- [x] Swipe between pages, 30 s back to Home, 60 fps slide.

**Checked by you (2026-11-25):** Work updated from the admin site's package by double-clicking `KvmAgent.exe` (SentinelOne no longer objected after IT's exception), Zoom added in the editor and launched from the panel (the Pi logged `work launch zoom: Ok`, then `Ok (Brought Zoom to the front.)` for the second tap); the slider and −/+ on Work change Work's volume and the Windows flyout agrees; switching the KVM to Home shows HOME on page 2 with Home's own state. Both agents report build `0.1.0+0ad2a7e`.

## Results

| Item | Value |
|---|---|
| Panel launch tap → app window appears (Work) | Zoom opened on Work from a panel tap; a second tap brought the running window forward |
| Slider drag → audible change | Command → PC volume set: 29–86 ms (API, Home); panel in 4.7 |
| Volume key on the PC → panel updates | Change on the PC → Pi state < 0.3 s (panel in 4.7) |
| Page slide frame rate on the Pi | 62–69 fps (compositor animation); 39–52 fps with a UI-thread transition |
| Agent memory with audio and launchers (Home / Work) | Not re-measured (Phase 3: 25 MB private on Home) |
| Pi RSS with both agents and icons cached | Not re-measured this phase |

## Decisions made

| Decision | Value | Reason |
|---|---|---|
| Multi-page swipe | Brought forward from Phase 6 | PC Controls lives on page 2 |
| Commands | SignalR client results with a `CommandResult` | The panel shows ✓ / ⚠ from the PC's own answer |
| Agent install | The agent installs itself (Task Scheduler COM API); no batch file or PowerShell in the package | SentinelOne on the Work laptop quarantined `install.cmd`; IT approved the agent itself |
| Agent build ids | `0.1.0+<short commit>`; the KVM page flags agents that differ from the package | Every build used to report `0.1.0` |
| Core Audio | Thin COM interop, not NAudio | NAudio's 3.x line had four releases in ten days (Oct 2026) and its API differs from what I could verify; the interop is ~200 lines and adds no dependency |

## Notes and surprises

- **The page slide missed frames on the Pi** (4.6): a UI-thread transition ran at ~40 fps. A compositor implicit animation on the strip's Offset (placed by layout) runs on the render thread at full rate.
- **`KvmAgent.exe --config x` showed the help and exited** (4.3): the command was taken as the first argument that isn't an option, so the config path became the "command". Now the command is `args[0]` unless it's an option.
- **Work's endpoint protection (SentinelOne) quarantined `install.cmd`** (found by you): a downloaded batch file that starts PowerShell with `-ExecutionPolicy Bypass` is a classic malware pattern, whatever the script does. The agent now **installs itself**: double-click `KvmAgent.exe` in the unzipped package (or `KvmAgent install`); it copies itself, saves the config, registers the per-user task through the Task Scheduler COM API (same laptop-safe settings), sends a test report and starts. `install.cmd` and `install-agent.ps1` are gone; the package is the exe, the config and a README. You asked IT to approve the agent on the Work laptop, which is the right route on a managed device. Two bugs found testing on Home: Task Scheduler reports a missing task as `FileNotFoundException` (not `COMException`), and a just-stopped agent holds its folder briefly (the uninstall now retries).
- **The installer couldn't find its own files in some folders** (found by you): PowerShell treats `[` `]` in paths as wildcards, so from a folder like `agent [work]` `Test-Path` said KvmAgent.exe wasn't there. Every path in `install-agent.ps1` is now `-LiteralPath`; checked from folders with brackets and with spaces.

## Exit criteria

- [x] While on Work, tap Zoom on the panel and Zoom opens on Work. **Passed 2026-11-25.**
- [x] Drag the volume slider and Work's volume follows. **Passed 2026-11-25.**
- [x] Switch to Home, and the panel shows Home's own launchers. **Passed 2026-11-25.**

## Docs to update when done

| Doc | What changes |
|---|---|
| [04-widgets.md](../04-widgets.md) | PC Controls as built |
| [05-kvm-agent.md](../05-kvm-agent.md) | Audio, launchers, editor, action model as built |
| [11-context-panels.md](../11-context-panels.md) | Action model as built (what Phase 5 starts from) |
| [10-web-admin.md](../10-web-admin.md) | PC Controls page as built |
| [design/02-components.md](../design/02-components.md) | Any spec changes found on the panel (slider, tiles, page dots) |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | R29, R30 |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 4; move "Multiple pages with swipe" out of Phase 6 |
