# Phase 1: Skeleton, Clock, and Boot-to-Dashboard

**Status:** 🚧 In progress (started 2026-11-24) · **Roadmap:** [07-roadmap.md § Phase 1](../07-roadmap.md#phase-1-skeleton-clock-and-boot-to-dashboard)

## Goal

After a power cycle, the Pi shows the clock with no human interaction, and `deploy.ps1` updates it in one command.

The software half was built ahead of the hardware (2026-11-24), while Phase 0's display bring-up is still in progress. Everything that can be checked on the dev PC is done and tested. The tasks marked **needs the panel** wait for Phase 0 tasks 0.4 and 0.5.

## Prerequisites

- **Software:** .NET 10 SDK on the dev PC. Nothing else.
- **For the on-panel tasks:** Phase 0 tasks 0.3 (OS), 0.4 (display and touch) and 0.5 (Avalonia DRM spike), so the rotation strategy and DRM card are known.

## Task order

```mermaid
flowchart TD
    T1["1.1 Solution and build"] --> T2["1.2 Core widget framework"]
    T1 --> T5["1.5 Theme"]
    T2 --> T3["1.3 SettingsStore"]
    T2 --> T4["1.4 App host"]
    T3 --> T4
    T5 --> T4
    T4 --> T6["1.6 Clock widget"]
    T4 --> T7["1.7 Health endpoint"]
    T4 --> T8["1.8 Deploy scripts"]
    T8 --> T9["1.9 Boot polish"]
    P05["Phase 0.4 + 0.5<br/>(panel, rotation)"] --> T10
    T6 & T7 & T9 --> T10["1.10 On-panel verification"]
```

## Tasks

### 1.1 Solution and build ✅

- [x] `DeskDashboard.slnx` with `src/`, `tests/` and `spikes/` folders
- [x] `global.json` (SDK 10.0.100, roll forward to the latest feature band), `Directory.Build.props` (net10.0, nullable, implicit usings, warnings as errors in Release), `Directory.Packages.props` (central versions, Avalonia **12.1.6**), `.editorconfig`, `.gitattributes` (LF for `deploy/pi/**` and `*.sh`), `.gitignore`
- [x] `git init` (no commits yet)

### 1.2 Core widget framework (`DeskDashboard.Core`) ✅

**Built:**
- `WidgetViewModel`: `Status`, `LastUpdated`, `ErrorMessage`, `InitializeAsync`, `OnTap`, `OnLongPress`, and `OnUi(...)`, which runs inline on the UI thread or posts to it
- `IWidgetDescriptor` and `services.AddWidget<TViewModel, TOptions>("clock", "Clock", minWidth: 280)`. `WidgetChrome.Card` or `None` (for the KVM's own buttons).
- `WidgetFactory`: binds each instance's `Options` section to the options class. An unknown type, a constructor that throws, or a failed `InitializeAsync` becomes an **error card**, never a crash.
- `ViewLocator`: `XxxWidgetViewModel` → `XxxWidgetView` in the same assembly
- `WidgetHost`: the card (surface, 1 px border, 20 px radius, 24 px padding), the error state, and tap and long-press routed to the view model. Long-press works with a mouse on the dev PC.
- `LineIcon` plus `Styles/Icons.axaml`: the mockups' 24 px line icons as geometries. Only `IconAlert` so far; add icons as widgets need them.
- `DashboardLayout.Read(config)`: pages and widgets from the `Dashboard` section. Widths are pixels (`"400"`) or stars (`"*"`, `"2*"`). Bad entries are skipped and logged, never thrown.
- `DashboardViewModel`: builds the pages, and **rebuilds them live** when the `Dashboard` section changes. It compares a flat dump of the section, so unrelated settings changes don't recreate the widgets.

**Not yet:** swipe between pages (page 1 only for now), overlays, the stale badge and the delayed "Loading…" caption. These come with Phase 2's touch framework.

### 1.3 SettingsStore ✅

- [x] `SettingsStore.SaveSectionAsync("Weather:Locations:desk", value)`: validates with DataAnnotations, merges into `settings.json` while keeping other sections, copies the old file to `settings.json.bak`, writes a temp file and renames it over the original (atomic), and sets mode 600 on Linux
- [x] Saves are serialised, so concurrent saves are all applied
- [x] Tested: `IConfiguration` reloads after a save, which is the path `IOptionsMonitor` uses

### 1.4 App host (`DeskDashboard.App`) ✅

- [x] One process: `WebApplication` (Kestrel, DI, config, logging) starts without blocking, then Avalonia takes the main thread. When the UI exits, the host stops.
- [x] **Configuration layers:** `appsettings.json` → `appsettings.{Env}.json` → `$DESKDASH_CONFIG_DIR/appsettings.{Env}.json` → `{DataDir}/settings.json` → environment → command line. The last two file layers reload on change.
- [x] `Storage:DataDir` defaults to `/var/lib/deskdashboard` on Linux and `%LOCALAPPDATA%\DeskDashboard` on Windows
- [x] **Display modes:** `--drm` (or Linux with no `DISPLAY`/`WAYLAND_DISPLAY`) → `StartLinuxDrm`. Otherwise a fixed 1480×320 window.
- [x] **Rotation:** `Display:Rotation` (0/90/180/270) and `Display:RotationStrategy` (`Backend` = `DrmOutputOptions.Orientation`, `RootTransform` = `LayoutTransformControl`). Applied at startup.
- [x] `FontManagerOptions.DefaultFamilyName` is the embedded Inter, so the Pi's missing fonts can't break text
- [x] `systemctl stop` (SIGTERM) stops the host, which closes the UI. `UseSystemd()` sends `READY=1`, so the unit is `Type=notify`.
- [x] Logs the time from process start to the first rendered frame, and reports it in `/api/v1/health`
- [x] Dev: `dotnet run --project src/DeskDashboard.App` uses `launchSettings.json` (Development, `http://localhost:5080`)

### 1.5 Theme ✅ (validation on the panel ⏳)

- [x] `Resources/Theme.axaml` and `ThemeVariants.g.cs` generated by `dotnet run tools/gen-theme.cs` (20 colours, 19 with night values, 25 other resources)
- [x] **Build check:** the App project runs `gen-theme -- --check` before building, and fails if the generated files are stale. It's incremental (it only re-runs when the tokens, the generator or the outputs change). Skip it with `-p:SkipThemeCheck=true`.
- [x] Inter 4.1 embedded (static ExtraLight, Light, Regular, Medium, SemiBold and Bold, OFL licence alongside), tabular numerals on every `TextBlock`
- [ ] **Carried forward to Phase 2:** the checklist in [design/README.md § Validate on the panel](../design/README.md#validate-on-the-panel). The clock's legibility and look were checked on the panel (good).

### 1.6 Clock widget ✅

- [x] `ClockWidgetOptions`: `Format24h`, `ShowSeconds`, `ShowDate`, `DateFormat` (default `dddd, MMM d`), `TimeZone` (IANA), `Label`, `TapTogglesSeconds`
- [x] Timer aligned to the next whole second or minute: a one-shot timer, re-armed after each tick, fired 15 ms after the boundary. No drift, and one redraw per minute when seconds are hidden.
- [x] Seconds are drawn small beside the digits, as in the mockups, not inside the 120 px numerals
- [x] **Not synced:** `TimeSyncMonitor` polls `timedatectl show -p NTPSynchronized --value` every 10 s until synced, then every 5 minutes. Windows reports synced. When sync arrives, the clock redraws and re-aligns at once, because NTP can jump a Pi's clock by hours.
- [x] An unknown time zone falls back to local time and says so on the label
- [x] Tap toggles seconds
- [x] 18 tests, including the view model driven by `FakeTimeProvider` under Avalonia headless
- [ ] **Long-press → info sheet:** Phase 2 (needs the overlay host and the admin URL)

### 1.7 Health endpoint ✅

`GET /api/v1/health` returns `status`, `version`, `startedAt`, `uptimeSeconds`, `displayMode`, `firstFrameMs`, `clockSynchronized` and `environment`.

### 1.8 Deploy scripts ✅ (run on the Pi 2026-11-24)

- [x] `deploy/pi/deskdashboard.service` (from [02 §7](../02-raspberry-pi-setup.md#7-boot-straight-into-the-dashboard), changed to `Type=notify` and `TimeoutStopSec=15`)
- [x] `deploy/pi/50-deskdashboard.rules` (polkit: time zone, reboot, power off)
- [x] `deploy/pi/appsettings.Production.json`: bootstrap template, copied once, never overwritten
- [x] `deploy/pi/setup.sh`: idempotent. Installs the packages (plus whichever `libicuNN` the release has), appends the panel block to `config.txt` between marker comments, updates `cmdline.txt` (with backups of both), creates the service user and directories, installs the unit, the polkit rule and a narrow sudoers rule, disables `getty@tty1`, turns Wi-Fi power save off with a NetworkManager drop-in, and caps the journal at 50 MB. Options: `ROTATE`, `SKIP_DISPLAY_CONFIG`, `TOUCH_MATRIX` (strategy B), `DISABLE_BLUETOOTH`.
- [x] `deploy/scripts/deploy.ps1`: publish (`linux-arm64`, self-contained, ReadyToRun) → tarball → scp → stop, replace `/opt/deskdashboard`, start → last 25 journal lines → `GET /api/v1/health`. `-FirstTime` copies `deploy/pi/` and runs `setup.sh` first.
- [x] **Needs the Pi:** run `deploy.ps1 -FirstTime` end to end (2026-11-24). It found three app bugs (DRM card path, first-frame timing, shutdown hang) and one `setup.sh` issue (duplicate panel block); all fixed. See Notes.

### 1.9 Boot polish ✅ (verified on the Pi 2026-11-24)

`setup.sh` applies `disable_splash=1`, `quiet loglevel=3 logo.nologo vt.global_cursor_default=0 consoleblank=0`, and disables getty on tty1. The DRM backend draws no cursor.

- [x] **Needs the Pi:** from power-on to the clock there's no text, cursor or rainbow splash on the panel. At first, text did show: cloud-init's banners, and the kernel console on tty1 (sideways, then rotated). Fixed by disabling cloud-init and moving the console to `console=tty3`; `setup.sh` now does both. Now clean.

### 1.10 On-panel verification ✅ (steps 6 and 7 carried forward to Phase 2, 2026-11-24)

1. Set `Display:Rotation`, `Display:RotationStrategy` and `Display:DrmCard` in `/etc/deskdashboard/appsettings.Production.json` from the Phase 0 results.
2. `./deploy/scripts/deploy.ps1 -FirstTime`, then reboot.
3. Pull the power, plug it back in, and time power-on → clock.
4. Measure idle CPU (`top`, 60 s), RSS, and `firstFrameMs` from the health endpoint.
5. `sudo systemctl restart deskdashboard` five times. The panel comes back each time.
6. Unplug the network and reboot. The clock still shows, with **NOT SYNCED** until the network returns.
7. Work through the design validation checklist (1.5).

## Results

*(Fill in on the panel.)*

| Item | Value |
|---|---|
| Power-on → clock visible | About 25–30 s (the app logs its first frame 22.4 s after the kernel starts, plus the firmware stage). Not timed by hand. |
| `firstFrameMs` (health endpoint) | **1.6 s** warm restart; **5.9 s** on a cold boot (slightly over the 5 s target, from cold disk caches) |
| Idle CPU % (seconds hidden) / RSS MB | **1.3 %** with seconds **shown** (60 s); RSS **192 MB** (44 MB anonymous, 127 MB file-backed) |
| Restart ×5 clean? | **Yes**, about 1 s each, after the shutdown fix. Before it, every stop hit the 15 s timeout and SIGKILL. One later restart spent 10 s in dispose; not reproduced. |
| Boot shows any text, cursor or splash? | **No** (after disabling cloud-init and `console=tty3`) |
| NOT SYNCED shown offline, cleared on sync? | **Yes**, seen briefly after boot and when simulated (clearing the kernel sync flag with `date -s`); it clears at the next check after sync. The badge was clipped at the top (negative margins) and is fixed. A true offline boot isn't tested yet. |
| Clock legible from your seat (distance) | **Yes**: legible and looks good |

Measured on the dev PC (Windows, Debug build), 2026-11-24: first frame at roughly 0.5 s, and `/api/v1/health` answers.

## Decisions made

| Decision | Value | Reason |
|---|---|---|
| Avalonia version | 12.1.6 | Latest stable that had been out for two weeks. It has the DRM orientation API (`DrmOutputOptions.Orientation`). |
| Test framework | xUnit v3 3.2.2 + Avalonia.Headless.XUnit | Headless 12.1.6 is built against xUnit v3 3.2.x |
| Clock time source | `TimeProvider` (injected) | Lets tests drive time, including NTP jumps |
| Seconds display | Separate small span | Matches the mockups, and keeps the 120 px digits within 400 px |
| Clock weight | Inter **Light (300)** | The design asks for 250. Only static weights are embedded (200 and 300), and thin strokes risk vanishing on the panel. Revisit in 1.5. |
| Not-yet-built widgets | A `placeholder` widget type | The default layout keeps its real column widths (400 / * / 360) until Weather and KVM exist |
| Data dir on Windows | `%LOCALAPPDATA%\DeskDashboard` | So `settings.json` works in development without admin rights |
| Unit type | `Type=notify` | `UseSystemd()` reports ready after Kestrel and the services start |
| DRM device | `/dev/dri/by-path/platform-gpu-card` | vc4 and v3d come up as card0/card1 in either order, depending on the boot |
| Boot console | `console=tty3`; cloud-init disabled after the first boot | Keeps boot text off the panel |

## Notes and surprises

- **First-frame timing:** a static `Stopwatch` started lazily (on first read), so it reported 0 ms. The app now measures from the process start time instead.
- **Avalonia 12:** `IsHoldingEnabled` and `IsHoldWithMouseEnabled` became attached properties, and the holding event has no position (the host remembers the press position).
- **`tools/gen-theme.cs`** now sets `#:property PublishAot=false`. File-based apps default to Native AOT, which pulled in an ILCompiler package with a security advisory (NU1903) on every theme check.

- **2026-11-24, first deploy on the Pi:**
  - **DRM card swapped:** this boot vc4 was `card0` (it was `card1` in Phase 0), so `drmModeGetResources` failed with EOPNOTSUPP on the v3d node. Default changed to udev's `/dev/dri/by-path/platform-gpu-card`.
  - **`firstFrameMs` null on DRM:** in single-view mode the view attaches as soon as it's assigned as `MainView`, so the `AttachedToVisualTree` handler must be added first.
  - **Stop hung until SIGKILL:** after Avalonia's loop ends, the main thread keeps Avalonia's `SynchronizationContext`, so `web.StopAsync(...).GetResult()` deadlocked on continuations posted to a stopped dispatcher. The host is now stopped and disposed on the thread pool.
  - **Boot-file edits lost:** `/boot/firmware` is FAT, and pulling the power a few minutes after an edit lost it. Run `sync` after editing; `setup.sh` now does.
  - **NOT SYNCED badge clipped:** negative top margins pushed it into the card's padding, where `WidgetHost` clips.

## Exit criteria

- [x] After a power cycle, the Pi shows the clock with no human interaction
- [x] `deploy.ps1` updates it in one command
- [x] Clock, layout, settings store and widget isolation are covered by tests (50 tests, all passing)

## Docs to update when done

| Doc | What changes |
|---|---|
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | Point steps 2 and 5–9 at `deploy/pi/setup.sh`; record anything the Pi run changed |
| [03-dashboard-app.md](../03-dashboard-app.md) | Measured startup and idle performance |
| [design/README.md](../design/README.md) | Tick the validation checklist |
| [07-roadmap.md](../07-roadmap.md) | Tick the remaining Phase 1 items |
| [README.md](../README.md) | Repo layout now exists (`src/`, `tests/`, `spikes/`, `deploy/`) |
| Phase 2 doc | Write it: weather, the touch framework (overlays, swipe, stale badge), admin site v1, and the clock's long-press info sheet |
