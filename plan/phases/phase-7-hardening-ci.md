# Phase 7: Hardening and CI

**Status:** ✅ Done (2026-11-25) · **Roadmap:** [07-roadmap.md § Phase 7](../07-roadmap.md)

## Goal

The panel recovers by itself from anything short of a hardware fault, every push is built and tested on GitHub, and a regression in a widget's look or an admin page shows up in a test rather than on the desk. Idle CPU under the 5 % budget.

**Exit criteria:** kill the UI thread's progress on the Pi (a test endpoint that blocks it) and systemd restarts the app within about 30 s with nothing on the panel needing a hand. A push runs CI green on GitHub. Idle CPU with the screen on is under 5 % of one core at steady state. **Passed 2026-11-25:** UI blocked → picture back in ~35 s; CI green (Linux 1 m 43 s, Windows agent 1 m 21 s); idle CPU 2.3 % at steady state.

## Decisions (2026-11-25)

| Decision | Value | Reason |
|---|---|---|
| Watchdog | `WatchdogSec=30`, `WatchdogSignal=SIGKILL`; the app pings at half the interval (15 s) **only if** the UI thread answers within 5 s and, while the screen is on, an animation frame arrives | Catches a hung UI thread and a stuck renderer (the Phase 6 bug class) without false alarms while dark. SIGKILL: the default SIGABRT made .NET use the whole 15 s stop timeout first |
| CI | GitHub Actions: Linux job on every push and PR (Core, Widgets, App, Snapshot and Admin tests; the App build runs the theme check). Windows job (agent and relay) only when agent code changes | The repo is **private** (you): Actions minutes are limited and Windows minutes count double |
| Releases | **None** (you). `deploy.ps1` from the dev PC stays the way to deploy | Not needed for one panel |
| Overlay FS | **Dropped** (you) | Every deploy would need reboots, and settings need a writable place |
| HTTPS | Not while the admin site is LAN-only | 10 § Security |
| Snapshot tests | The real `App` (its App.axaml: generated theme, icons, Fluent) rendered by Skia, headless, compared with PNGs in the repo; at most 1 % of pixels may differ by more than 48 levels | The tolerance absorbs Windows-vs-Linux font rasterisation: baselines made on Windows pass in Linux CI |
| Admin tests | bUnit (2.0) against a real `SettingsStore` in a temp folder | Phase 6's Layout page 500 was only caught by fetching it |

## Tasks

### 7.1 Idle CPU ✅
- [x] Measured on the Pi, whole process (screen on, no admin page): **6.4 % at 14 min, 6.8 % at ~20 min (screen dark), 3.1 % at 45 min, 2.3 % at 47 min.** Child processes (`vcgencmd`, `timedatectl`) cost 0.1 %.
- [x] Cause: warm-up. Most of the early CPU is on short-lived threads: .NET thread-pool workers and the tiered JIT compiler recompiling hot methods in the background. It fades by itself; nothing renders while idle. **No code change.**

### 7.2 systemd watchdog ✅
- [x] [WatchdogService](../../src/DeskDashboard.Core/Diagnostics/WatchdogService.cs) (Core: `IWatchdogNotifier`, `ILivenessProbe`), [Watchdog.cs](../../src/DeskDashboard.App/Hosting/Watchdog.cs) (App: `SystemdWatchdogNotifier` reading `WATCHDOG_USEC`, `UiThreadProbe`, `RenderProbe` skipped while dark). A withheld ping is logged with every reason.
- [x] Unit: `WatchdogSec=30`, `WatchdogSignal=SIGKILL`.
- [x] Test hooks, both answering only to localhost and only while `/tmp/deskdash-allow-test-hang` exists: `POST /api/v1/debug/hang-ui/{seconds}`, `POST /api/v1/debug/screen/{off|on}`.
- [x] 3 tests. **On the Pi:** UI blocked at 17:12:34 → "Watchdog timeout" 17:13:02 → killed → first frame 17:13:10 (**~35 s**). Screen dark for 11 min: no restart (see Results).

