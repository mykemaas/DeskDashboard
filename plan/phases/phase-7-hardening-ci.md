# Phase 7: Hardening and CI

**Status:** 📝 Planned · **Roadmap:** [07-roadmap.md § Phase 7](../07-roadmap.md)

## Goal

The panel recovers by itself from anything short of a hardware fault, every push is built and tested on GitHub, a release is one tag away, and a regression in a widget's look or an admin page shows up in a test rather than on the desk. Idle CPU gets back under the 5 % budget.

**Exit criteria:** kill the UI thread's progress on the Pi (a test endpoint that blocks it) and systemd restarts the app within about 30 s with nothing on the panel needing a hand. A pushed tag produces a GitHub release with the Pi tarball and the agent package, and `deploy.ps1 -FromRelease <tag>` installs it. Idle CPU with the screen on is under 5 % of one core at steady state.

## Prerequisites

- Phase 6: screen power. The watchdog must not fire while the screen is dark (rendering is stalled then by design; see phase-6 Notes).
- A GitHub remote exists (`origin` → `github.com/mykemaas/DeskDashboard`); there's no `.github/` yet.
- Already done, so not in this phase: login rate-limiting (5 per minute per address, `AdminHosting.cs`; only a test is added here), `Type=notify` in the unit.
- Not blocking, still carried in their own phases: the Phase 4 headset check, the Phase 5 Teams spike, the 5B exit test and `rate_limits` spike, the R26 status-line check.

## Decisions before starting (proposed, 2026-11-25)

| Decision | Proposal | Reason |
|---|---|---|
| Watchdog | `WatchdogSec=30` in the unit; the app sends `WATCHDOG=1` every 10 s **only if** the UI thread answers within 5 s and, while the screen is on, an animation frame arrives (render loop alive) | Catches a hung UI thread and a stuck renderer (the Phase 6 bug class) without false alarms while dark |
| CI | GitHub Actions on `ubuntu-latest`: restore, build, `gen-theme --check`, all tests (the agent's tests on `windows-latest`), on every push and PR | The agent is Windows-only; the rest builds on Linux |
| Releases | On a `v*` tag: publish `linux-arm64` tarball + agent package zip as release assets; `deploy.ps1 -FromRelease <tag>` downloads instead of building | One source for what's on the Pi. **Your call:** is the repo private (assets need a token to download)? |
| Overlay FS | Optional and off by default; `deploy/pi/update.sh` detects it, disables it, reboots, deploys, re-enables | SD wear is a long-term risk (R9), but an overlay makes every deploy a reboot |
| Snapshot tests | Avalonia.Headless renders each widget at its preferred size in fixed states (day and night) to PNG; compared with checked-in images with a small tolerance; `--update-snapshots` to accept | Catches layout and palette regressions; the views are already headless-testable |
| Admin tests | bUnit for Screen, Layout, Location and KVM pages (render, save path, validation) | The Layout page's 500 in Phase 6 was only caught by fetching it |
| HTTPS | Not now; revisit only if the admin site is reachable from outside the LAN | LAN-only, cookie auth, rate-limited login (10 § Security) |

## Task order

```mermaid
flowchart TD
    C["7.1 Idle CPU: find and fix"] --> W["7.2 Watchdog"]
    CI["7.3 GitHub Actions: build and test"] --> R["7.4 Releases and deploy -FromRelease"]
    S["7.5 Snapshot tests"] --> CI
    B["7.6 bUnit admin tests"] --> CI
    O["7.7 Optional overlay FS + update.sh"]
    W --> X["7.8 On the Pi: exit test"]
    R --> X
    O --> X
```

## Tasks

### 7.1 Idle CPU with the screen on
- [ ] Measure at steady state (≥ 30 min after start, no admin page open), per thread, screen on: Phase 6 saw 6–8 % (6.4 % at 14 min), almost all on the main thread. Screen off: ~1.2 %.
- [ ] Find what redraws or polls: Avalonia's render loop with no dirty regions should cost almost nothing. Suspects: a running transition or animation that never ends (countdown pill, night fade, slide), a binding updating every second, the KVM widget's timers, `PiHealthMonitor`'s `vcgencmd` process every 30 s.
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

### 7.4 Releases
- [ ] `.github/workflows/release.yml` on `v*` tags: the same publish commands as `deploy.ps1` (self-contained `linux-arm64` ReadyToRun; agent single-file; ddstatus trimmed), tarball + agent zip, GitHub release with notes from the tag.
- [ ] Version from the tag (`-p:Version=`), shown in `/api/v1/health` and the agent.
- [ ] `deploy.ps1 -FromRelease <tag>`: download the assets (via `gh release download`), skip the build.

### 7.5 Snapshot tests
- [ ] A headless harness: render a view model's view at its preferred width × 320, in Day and Night, with fixed data and a fixed clock; save PNG.
- [ ] Snapshots for each widget's normal, stale and error states, the info sheet, the context panel and the Slack banner.
- [ ] Compare with a per-pixel tolerance (font rendering differs slightly between Windows and Linux: keep snapshots per OS, or run them only on Linux in CI).

### 7.6 bUnit admin tests
- [ ] bUnit + MudBlazor test setup.
- [ ] Screen page: renders, save writes `Screen`/`Night`/`Display:Rotation`, invalid times refused.
- [ ] Layout page: renders the shipped layout, add/remove/reorder, errors block Save, Save writes `CustomLayout`, Reset removes it.
- [ ] Login: the 6th attempt in a minute gets 429.

### 7.7 Optional read-only overlay FS
- [ ] `deploy/pi/update.sh` (run by `deploy.ps1`): if the overlay is on, `raspi-config nonint disable_overlayfs`, reboot, deploy, re-enable, reboot; otherwise deploy as now.
- [ ] Settings writes (`/var/lib/deskdashboard`) need a writable place with the overlay on: a small writable partition or bind mount, or accept that admin changes are lost on reboot (no). Decide on the Pi.
- [ ] docs/pi-setup.md section.

### 7.8 On the Pi: exit test
- [ ] Block the UI thread: restarted by systemd within ~30 s; the log says why.
- [ ] Screen dark for 10 min: no watchdog restart.
- [ ] Tag a release; `deploy.ps1 -FromRelease`; the health endpoint shows the tag's version.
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
| [06-deployment-and-operations.md](../06-deployment-and-operations.md) | CI, releases, `-FromRelease`, watchdog, overlay |
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | The unit's `WatchdogSec`; overlay FS |
| [03-dashboard-app.md](../03-dashboard-app.md) | Performance budget as measured |
| [docs/pi-setup.md](../../docs/pi-setup.md) | Releases, overlay |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | R9 (SD wear), R11 (Avalonia upgrades now caught by snapshots) |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 7 |
