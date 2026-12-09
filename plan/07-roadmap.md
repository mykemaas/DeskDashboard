# 07: Roadmap

Each phase ends with something working on the real screen. Phases 2 and 3 can be done in either order.

Detailed per-phase plans and their status live in [phases/](phases/README.md).

```mermaid
flowchart LR
    P0["Phase 0<br/>Hardware spikes"] --> P1["Phase 1<br/>Skeleton, clock,<br/>boot to dashboard"]
    P1 --> P2["Phase 2<br/>Weather, touch,<br/>admin site v1"]
    P1 --> P3["Phase 3<br/>KVM agent<br/>and control"]
    P2 --> P4["Phase 4<br/>PC Controls"]
    P3 --> P4
    P4 --> P5["Phase 5<br/>Context panels"]
    P2 --> P6["Phase 6<br/>Screen power,<br/>multi-page, polish"]
    P3 --> P6
    P4 --> P5B["Phase 5B<br/>Slack and<br/>Claude Code usage"]
    P5 --> P7["Phase 7<br/>Hardening and CI"]
    P5B --> P7
    P6 --> P7
    P7 --> P8["Phase 8<br/>Agent redesign"]
    P8 --> P9["Phase 9+<br/>Backlog"]
```

---

## Phase 0: Hardware and feasibility spikes ✅ (2026-11-24)

**Goal:** prove the risky parts before building the framework.