### 7.3 GitHub Actions ✅
- [x] [ci.yml](../../.github/workflows/ci.yml) (Linux, every push/PR) and [agent.yml](../../.github/workflows/agent.yml) (Windows, agent paths only). Test results uploaded; failed snapshot renders uploaded for comparison.
- [x] Green on the first push (19 commits): CI 1 m 44 s, Agent 1 m 32 s.

### 7.4 Snapshot tests ✅
- [x] [DeskDashboard.Snapshot.Tests](../../tests/DeskDashboard.Snapshot.Tests): Clock (400), Weather (672) and KVM (360), day and night, fixed data and clock. Baselines in `Snapshots/`; a missing one (or `DD_UPDATE_SNAPSHOTS=1`) writes it and fails, so new images get looked at.
- [x] Pass in Linux CI against the Windows-made baselines.

### 7.5 Admin and login tests ✅
- [x] [DeskDashboard.Admin.Tests](../../tests/DeskDashboard.Admin.Tests): Screen page (live state, save writes `Screen` and `Night` but not an unchanged rotation, the buttons drive the service), Layout page (shipped layout and preview widths, add a page and save → `CustomLayout`, never `Dashboard`; an empty id blocks Save).
- [x] [AdminLoginTests](../../tests/DeskDashboard.App.Tests/AdminLoginTests.cs): the 6th login attempt in a minute gets 429. `MapAdminAccount` split out of `MapDeskDashAdmin` for it.

### 7.6 On the Pi: exit test ✅
- [x] UI blocked → restarted by systemd (~35 s to picture), the log says why.
- [x] Screen dark ≥ 10 min: no watchdog restart.
- [x] CI green on a push.
- [x] Idle CPU at steady state 2.3 %.

## Results

| Item | Value |
|---|---|
| Idle CPU, steady state | **2.3 %** of one core at 47 min (6–7 % during the first ~20 min: JIT warm-up) |
| Watchdog: UI blocked → picture back | ~49 s with SIGABRT; **~35 s** with `WatchdogSignal=SIGKILL` |
| Screen dark 11 min | No restart, no withheld pings |
| CI run time | Linux 1 m 43 s · Windows agent 1 m 21 s |
| Tests | 459 (Core 192, Widgets 117, Agent 115, App 23, Snapshot 6, Admin 6) |

## Notes and surprises

- **The watchdog's first version took the panel down.** Its probe called `Dispatcher.UIThread.InvokeAsync` from a pool thread during start-up, before Avalonia had started; that binds Avalonia's dispatcher to the pool thread, and the real UI thread then fails ("The calling thread cannot access this object because a different thread owns it"): a restart loop every 6 s. Fixed: the probes don't touch Avalonia until the first frame; a UI that hasn't drawn within 60 s is a failure judged from a timestamp alone. Unit tests with fakes couldn't catch this; deploying did.
- **`deploy.ps1 -FirstTime` had been running stale setup files.** `scp -r deploy/pi host:~/deskdash-setup` copies *into* `~/deskdash-setup/pi/` when the folder exists, so `setup.sh` ran the copy from the first install. Now it clears the folder first.
- **"Off now" right after a restart** can end at once: an agent reconnecting reads as a PC waking. Harmless (the override exists for a PC already awake), noted.
- Windows PowerShell 5 stops `deploy.ps1 -FirstTime` on ssh's "Pseudo-terminal will not be allocated" warning; run it in PowerShell 7.
- bunit 2.0.66 brings AngleSharp 1.3.0 (NU1902, an error in Release); pinned 1.11.0.
- Release builds treat warnings as errors: an obsolete `Bitmap.Save` overload only failed in CI.

## Docs updated

| Doc | What changed |
|---|---|
| [06-deployment-and-operations.md](../06-deployment-and-operations.md) | CI, watchdog |
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | The unit's watchdog lines |
| [03-dashboard-app.md](../03-dashboard-app.md) | Performance budget as measured |
| [docs/pi-setup.md](../../docs/pi-setup.md) | Watchdog |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | R11 (snapshots catch theme regressions), decisions |
| [07-roadmap.md](../07-roadmap.md) | Phase 7 ticked |
