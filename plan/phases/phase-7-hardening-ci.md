# Phase 7: Hardening and CI

**Status:** 📝 Planned · **Roadmap:** [07-roadmap.md § Phase 7](../07-roadmap.md)

## Goal

The panel recovers by itself from anything short of a hardware fault, every push is built and tested on GitHub, and a regression in a widget's look or an admin page shows up in a test rather than on the desk. Idle CPU gets back under the 5 % budget.

**Exit criteria:** kill the UI thread's progress on the Pi (a test endpoint that blocks it) and systemd restarts the app within about 30 s with nothing on the panel needing a hand. A push runs CI green on GitHub. Idle CPU with the screen on is under 5 % of one core at steady state.

## Prerequisites

- Phase 6: screen power. The watchdog must not fire while the screen is dark (rendering is stalled then by design; see phase-6 Notes).
- A GitHub remote exists (`origin` → `github.com/mykemaas/DeskDashboard`); there's no `.github/` yet.
- Already done, so not in this phase: login rate-limiting (5 per minute per address, `AdminHosting.cs`; only a test is added here), `Type=notify` in the unit.
- Not blocking, still carried in their own phases: the Phase 4 headset check, the Phase 5 Teams spike, the 5B exit test and `rate_limits` spike, the R26 status-line check.

## Decisions before starting (2026-11-25)

| Decision | Proposal | Reason |
|---|---|---|
| Watchdog | `WatchdogSec=30` in the unit; the app sends `WATCHDOG=1` every 10 s **only if** the UI thread answers within 5 s and, while the screen is on, an animation frame arrives (render loop alive) | Catches a hung UI thread and a stuck renderer (the Phase 6 bug class) without false alarms while dark |
| CI | GitHub Actions on `ubuntu-latest`: restore, build, `gen-theme --check`, Core/Widgets/App tests, on every push and PR. The agent's job on `windows-latest` runs only when `src/DeskDashboard.KvmAgent`, `src/DeskDashboard.StatusRelay`, `src/DeskDashboard.Contracts` or the agent's tests change | The repo is **private** (you, 2026-11-25): Actions minutes are limited (2,000 a month on the free plan) and Windows minutes count double |
| Releases | **None** (you, 2026-11-25). `deploy.ps1` from the dev PC stays the way to deploy | Not needed for one panel |
| Overlay FS | **Dropped** (you, 2026-11-25) | Every deploy would need reboots, and settings need a writable place; SD wear (R9) stays covered by minimal writes and limited journald |
| Snapshot tests | Avalonia.Headless renders each widget at its preferred size in fixed states (day and night) to PNG; compared with checked-in images with a small tolerance; `--update-snapshots` to accept | Catches layout and palette regressions; the views are already headless-testable |
| Admin tests | bUnit for Screen, Layout, Location and KVM pages (render, save path, validation) | The Layout page's 500 in Phase 6 was only caught by fetching it |
| HTTPS | Not now; revisit only if the admin site is reachable from outside the LAN | LAN-only, cookie auth, rate-limited login (10 § Security) |

## Task order

```mermaid
flowchart TD
    C["7.1 Idle CPU: find and fix"] --> W["7.2 Watchdog"]
    S["7.4 Snapshot tests"] --> CI["7.3 GitHub Actions: build and test"]
    B["7.5 bUnit admin tests"] --> CI
    W --> X["7.6 On the Pi: exit test"]
    CI --> X
```

## Tasks

### 7.1 Idle CPU with the screen on
- [ ] Measure at steady state (≥ 30 min after start, no admin page open), whole process: Phase 6 saw 6.4 % (screen on, 14 min) and **6.8 % with the screen dark** (5 min), so rendering isn't the cost. Per-thread deltas mislead here: they miss short-lived threads (thread-pool workers, child processes).
- [ ] Find the background work: child processes on timers (`vcgencmd` every 30 s for the health badge and on each Status/info-sheet read, `timedatectl` for time sync), the KVM state tick (5 s), SignalR/Kestrel keep-alives, thread-pool churn. Tools: `perf`/`dotnet-trace` on the Pi, or count process spawns (`execsnoop`).
- [ ] Fix, and record before/after in Results. **Done when:** under 5 % at steady state.

### 7.2 systemd watchdog
- [ ] `WatchdogSec=30` in `deploy/pi/deskdashboard.service`; `setup.sh`/deploy installs the new unit.
- [ ] `WatchdogService` (App): every 10 s, `Dispatcher.UIThread.InvokeAsync` with a 5 s timeout; if the screen is on, also `RequestAnimationFrame` within 5 s; only then `ISystemdNotifier.Notify(new ServiceState("WATCHDOG=1"))`. Log the reason when it withholds a ping.
- [ ] A test-only endpoint (Development or a setting) that blocks the UI thread, for the exit test.
- [ ] Tests with a fake notifier and fake probes.

### 7.3 GitHub Actions: build and test
- [ ] `.github/workflows/ci.yml`: Linux job (restore, build, `dotnet run tools/gen-theme.cs -- --check`, Core/Widgets/App tests); Windows job (agent and StatusRelay build, agent tests).
- [ ] Cache NuGet; upload test results.
- [ ] Badge in the README.

### 7.4 Snapshot tests
- [ ] A headless harness: render a view model's view at its preferred width × 320, in Day and Night, with fixed data and a fixed clock; save PNG.
- [ ] Snapshots for each widget's normal, stale and error states, the info sheet, the context panel and the Slack banner.
- [ ] Compare with a per-pixel tolerance (font rendering differs slightly between Windows and Linux: keep snapshots per OS, or run them only on Linux in CI).

### 7.5 bUnit admin tests
- [ ] bUnit + MudBlazor test setup.
- [ ] Screen page: renders, save writes `Screen`/`Night`/`Display:Rotation`, invalid times refused.
- [ ] Layout page: renders the shipped layout, add/remove/reorder, errors block Save, Save writes `CustomLayout`, Reset removes it.
- [ ] Login: the 6th attempt in a minute gets 429.

### 7.6 On the Pi: exit test
- [ ] Block the UI thread: restarted by systemd within ~30 s; the log says why.
- [ ] Screen dark for 10 min: no watchdog restart.
- [ ] CI green on a push.
- [ ] Idle CPU at steady state under 5 %.

## Results

| Item | Value |
|---|---|
| Idle CPU, screen on, steady state: before / after | 6.4 % (Phase 6, 14 min) / |
| Watchdog: UI blocked → restarted after | |
| CI run time (Linux / Windows) | |

## Notes and surprises

## Docs to update when done

| Doc | What changes |
|---|---|
| [06-deployment-and-operations.md](../06-deployment-and-operations.md) | CI, watchdog; no releases, no overlay FS |
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | The unit's `WatchdogSec`; overlay FS no longer suggested |
| [03-dashboard-app.md](../03-dashboard-app.md) | Performance budget as measured |
| [docs/pi-setup.md](../../docs/pi-setup.md) | Watchdog; drop the overlay FS mention |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | R9 (SD wear), R11 (Avalonia upgrades now caught by snapshots) |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 7 |