**Power (LRS-35-12)**
- [x] Wire mains safely: terminal cover or enclosure, **earth connected**, fuses on the 12 V rails ([02](02-raspberry-pi-setup.md#power-mean-well-lrs-35-12--buck-converters))
- [x] Set both buck converters with a multimeter **before** connecting anything: 5.1–5.2 V for the Pi, 5.0 V for the display (readings not recorded)
- [x] Boot under load and confirm `vcgencmd get_throttled` returns `0x0`: no under-voltage; the soft temperature limit is reached under 4-core stress, **accepted** (R27)

**Display and touch**
- [x] Flash Pi OS Lite 64-bit and apply the display config ([02](02-raspberry-pi-setup.md) §1–3). The console appears in landscape.
- [x] Verify touch with `libinput debug-events`
- [x] **Avalonia DRM "hello world"** published for `linux-arm64`, run with `StartLinuxDrm`:
  - [x] Confirm the correct `/dev/dri/cardN` and that EGL rendering works
  - [x] Rotation strategy A (backend orientation option); if that fails, B (root transform plus udev matrix) — **A works, rotation 270** (2026-11-24)
  - [x] A button in each corner; confirm taps land correctly
  - [x] Measure idle CPU, memory, and startup time
- [x] Confirm it runs as a non-root user with the `video`, `render`, `input`, and `gpio` groups

**Screen-off method, no fine soldering** ([09](09-kvm-control-hardware.md#screen-backlight-screen-power))
- [x] Photograph the display board and identify the backlight driver (2026-10-29, [hardware/display/](../hardware/display/)). The PWM mod is **shelved**, because the parts are too small to hand-solder.
- [x] A: DPMS. Does the backlight go fully dark with no HDMI signal? Does touch still work? — **Yes to both; A chosen** (2026-11-24): DPMS from inside the app, tap to wake
- [ ] ~~B (if A fails): a relay on the display's 5 V (GPIO22, NC = on). Check for back-powering, touch while off, and time to picture.~~ Not needed.

**KVM control (3.5 mm TRS cable and optocoupler)** ([09](09-kvm-control-hardware.md))
- [x] Map the wires: **red–black** is the button pair (red +3 V); white is unused (2026-11-24)
- [x] ~~Probe the original external button: which conductors does it bridge?~~ No original button; shorting red–black by hand did the same job
- [x] With the KVM powered, measure the voltages on each pair, and again after switching PCs (to find a status line) — **no status line**
- [x] Wire the optocoupler to GPIO17. Pulse with `gpioset`; each pulse toggles the switch exactly once. — **20/20 at 200 ms**, PC817C module
- [ ] ~~If there's a status line, wire opto #2 to GPIO27 and confirm it reads the selected port~~ No status line

**KVM detection**
- [x] Throwaway console app (it becomes `KvmAgent list`/`discover`) on Home and Work. Confirm which USB devices move when switching. Choose keyboard/mouse matchers or a hub matcher.
- [x] On each PC, check whether it uses Modern Standby (`powercfg /a`, look for "Standby (S0 Low Power Idle)")

**Wrap-up**
- [x] Record the results in [08](08-risks-and-open-questions.md), and update [02](02-raspberry-pi-setup.md) and [09](09-kvm-control-hardware.md) with the verified settings

**Exit criteria:** a rotated, touch-correct Avalonia window on the panel; GPIO toggles the KVM reliably; a known set of USB IDs that track the selection; the Pi can turn the screen fully dark and back on.

---

## Phase 1: Skeleton, Clock, and boot-to-dashboard ✅ (2026-11-24)

- [x] Solution, projects, `Directory.Build.props`, `global.json`, `.editorconfig`, `.gitignore`, `git init`
- [x] `DeskDashboard.Core`: widget abstractions, registration, `ViewLocator`, `WidgetHost`, layout model, **`SettingsStore`** (`settings.json`, atomic writes, live reload)
- [x] `DeskDashboard.App`: combined host (Kestrel on :80) and Avalonia startup; desktop and DRM modes; rotation setting
- [x] Theme: dark palette, embedded fonts, card style. *(The on-panel checklist is carried to Phase 2.)* Generate `Theme.axaml` and `ThemeVariants.g.cs` with `dotnet run tools/gen-theme.cs` ([design/01 § Mapping to Avalonia](design/01-design-system.md#mapping-to-avalonia-themeaxaml)), add `gen-theme -- --check` to the build, and check the items in [design/README.md § Validate on the panel](design/README.md#validate-on-the-panel)
- [x] **Clock widget**, with the NTP-sync indicator and tests
- [x] `/api/v1/health`
- [x] `deploy/pi/` (systemd unit, `setup.sh` with Wi-Fi power-save off, polkit rule) and `deploy/scripts/deploy.ps1` *(first run on the Pi 2026-11-24)*
- [x] Boot polish: quiet boot, no cursor, getty disabled, `disable_splash`, kernel console on tty3, cloud-init disabled *(verified on the Pi 2026-11-24)*

**Exit criteria:** after a power cycle, the Pi shows the clock with no human interaction. `deploy.ps1` updates it in one command.

---

## Phase 2: Weather, touch framework, and admin site basics ✅ (2026-11-25)

- [x] `WeatherService`: Open-Meteo client, polling, backoff, disk cache, WMO code mapping, tests with recorded JSON fixtures
- [x] Weather compact tile and detail overlay
- [x] Touch framework: tap, long-press, overlay host, inactivity auto-close
- [x] Stale and error badges in `WidgetHost`
- [x] **Admin site v1** (`DeskDashboard.Admin`, Blazor + MudBlazor):
  - [x] First-run admin password and cookie login
  - [x] **Location & Time:** city search (Open-Meteo Geocoding), lat/lon, **system time zone** through timedated/polkit, °F/°C, 12/24-hour
  - [x] **Status:** health, weather last update, Pi temperature and throttling, live screenshot
  - [x] **System:** restart app, reboot, log tail, export or import settings
- [x] Long-press on the clock: on-panel sheet with the admin URL and QR code

**Exit criteria:** you change the location in a browser on your PC, and the panel's weather updates within seconds, with no SSH. **Passed 2026-11-24** ([phase-2](phases/phase-2-weather-touch-admin.md)).

---

## Phase 3: KVM: detection, agent, and control ✅ (2026-11-25)

- [x] `DeskDashboard.Contracts`: `KvmReport` (with `DisplayOn` and power reasons), JSON source-gen context
- [x] **KvmAgent (Windows 11 tray app):** USB detection (`WM_DEVICECHANGE` and WMI), debounce, heartbeat, suspend/resume/display-state reporting, global hotkey → `/kvm/toggle`, retry
- [x] Agent CLI: `list`, `discover`, `test`, `toggle`
- [x] ~~`install-agent.ps1`~~ The agent installs itself (`KvmAgent.exe install|uninstall`, Task Scheduler at logon; the script was dropped in Phase 4 after SentinelOne quarantined it)
- [x] Pi API: `/kvm/report`, `/kvm/state`, `/kvm/select/{id}`, `/kvm/toggle`, with token auth
- [x] **SignalR agent hub** (`/hubs/agent`): the agent connects outbound with auto-reconnect; reports flow over it; connection state feeds online/offline
- [x] `KvmStateService`: selection and power-state logic (including the asleep-PC inference), persistence, and thorough unit tests
- [x] **`KvmSwitchService`** with `GpioKvmSwitchDriver` and a fake driver: closed-loop select, lockout, at most 2 pulses
- [x] KVM widget: Home/Work buttons, **tap to switch**, long-press diagnostics
- [x] **Admin KVM page:** machines (names, colours, ports), token generate or rotate, **download the agent config**, switch buttons
- [x] `tools/fake-agents.http`

**Exit criteria:** tapping **Work** on the panel switches the KVM and confirms within about 5 s (a PC sees its USB change 2.5–3 s after the press; Phase 0.7). The hotkey on either PC switches it. The panel always shows the right PC. **Passed 2026-11-25** ([phase-3](phases/phase-3-kvm.md)): 10/10 switches confirmed, median 4.1 s.

---

## Phase 4: PC Controls: volume, mute, and launchers ✅ (2026-11-25)

- [x] Agent: **volume and mute** through Core Audio, with change callbacks pushed to the Pi; follows default-device changes
- [x] Agent: **launchers** (`launchers.json`, separate for each PC): `ShellExecute` for exe, lnk, URI, `shell:AppsFolder`, and folders; `IfRunning`; icon extraction; advertise ids, names and icons; reject unknown ids
- [x] Agent: shared **action model** (Launch, Keys, Text, Url, Volume, Mute, Multi), used by launchers now and by context panels in Phase 5
- [x] Agent: tray **"Launchers & Panels…" editor** window (browse exe or lnk, pick from Start-menu apps, URL, reorder = panel order, test)
- [x] Pi: `PcControlService` (sends commands to the selected or chosen PC, tracks volume state and launcher lists)
- [x] **PC Controls widget:** volume slider, ± buttons, mute, launcher grid and "more" overlay, follows the KVM selection, long-press to target the other PC
- [x] **Admin PC Controls page:** tabs for Home and Work, read-only launcher view, test buttons
- [x] Tests: command routing, unknown-id rejection

**Exit criteria:** while on Work, tap Zoom on the panel and Zoom opens on Work. Drag the volume slider and Work's volume follows. Switch to Home, and the panel shows Home's own launchers. **Passed 2026-11-25** ([phase-4](phases/phase-4-pc-controls.md)).

---

## Phase 5: Context panels ([11](11-context-panels.md)) ✅ (2026-11-25; Teams carried)

- [x] Agent: foreground watcher (`SetWinEventHook`) plus `WindowExists` scanning; profile matching with priority and debounce
- [x] Agent: `panels.json` with live reload; `Keys` action via `SendInput` (virtual keys and scan codes, sequences with delays); foreground re-check before sending
- [x] Agent editor: profiles tab, "create from running app", **key recorder**, icon picker, test button
- [x] `Chat` action (Enter → scan-code typing → Enter) and profile **Groups** (tabs on the panel)
- [x] Starter templates: **Zoom**, **Microsoft Teams** (meeting; incoming call after the spike), Slack huddle, VS Code, **StarCraft II Cheats** (all official single-player codes, grouped)
- [x] Agent: `MicInUse` match condition (microphone privacy records) and the `"Focus": "Profile"` / `RestoreFocus` action options; refuse with `NotForeground` if focusing fails
- [x] Button `Style` (Default, Positive, Danger) in the contracts and on the panel
- [x] Contracts and hub: `ActiveProfile` (icons sent first, cached by hash), `InvokeButton` → result
- [x] Pi: context-panel state; slide-in panel layer (animation, minimise to edge tab, swipe to dismiss, confirm buttons, paging). *Waking the screen moves to Phase 6 (no screen-power service yet).*
- [x] Admin: active-profile view, panel display settings
- [x] Spike: SC2 accepts scan-code chat typing from a normal-privilege agent; verify each cheat code in the current client and campaigns *(all buttons worked on Home, 2026-11-25)*
- [ ] *(Carried)* Spike: Teams. Confirm the default shortcuts in new Teams, that `Win+Alt+K` mutes it without focus, that `MicInUse` tracks meetings and calls (including while muted), that focus-and-restore works without visible problems, and find a reliable signal for the incoming-call notification
- [ ] *(v2 spike)* Zoom and Teams mute and video state via UI Automation

**Exit criteria:** join a Zoom meeting on Work, and the Zoom panel slides in within about 2 s. Tap Mute and Zoom toggles mute. Join a Teams meeting, and the Teams panel slides in. Tap Camera, and the camera toggles while focus returns to the window you were in. Start an SC2 campaign mission on Home, switch the KVM, and the SC2 cheats panel replaces it. Tapping "+5000 minerals" adds the minerals. **Zoom and SC2 passed 2026-11-25** (Zoom's panel in about 2 s, all buttons worked; all SC2 buttons worked). Teams carried until it can be tested ([phase-5](phases/phase-5-context-panels.md)).

---

## Phase 5B: Slack and Claude Code usage ([12](12-slack.md), [13](13-claude-code-usage.md)) ✅ (2026-11-25; exit test carried)

Needs the agent command channel (Phase 4). The huddle panel also needs context panels (Phase 5).

- [x] ~~Spike: Windows notification listener~~ **Replaced** by reading Windows' notification database (no package identity or admin; you chose it, 2026-11-25); Slack toasts give workspace, sender or channel, text and a deep link
- [x] Agent: Slack collector (source A), unseen count reset on Slack foreground, `ShowPreview` off by default; *(optional, not built)* source B through a personal Slack app with a DPAPI-protected user token
- [x] Pi: Slack state (in memory only, the latest 50 per PC); KVM button badges; arrival banner with the quiet rules; Slack widget and feed overlay; **Open in Slack** on the right PC
- [x] Slack huddle profile in the starter templates (Phase 5) ([11](11-context-panels.md#slack-huddle-profile)); 🔬 verify the huddle shortcuts
- [x] Agent: `ddstatus.exe` status line relay (trimmed single-file, ~32 ms; wraps and restores the user's own `statusLine`; settings backup), named pipe to the agent
- [x] Agent: localhost OTLP/HTTP JSON receiver for `claude_code.api_request` cost; `claude auth status` mode detection; monthly budget setting; *(optional, not built)* Usage and Cost Analytics API with a DPAPI-protected key
- [x] Pi: Claude usage state (merges readings, handles resets and staleness, "same account" option); `claude-usage` widget, detail overlay, KVM button badge at 90% or more
- [x] Work page (page 3) layout; admin Integrations page for Slack and Claude Code
- [ ] *(Carried)* Spike: does `rate_limits` appear in the status line for Team and Enterprise seats? (Work is a subscription seat; needs a terminal `claude` session there.)

**Exit criteria:** a Slack DM to Work while Home is selected shows a badge on Work and a banner, without the preview. Opening Slack on Work clears the badge. Running Claude Code on Home (subscription) shows its session and weekly meters with the right reset times. Work (API key) shows its estimated month-to-date spend against the budget. **Carried** to be run on the PCs ([phase-5b](phases/phase-5b-slack-claude.md)): Work turned out to be a subscription seat, and limits only arrive from a terminal `claude` session (VS Code and desktop app sessions draw no status line). Home's telemetry arrived after a VS Code restart.

---

## Phase 6: Screen power, multi-page, and polish ✅ (2026-11-25)

- [x] **`ScreenPowerService`**: off when all PCs are asleep, display-off, or offline after a grace period; touch wakes it temporarily; manual override
- [x] **`IScreenPower`** using `DrmDpmsScreenPower` (chosen in Phase 0.6), with `BlackOverlay` as the fallback. *After DPMS on, a stuck render loop is detected and its lost page flip kicked (Avalonia waits forever for a flip rejected while dark).*
- [x] **Admin Screen page:** grace and wake times, night mode, rotation, test buttons *(no brightness: there's no hardware dimming)*
- [x] **Admin Layout page:** pages, widget order and width, widget options, preview *(saves a `CustomLayout` section)*
- [x] Multiple pages with swipe navigation and page dots *(done in Phase 4.6)*
- [x] Night-mode theme (the software palette is the only dimming; no PWM mod), with a 2 s cross-fade. *The two palette items from Phase 2 stay open in [design/README](design/README.md#validate-on-the-panel) until night mode has been lived with.*
- [x] Pi health badge
- [x] `docs/` written from the validated plan: Pi setup, power wiring, KVM interface, agent install, adding a widget

**Exit criteria:** put both PCs to sleep, and the panel goes dark within about a minute. Wake either PC, or tap the panel, and it comes back on. **Passed 2026-11-25** ([phase-6](phases/phase-6-screen-power-polish.md)): dark 60 s after the last PC went idle, on in the same second when Home woke.

---

## Phase 7: Hardening and CI ✅ (2026-11-25)

- [x] systemd watchdog integration (UI thread and render loop probes; `WatchdogSec=30`, SIGKILL; ~35 s from hang to picture)
- [x] GitHub Actions: build and test *(no release builds: you, 2026-11-25)*
- [x] ~~Optional read-only overlay FS, plus an `update.sh` that handles it~~ Dropped (2026-11-25)
- [x] Avalonia.Headless snapshot tests (Home page widgets, day and night); bUnit tests for the admin Screen and Layout pages
- [x] Admin site: rate-limited login *(built in Phase 2; test added)*, ~~optional HTTPS~~ not while LAN-only
- [x] Idle CPU: **2.3 %** at steady state; the 6–7 % seen in Phase 6 was JIT warm-up in the first ~20 min (no change needed)

**Exit criteria:** a hung UI restarts by itself; CI green on a push; idle CPU under 5 %. **Passed 2026-11-25** ([phase-7](phases/phase-7-hardening-ci.md)).

---

## Phase 8: Agent redesign ([agent-design/](agent-design/README.md)) ✅ (2026-11-27)

- [x] Agent UI on **Avalonia 12** (Fluent, light/dark), replacing WinForms (removed: exe 51.3 → **49.2 MB**); non-UI code unchanged *(Mica not yet)*
- [x] Tray: status flyout on left-click, shorter menu, **double-click opens the window**, notifications with one action *(the agent's own window, not Windows toasts)*
- [x] Main window: Overview, Launchers (with tile preview), Panels (live panel preview, an editor per action type, sequence key recorder), Integrations (live health), Settings (connection, **editable hotkey, default `Ctrl+Alt+Win+K`**, KVM devices with Find devices, uninstall), About & logs
- [x] Setup wizard replacing the install message boxes; Windows' Installed apps entry
- [x] **Self-update:** the agent asks the Pi's package version (agent-token endpoint), offers a newer build, downloads it with its token, checks the hash, installs in place keeping its settings, restarts

**Exit criteria:** on both PCs, the agent installs with the wizard, every setting that was hand-edited is editable in the window, and an update published on the Pi is offered and installed with one click. **Passed 2026-11-27** ([phase-8](phases/phase-8-agent-redesign.md)).

---

## Phase 10: Wi-Fi recovery on the panel ([phase-10](phases/phase-10-wifi-recovery.md)) 🚧 (2026-12-09)

The Pi dropped off Wi-Fi on 2026-12-09 and the only way back in was a console reached by editing `cmdline.txt` from a PC.

- [x] Wi-Fi service: `nmcli` status, scan and connect as the service user; saved profiles found by SSID and brought up by UUID
- [x] `WifiMonitor` and a **NO WI-FI · TAP TO FIX** badge on the clock (down 45 s, no Ethernet)
- [x] Info sheet **Wi-Fi** row; **Wi-Fi sheet** (networks, password page) with an on-screen **`TouchKeyboard`**
- [x] Polkit rule: NetworkManager network-control, scan, radio, modify system connections
- [ ] Install the rule on the Pi and run the exit test

**Exit criteria:** with Wi-Fi taken down, the clock shows NO WI-FI within about a minute. From the panel alone, rejoin a saved network, and join with a typed password after the saved one was made wrong. The connection survives a reboot.

---

## Phase 9+: Backlog

Pick from [04-widgets.md § Future widget backlog](04-widgets.md#future-widget-backlog). Suggested order:

1. **Mic mute** (a quick addition to PC Controls; great for Zoom)
2. **GitHub activity**
3. **Now playing** with play, pause, and skip
4. **Calendar / next meeting**
5. **System stats** (from the agents)
6. **PC quick actions** (lock, sleep)
