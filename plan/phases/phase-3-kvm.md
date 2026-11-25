# Phase 3: KVM detection, agent, and control

**Status:** ✅ Done (2026-11-25) · **Roadmap:** [07-roadmap.md § Phase 3](../07-roadmap.md)

## Goal

The panel always shows which PC has the keyboard and mouse, and whether each PC is awake, has its display off, is asleep or is offline. Tapping the other PC on the panel switches the KVM and confirms it. A hotkey on either PC does the same.

**Exit criteria (from the roadmap):** tapping **Work** on the panel switches the KVM and confirms within about 5 s (a PC sees its USB change 2.5–3 s after the press; Phase 0.7). The hotkey on either PC switches it. The panel always shows the right PC.

## Prerequisites

- Phase 0.7 hardware in place: PC817C module on GPIO17 (pin 11) and GND (pin 9), output on the Control cable's red (+3 V) and black wires. 200 ms pulses, ≥ 3 s apart, 20/20 toggles ([09](../09-kvm-control-hardware.md#interface-circuit-parts-purchased-35-mm-trs-cable--optocoupler)).
- Phase 0.8 detection values ([05 § Configuration](../05-kvm-agent.md#configuration)): present = any of `05E3:0610` (KVM hub), `046D:C52B` (receiver), `1A2C:4324` (keyboard); 1 s debounce; a burst of 2 notifications 2–3 s after a press. Asleep = display off on both PCs, plus Suspend where it arrives (Home only).
- The `deskdashboard` user is already in the `gpio` group (setup.sh and the unit's `SupplementaryGroups`).
- Phase 2's admin site, `SettingsStore` and `IOptionsMonitor` live reload. The Home layout already reserves the `kvm` slot (360 px, a placeholder today).
- Spike code to reuse: [spikes/UsbDiscover](../../spikes/UsbDiscover) (WMI snapshot, `WM_DEVICECHANGE` on a hidden window with an explicit `CreateHandle()`, display-state and power notifications).

## Task order

```mermaid
flowchart TD
    C["3.1 Contracts"] --> S["3.2 KvmStateService"]
    C --> H["3.3 Agent auth, API, hub"]
    S --> H
    S --> W["3.4 KvmSwitchService + GPIO"]
    H --> W
    W --> UI["3.5 KVM widget"]
    H --> AD["3.6 Admin KVM page"]
    C --> A1["3.7 Agent: detection, power, CLI"]
    A1 --> A2["3.8 Agent: hub client, hotkey, tray"]
    H --> A2
    AD --> I["3.9 install-agent.ps1, both PCs"]
    A2 --> I
    UI --> E["3.10 On the panel, exit test"]
    I --> E
```

The Pi side (3.2–3.6) can be built and tested on the dev PC with the fake switch driver and `tools/fake-agents.http`, before any agent exists.

## Tasks

### 3.1 `DeskDashboard.Contracts` ✅

**Why:** the Pi and the agent must agree on the wire format, and the agent shouldn't reference the Pi's assemblies.

**Steps:**
- [x] New `src/DeskDashboard.Contracts` (`net10.0`, no dependencies): `KvmReport`, `ReportReason`, `MachinePowerState`, `KvmStateDto` (what `/kvm/state` and the hub broadcast), `SwitchResult` (`Confirmed`, `AlreadySelected`, `Unconfirmed`, `Refused` + reason).
- [x] Hub method names as constants and two interfaces: `IAgentHub` (agent → Pi: `Report(KvmReport)`, `Toggle()`) and `IAgentClient` (Pi → agent: `State(KvmStateDto)`; later phases add commands).
- [x] `ContractsJsonContext` (System.Text.Json source generation, camelCase, enums as strings).
- [x] Round-trip tests.

**Done when:** both the App and the agent can reference it, and JSON round-trips.

**As built:** [src/DeskDashboard.Contracts](../../src/DeskDashboard.Contracts) (`Kvm.cs`, `AgentHub.cs` with `KvmRoutes`, `ContractsJsonContext`). `MachinePowerState` starts at `Offline` (the default). `KvmReport.InputPresent` (keyboard or mouse) is computed, not sent. 9 tests in `ContractsTests`.

### 3.2 `KvmStateService` (Pi) ✅

**Why:** the selection and power-state rules are the heart of the feature. They're pure logic, so they get thorough unit tests with `FakeTimeProvider`.

**Steps:**
- [x] `KvmOptions` (section `Kvm`): `StaleAfterSeconds` 45, `Machines` (`Id`, `DisplayName`, `Accent`, `Port`; defaults Home = 1, Work = 2), `Switch` (`GpioPin` 17, `PulseMilliseconds` 200, `LockoutMilliseconds` **3000**, `ConfirmSeconds` 5, `MaxPulses` 2). *(Fixes 04's stale 1500 ms lockout.)*
- [x] Keep the latest report per machine with the time received; online/offline from `StaleAfterSeconds` and from hub connect/disconnect.
- [x] Power state machine and selection rules exactly as [04 § KVM](../04-widgets.md#kvm-kvm-phase-3): one candidate → selected; two → most recent `Change` wins, flagged ambiguous; none, with one online and absent and the other offline → the offline one, inferred ("asleep?"); otherwise unknown.
- [x] `DisplayOff` and `Suspend` both map to "asleep" for the screen-power rule later (Phase 6), but stay distinct for display.
- [x] Persist the last state to `<DataDir>/kvm-state.json` (atomic write, on change only), and load it at startup as "last known" until fresh reports arrive.
- [x] `Changed` event; a `Snapshot` record for the widget, admin page and hub broadcast.
- [x] Tests: every row of the selection flowchart and every power transition, stale timeout, ambiguity, persistence round trip, unknown machine ids rejected.

**Record:** nothing on hardware. **Done when:** the tests cover the 04 diagrams.

**As built:** [src/DeskDashboard.Core/Kvm](../../src/DeskDashboard.Core/Kvm) (`KvmOptions`, `KvmStateService` behind `IKvmState`; `Current` is a `KvmStateDto`). Each report is the PC's whole state, so power is derived from the newest report rather than a stored state machine. Three refinements of the 04 diagrams, all tested (24 tests in `KvmStateTests`):
- **Suspend and Shutdown are offline at once** (not after 45 s), and a PC whose last report was **Suspend stays Asleep** while silent: an S3-asleep PC never reports, so "Offline" would be wrong.
- **Unknown keeps the last known PC** in `SelectedMachineId`, so the panel can show it as unconfirmed (after a restart, or with both PCs reporting absent).
- **Writes `kvm-state.json` only when selection, power or presence change**, not on 15 s heartbeats. `Changed` ignores report times too.

Machines stay a config list in port order; the admin page edits them in place rather than removing any (config arrays merge by index).

### 3.3 Agent auth, report API and SignalR hub (Pi) ✅

**Why:** reports and the hotkey must arrive quickly and only from your agents.

**Steps:**
- [x] **Tokens, one per machine** (`Kvm:Machines[].Token`, 32 random bytes, base64url), generated in the admin site. The token identifies the machine, so one PC can't report as the other, and one PC's token can be rotated alone. Compared in constant time.
- [x] An `AgentToken` authentication scheme (`Authorization: Bearer …`) beside the cookie scheme; it sets a `machine` claim. Policy `Agent` for the agent routes; policy `Control` = agent token **or** admin cookie.
- [x] `POST /api/v1/kvm/report` (Agent; the body's `MachineId` must match the token's), `GET /api/v1/kvm/state` (Control).
- [x] SignalR hub `/hubs/agent` (Agent): `Report`, `Toggle`; connect/disconnect feed online/offline at once; the Pi pushes `State` to all agents on every change (the tray icon uses it). Keep-alive 15 s, client timeout 45 s.
- [x] Reports are also accepted for unknown-to-the-layout but configured machines; unknown machine ids → 403.
- [x] Tests with `WebApplicationFactory`-style in-memory hosting: no token → 401, wrong machine → 403, report updates state, hub round trip.

**Record:** report-to-state latency on the Pi (log timestamp vs. receive). **Done when:** `tools/fake-agents.http` (written here) drives the state on the dev PC.

**As built:** [src/DeskDashboard.App/Kvm](../../src/DeskDashboard.App/Kvm): `AgentTokenHandler` (scheme `AgentToken`, `machine` claim, constant-time match, `access_token` query accepted on `/hubs` only), `KvmApi.AddKvmApi()`/`MapKvmApi()`, `AgentHub`, `KvmStateBroadcaster`. An `AgentOrCookie` policy scheme forwards to the token handler when a bearer header is present, else to the cookie, so `Control` endpoints serve both. `/api/v1/screenshot` moved to `Control` too. `KvmMachine.NewToken()` lives in Core for the admin page. Dev tokens `dev-home-token`/`dev-work-token` in `appsettings.Development.json` drive [tools/fake-agents.http](../../tools/fake-agents.http). New test project `DeskDashboard.App.Tests` (TestServer + SignalR client over long polling): 12 tests. The hub's `Toggle` returns `Refused` until 3.4. On the Pi: `kvm/state` and the hub's negotiate return 401 without a token; no machine has a token until the admin page (3.6).

### 3.4 `KvmSwitchService` with GPIO and fake drivers (Pi) ✅

**Why:** the KVM button only toggles, so switching must be closed-loop ([09 § Closed-loop switching](../09-kvm-control-hardware.md#closed-loop-switching)).

**Steps:**
- [x] `IKvmSwitchDriver.PulseAsync`. `GpioKvmSwitchDriver`: `System.Device.Gpio` (libgpiod) on GPIO17, opened at startup and driven low; on Windows or without `/dev/gpiochip0`, `FakeKvmSwitchDriver`, which logs and (in Development) simulates the other PC's reports after 2.5 s so the UI flow can be tested without hardware.
- [x] `SelectAsync(machineId)`: no-op if already selected and confirmed; else pulse, wait up to `ConfirmSeconds` for the target present or the previous PC absent; if the wrong PC is confirmed (state was unknown), wait out the lockout and pulse once more; at most `MaxPulses`. Returns a `SwitchResult`.
- [x] `ToggleAsync()` (hotkey): pulse once, then confirm the same way.
- [x] One switch at a time (a semaphore); the lockout applies across all callers, including the admin page's "Pulse once". Every pulse logged with its reason.
- [x] `POST /api/v1/kvm/select/{machineId}` and `POST /api/v1/kvm/toggle` (Control).
- [x] Tests with a fake driver and `FakeTimeProvider`: confirm, already selected, wrong PC then retry, nothing → unconfirmed, lockout, concurrency.
- [x] On the Pi: `curl` the toggle endpoint twice (even number, ending on Home) and watch the KVM.

**Record:** pulse-to-confirm time. **Done when:** an API call switches the real KVM and the state confirms.

**As built:** `IKvmSwitchDriver`, `IKvmSwitch`, `KvmSwitchService` and `FakeKvmSwitchDriver` in Core; `GpioKvmSwitchDriver` in the App (`System.Device.Gpio` 4.2.0, default `GpioController`, pin opened low at startup, the press itself not cancellable). Confirmation = the target confirmed or inferred, or the previous PC online with no keyboard or mouse (covers an asleep target). A wrong PC is only judged when it's newly confirmed and isn't the previous one. Toggle from an unknown state confirms wherever the press lands. Endpoints `POST /api/v1/kvm/select/{id}` and `/toggle` (`Control`); the hub's `Toggle` calls the service. 13 tests in `KvmSwitchTests` (fake time), 2 more in `KvmApiTests`.

**On the Pi (2026-11-25):** the real agent tokens were generated into `settings.json` (shown on the admin page in 3.6). Two `toggle` calls 10 s apart switched the KVM to Work and back to Home: the KVM keyboard left and returned to this PC (Home), the second time 3.75 s after the request started (~2.7 s after the press, net of SSH and curl), matching Phase 0.7. Both answered `Unconfirmed` because no agent is running yet; confirm times come in 3.10.

### 3.5 KVM widget (panel) ✅

**Why:** the panel's main control.

**Steps:**
- [x] `KvmWidget` replaces the placeholder: two `KvmButton`s per [design/02 § KVM button](../design/02-components.md#kvm-button-kvmbutton) (142 px each, 12 px gap): selected confirmed / inferred, not selected, switching (dashed accent border, static 4 px bar), not confirmed / ambiguous (⚠ + reason), offline (55 %). Power dot colours from the tokens.
- [x] Tap the other PC → `SelectAsync`; "Switching…" then ✓ or "Switched? (unconfirmed)". Tapping the selected PC does nothing.
- [x] Long-press → diagnostics overlay: per machine, last report and reason, power state, agent version, keyboard/mouse flags, connection (hub or HTTP); a **Pulse once** button (two-tap confirm) to resync.
- [x] Widget tests (headless): each visual state from a state snapshot; tap calls the switch service; tapping the selected PC doesn't.

**Done when:** the panel shows the fake-agent states correctly on the dev PC.

**As built:** [src/DeskDashboard.Widgets/Kvm](../../src/DeskDashboard.Widgets/Kvm): `KvmWidgetViewModel` (type `kvm`, `WidgetChrome.None`, replaces the placeholder in the Home layout), `KvmButtonState.From` (a pure mapping from the state snapshot to one button: fill, inferred 70 %, dashed switching border with the static bar, warn border, offline 55 %, state line, dot, glyphs), `KvmDiagnosticsViewModel`. New icons `IconMonitor`, `IconKeyboard`, `IconMouse`. Taps reach the view model through `WidgetHost` (so the tap after a long-press stays swallowed) and the view model picks the button from the tap's height. Two decisions: an **Unknown** selection with a last known PC is *not* filled (fill means confirmed) but gets the warn border and "Last known · not confirmed"; a PC that never reported says "No agent". "Not confirmed · tap to retry" stays until a confirmed report arrives. Checked on the dev PC with the simulating fake driver (screenshots of every state: no agents, Home selected, switching, Work confirmed 2.7 s later, display off, diagnostics). 20 tests in `KvmWidgetTests`.

### 3.6 Admin KVM page ✅

**Why:** names, ports and tokens without SSH, and a config file for each PC's agent.

**Steps:**
- [x] Machines: display name, accent colour, KVM port; saved through `SettingsStore`.
- [x] Per machine: **Generate / Rotate token** (with a warning that the PC's agent must get the new config), **Download agent config** (`appsettings.json` with `MachineId`, `DisplayName`, `DashboardUrl` = the Pi's IPv4 address, `Token`, and the Phase 0.8 device list).
- [x] Live state per machine (same snapshot as the widget), and buttons: Switch to Home, Switch to Work, Pulse once (confirm dialog).
- [x] The Status page gains the KVM card ([10](../10-web-admin.md#pages)).

**Done when:** a downloaded config works unchanged with the agent. *(Checked against the agent in 3.7.)*

**As built:** [Kvm.razor](../../src/DeskDashboard.Admin/Components/Pages/Kvm.razor): live state table (power, keyboard/mouse, last report, connection, agent version; ages tick every 5 s), Switch to Home / Work, Press button once (confirm dialog); per PC: name, port, token (masked with reveal), Generate / Rotate (confirm), Download agent config. The download is `GET /admin/kvm/agent-config/{id}` (admin cookie only, 409 without a token), built by `AgentConfigFile` in Core with the Pi's IPv4 address. **Decision:** no free colour picker. The panel's accents are theme tokens with day and night variants, so the colour follows the port (1 blue, 2 orange). The Status page gained a KVM card. Checked on the dev PC with a throwaway admin password: page 200, download 302 signed out / 200 signed in / 404 unknown PC, select with the cookie confirmed. 3 tests in `AgentConfigFileTests`.

### 3.7 KvmAgent: detection, power, CLI ✅

**Why:** the PCs are the only source of truth for the selection (no status line on the KVM).

**Steps:**
- [x] New `src/DeskDashboard.KvmAgent` (`net10.0-windows`, WinForms, no main window), single-instance by named mutex, config from `%ProgramData%\DeskDashboard\KvmAgent\appsettings.json` with a `%LOCALAPPDATA%` fallback (no admin needed), logs as rolling files in `%LOCALAPPDATA%\DeskDashboard\KvmAgent\logs`.
- [x] `IUsbPresenceDetector`: WMI snapshot of `USB\VID_` devices against the matchers; `WM_DEVICECHANGE` (receiver and keyboard interface notifications) → 1 s debounce → snapshot; a 5 s poll as a safety net. Port from the UsbDiscover spike.
- [x] Power: `GUID_CONSOLE_DISPLAY_STATE` (display on/off/dimmed), `PowerModeChanged` (suspend/resume), `SessionEnding` (shutdown). Each produces a report with the right `Reason`.
- [x] Report logic in a testable class (no Win32): what to send for each event, change detection, heartbeat every 15 s. Tests in `tests/DeskDashboard.KvmAgent.Tests` (`net10.0-windows`).
- [x] CLI: `list`, `discover` (the keypress-free version from Phase 0.8: snapshot, then watch for the burst of changes when you switch with the KVM's own button), `test` (one HTTP report, print the result), `toggle`.

**Record:** detection delay from `WM_DEVICECHANGE` to report. **Done when:** `test` and `list` work on this PC against the Pi.

**As built:** [src/DeskDashboard.KvmAgent](../../src/DeskDashboard.KvmAgent) (`KvmAgent.exe`, a WinExe so logon starts it with no console; the CLI attaches to the parent console, or writes to redirected output). `AgentCore` holds all behaviour with no Win32 (startup, debounce, poll, heartbeat, display/suspend/resume/shutdown, retry of the newest report with 2/5/10/30 s backoff), `AgentWindow` turns the Win32 notifications into calls on it, `WmiPresenceDetector` and `Presence` do the matching (Hub = keyboard and mouse, Keyboard, Receiver/Mouse = mouse), `PiClient` is the HTTP side, `FileLoggerProvider` the rolling logs. Config: `--config`, then `%LOCALAPPDATA%`, `%ProgramData%`, next to the exe; the admin page's download loads unchanged (tested). Reports go over HTTP until the hub client in 3.8. 16 tests in `DeskDashboard.KvmAgent.Tests` (`net10.0-windows`, so CI needs a Windows runner in Phase 7). From PowerShell the CLI needs `| Out-Host` so the prompt waits.

**On this PC (Home, 2026-11-25):** `list` shows the three matchers; `test` → `200 OK in 165 ms`, Pi: Home selected (confirmed). With the agent running, two `KvmAgent toggle` calls: **Home → Work confirmed after 4.07 s** (Home's report of the keyboard leaving confirms Work, which has no agent yet) and **Work → Home after 1.97 s**. The agent saw the USB change, debounced 1 s and reported within ~30 ms. On arrival the receiver and hub enumerate before the keyboard, so the first report can say keyboard no / mouse yes; the 5 s poll sends the keyboard a moment later.

### 3.8 KvmAgent: hub client, hotkey, tray ✅

**Steps:**
- [x] SignalR client to `/hubs/agent` with the bearer token, automatic reconnect with backoff (0, 2, 5, 10, 30 s, then every 30 s); on reconnect send a fresh `Startup`-style full report. If the hub is down, fall back to `POST /kvm/report` for the latest report only (no queue).
- [x] `Suspend` and `Shutdown` reports are best effort with a 1 s timeout.
- [x] Global hotkey `Ctrl+Alt+Win+K` (configurable) → hub `Toggle()`.
- [x] Tray icon (on by default): colour = selected / not selected / Pi unreachable, from the Pi's `State` push; menu: Switch KVM, Send test report, Open config folder, View log, Exit.
- [x] Measure the agent's memory and CPU on both PCs.

**Done when:** pressing the hotkey on this PC switches to Work, and reports keep flowing through a Pi restart.

**As built:** `PiConnection` (SignalR over WebSockets, reconnect 0/2/5/10/30 s then every 30 s forever, first connect retried the same way, HTTP for reports and toggle whenever the hub is down; the Pi's pushed `State` drives the tray), `Hotkey` (parses "Ctrl+Alt+Win+K"; a modifier is required), hotkey registration in `AgentWindow` (`MOD_NOREPEAT`), `TrayIcon` with `TrayStatus` (blue filled = this PC selected, grey = the other PC, amber = unknown, red = Pi unreachable; menu: Switch KVM, Send test report, Open config folder, View log, Exit; double-click switches; a balloon if a hotkey switch isn't confirmed). Every (re)connect sends the full state again. 12 more tests (hotkey parsing, tray state).

**On this PC (2026-11-25):** connected over WebSockets; through a Pi app restart it fell back to HTTP and reconnected 8 s after the app's first frame. **Hotkey Home → Work confirmed in 4.1 s, Work → Home in 3.7 s** (simulated keypresses, ending on Home). Footprint: **25 MB private, 80 MB working set, 0.23 % of one core idle**.

### 3.9 `install-agent.ps1`, agent download from the admin site, both PCs ✅

**Why:** each PC needs the agent installed without admin rights, and getting it onto the Work laptop should be a download from the admin site rather than copying files around.

**Steps:**
- [x] Publish single-file, self-contained `win-x64` (compressed), so the PCs need no .NET install.
- [x] `deploy.ps1` also publishes the agent and copies `KvmAgent.exe` and `install-agent.ps1` to the Pi (`/opt/deskdashboard/agent/`).
- [x] **Admin KVM page: "Download agent package"** per PC: a zip built on the fly with `KvmAgent.exe`, `install-agent.ps1`, that PC's `appsettings.json` (URL, token, devices) and a short README. Admin cookie only (it holds the token). The agent version is shown on the page.
- [x] `deploy/scripts/install-agent.ps1 [-ConfigPath <appsettings.json>] [-Update] [-Uninstall]`: defaults to the `appsettings.json` next to it; `Unblock-File` (downloaded files carry the mark of the web); copies to `%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\`, puts the config in `%LOCALAPPDATA%\DeskDashboard\KvmAgent\`, registers a Task Scheduler task (at logon, current user, restart every 1 min on failure), starts it. No admin rights. Fallback if Task Scheduler is blocked by policy: a Startup-folder shortcut.
- [x] Install on Home (this PC), then on Work from the admin site's download (the Work laptop may have corporate restrictions, see R28).

**Done when:** both agents start at logon and show as online on the panel, and the Work install needed nothing but the admin site.

**As built:** the agent is published single-file, self-contained and compressed (**50 MB**); `deploy.ps1` builds it into the Pi's tarball as `/opt/deskdashboard/agent/` with `install-agent.ps1`, [install.cmd](../../deploy/agent/install.cmd), [README.txt](../../deploy/agent/README.txt) and `version.txt` (`-SkipAgent` keeps the one already there; a full deploy is now 108 MB and ~42 s). `AgentPackage` (Admin) zips those plus the PC's `appsettings.json` on request (`GET /admin/kvm/agent-package/{id}`, admin cookie only; the exe is stored, not recompressed). The KVM page shows the version and has **Download agent package** per PC (config-only download kept). `install-agent.ps1`: unblocks the files (mark of the web), copies, tests a report, registers the task with laptop-safe settings (runs on battery, no 72 h limit, 999 restarts at 1 min), falls back to a Startup shortcut, starts it.

**Work (2026-11-25):** installed by you from the admin site's **Download agent package** with `install.cmd`; no problems with the laptop's policies (R28 didn't bite). **Home (2026-11-25):** installed from a package-shaped folder: test report `200 OK in 145 ms`, task registered (logon trigger for HOME-DESKTOP-PC\mykem, battery and restart settings as above), running from `%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent`. The package download was checked against the dev app (200, 52 MB zip with the five files and Work's config).

### 3.10 On the panel, and the exit test ✅

- [x] Ten switches through the Pi's select API (the same `SelectAsync` a tap uses), both agents running: **10/10 confirmed, one press each, 3.8 / 4.1 / 5.0 s** (min / median / max). The slowest was near the 5 s window, so `ConfirmSeconds` is now **8** (it only moves the give-up point, not the speed). Ended on Home.
- [x] Tap Work → switches and confirms; tap Home → back, on the panel. *(Always end on Home.)*
- [x] Hotkey on Home → Work; hotkey on Work → Home.
- [x] Sleep each PC: Work shows Display off/Asleep, Home shows Asleep; wake them.
- [x] Shut down or sign out of one PC: Offline within 45 s (immediately if the hub disconnect is clean).
- [x] Restart the Pi app with both agents connected: the panel shows the last known state at once, then live state within seconds. **Passed:** `kvm-state.json` loaded (Home), both agents reconnected 2 s after the app started; `selected home (Confirmed)` on the first request after the restart.
- [x] Ambiguity check (optional): a second keyboard plugged straight into one PC → ⚠ ambiguous, not a wrong answer.
- [x] Pi memory and CPU with both agents connected: 328 MB RSS (87 MB heap, 54 MB GPU, 188 MB mapped files), 4.9 % of one core with admin pages open in browsers on both PCs.
- [x] Confirm the KVM labels are readable from your seat (carried from the design checklist).

**Checked by you on the panel (2026-11-25):** panel taps switch and fill within seconds; the hotkey on Work brings it back with no stuck keys; Work asleep shows Display off / Asleep, Home asleep shows Asleep, both return to Awake; a shut-down or signed-out PC goes Offline at once; the KVM labels read easily from your seat; a second keyboard plugged straight into a PC shows the ambiguity warning.

## Results

| Item | Value |
|---|---|
| Tap → confirmed (10 rounds, min / median / max) | Select API, both agents: 3.8 / 4.1 / 5.0 s, 10/10 confirmed with one press each |
| Hotkey → switched and confirmed | Home → Work 4.1 s, Work → Home 3.7 s (Home's agent only) |
| Report latency (PC event → Pi state) | USB change → report sent ≈ 1.0 s (the debounce) + ~30 ms; HTTP report 165 ms |
| Offline detection (clean disconnect / power loss) | Clean (sign-out, shutdown): at once via the Shutdown report and the hub disconnect / power loss: 45 s (stale timeout, by design) |
| Agent memory and CPU (Home / Work) | Home: 25 MB private (80 MB working set), 0.23 % of one core idle / Work: not measured |
| Pi RSS and idle CPU with both agents connected | 328 MB RSS (87 MB heap), 4.9 % of one core with admin pages open |
| Unconfirmed or wrong switches during testing | 0 of 10 in the run (before the hub fix in 3.8, every hotkey switch was Unconfirmed) |

## Decisions made

| Decision | Value | Reason |
|---|---|---|
| Agent tokens | One per machine, not a shared secret | The token identifies the machine (no spoofing the other PC), and one PC can be rotated alone |
| Lockout | 3000 ms (04's 1500 ms was from before Phase 0.7) | Presses 2.3 s apart were unreliable in Phase 0.7 |
| Suspend handling | Offline at once, power stays Asleep while silent | An S3 PC goes silent when it sleeps; Modern Standby PCs show Display off instead |
| Unknown selection | Carries the last known PC | The panel can show "Home?" with ⚠ instead of nothing |
| Confirm window | 8 s (was 5) | Measured confirmations up to 5.0 s over Wi-Fi |
| Admin KVM page saves | Only `Kvm:Machines` | Saving the whole section froze the switch timings into settings.json, so new defaults (like the 8 s window) would never apply |
| Machine colours | Follow the KVM port (1 blue, 2 orange); no colour picker | The accents are theme tokens with day and night variants; a free hex colour would break night mode |

## Notes and surprises

- **.NET 10's cookie handler returns 401 for API endpoints** (3.3) instead of redirecting to `/login`, so an anonymous `GET /api/v1/kvm/state` is 401 even through the cookie side of `AgentOrCookie`. Pages and the screenshot image still redirect.
- **Stuck modifier keys after a hotkey switch** (3.8, found by you): the switch fired on the hotkey's key-*down*, so if Ctrl/Alt/Win were still held when the KVM moved the keyboard (~2.5 s later), Home never got their key-ups and Windows kept them down until they were pressed again. The agent now waits until the hotkey's keys are released (up to 3 s) before asking the Pi to switch, and when the KVM's keyboard arrives back it sends key-up for any modifier still marked down (with an unassigned key first, so a released Win doesn't open the Start menu). Also on demand: tray "Release stuck keys" and `KvmAgent release-keys`. Checked with simulated stuck Ctrl and Win, and a hotkey held for 1.5 s (switched after the release, confirmed, nothing left down).
- **The hotkey's own confirmation deadlocked** (3.8): SignalR runs one hub call per connection at a time by default, so Home's "keyboard left" report queued behind Home's `Toggle`, which was waiting for exactly that report: every hotkey switch ended `Unconfirmed` after 5 s although the KVM had switched. The hub now allows 2 parallel calls per client (`MaximumParallelInvocationsPerClient`); a regression test fails without it.
- **SignalR client 10.0.0 has a DoS advisory** (GHSA-334f-vvp4-7g6p, CVE-2026-70159; fixed in 10.0.13). `ExtensionsVersion` moved to 10.0.13 for all projects (matching the Pi's runtime); `TimeProvider.Testing` stays 10.0.0 (separate versioning).
- **Test hosts shared `kvm-state.json`** (3.3): with no `StorageOptions` configured, DI's default `DataDir` is the same for every test app. Each test now sets its own temp dir.

## Exit criteria

- [x] Tapping **Work** on the panel switches the KVM and confirms within about 5 s. (Median 4.1 s, max 5.0 s.)
- [x] The hotkey on either PC switches it.
- [x] The panel always shows the right PC, through sleep, shutdown and a Pi restart.

## Docs to update when done

| Doc | What changes |
|---|---|
| [01-architecture.md](../01-architecture.md) | Contracts as built, per-machine tokens |
| [04-widgets.md](../04-widgets.md) | KVM widget and `KvmStateService` as built; lockout 3000 ms |
| [05-kvm-agent.md](../05-kvm-agent.md) | Agent as built: config locations, reconnect, CLI, measured footprint |
| [09-kvm-control-hardware.md](../09-kvm-control-hardware.md) | Switch service as built, measured confirm times |
| [10-web-admin.md](../10-web-admin.md) | KVM page as built |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | Close R5 (sync) with measurements; R28 |
| [07-roadmap.md](../07-roadmap.md) | Tick the Phase 3 items |
