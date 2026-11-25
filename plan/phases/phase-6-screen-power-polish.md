# Phase 6: Screen power, multi-page, and polish

**Status:** ✅ Done (2026-11-25; exit test passed on the panel; the frozen-picture bug found there and fixed; context-panel wake checked by unit test only, at your call; idle CPU with the screen on carried to Phase 7) · **Roadmap:** [07-roadmap.md § Phase 6](../07-roadmap.md)

## Goal

The panel goes dark when nobody is at the desk and comes back by itself. Night mode dims it in software. The two admin pages still missing (Screen and Layout) are built, so nothing day-to-day needs SSH or a hand edit of `settings.json`. A small badge shows when the Pi itself is unwell. The validated plan becomes user docs in `docs/`.

Multi-page with swipe and page dots was already done in Phase 4.6.

**Exit criteria (from the roadmap):** put both PCs to sleep, and the panel goes dark within about a minute. Wake either PC, or tap the panel, and it comes back on.

## Prerequisites

- Phase 0.6: DPMS from inside the Avalonia process turns the backlight fully dark and touch keeps working ([spikes/AvaloniaDrmHello/Dpms.cs](../../spikes/AvaloniaDrmHello/Dpms.cs)).
- Phase 3: `IKvmState` gives each PC's power (`Awake`, `DisplayOff`, `Asleep`, `Offline`).
- Phase 5: `ContextPanelState`. A context panel arriving must wake the screen (carried from Phase 5).
- Phase 5B: the Slack banner's quiet rules wait for "night mode" and "screen off" (carried from 5B).
- Not blocking: the Phase 5 Teams spike and the 5B exit test stay carried in their own phases.

## Decisions before starting (2026-11-25)

| Decision | Value | Reason |
|---|---|---|
| Where the logic lives | `ScreenPowerService` and `NightModeService` in **Core**, driven by a `TimeProvider`; the hardware behind `IScreenPower` in **App** | Same split as KVM (state in Core, GPIO driver in App), so the state machine gets unit tests without a Pi |
| `Screen:Method` | `Auto` (default), `Dpms`, `BlackOverlay`, `None`. `Auto` = DPMS under DRM, black overlay on the desktop | The black overlay makes screen-off visible when developing on Windows, where the plan had `NoOp`. `None` disables screen-off entirely |
| DPMS failure | If DPMS reports a failure, log it once and fall back to the black overlay for the rest of the run | A dark screen matters more than how it's dark; the admin Screen page shows which method is in use |
| Swallowing the waking tap | A transparent input catcher on top of every layer while the screen is off; the tap that hits it wakes the screen and goes no further | Simplest way to guarantee the tap never reaches a KVM button or a launcher |
| Manual override | **Off now** (until any PC wakes or the screen is tapped) and **Keep on** (until turned off again, not persisted across restarts) | 04 § Screen power. "Keep on" isn't persisted, so a forgotten override can't keep the panel lit forever |
| Grace countdown | A top-centre status toast "Screen off in 45 s" for the last 45 s of the grace period; any touch restarts the grace | design/03 § Timings. *As built:* drawn by the screen layer itself; a general toast host waits until something else needs one |
| Night mode schedule | `Night:Mode` = `Off`, `Sun` (sunset → sunrise, from the weather data; default) or `Schedule` (fixed times, default 21:00–07:00). "Night now" on the info sheet flips it until the next scheduled change | 01 § Night palette. `Sun` falls back to the fixed times when there's no weather data yet |
| Pi health badge | Shown **only when something is wrong now**: under-voltage or ≥ 80 °C (danger), throttling (warn). Top right of the clock card, beside "NOT SYNCED" (which stays separate). *As built:* not its own tap target; long-press the clock for the info sheet | A badge that's always on is noise. Sticky "since boot" flags show on the info sheet and Status page, not the badge |
| Layout page options editor | A typed form generated from each widget's `OptionsType` (bool, number, string, enum; unknown types as raw JSON) | `IWidgetDescriptor.OptionsType` already exists, so new widgets get an editor for free |
| Layout page preview | An HTML preview of the draft at 1480×320 (proportional boxes using the same width rules as the panel), plus the live screenshot after saving | A server-rendered screenshot of an unsaved layout would need a second Avalonia tree; not worth it |
| Where the Layout page saves | A new `CustomLayout` section in settings.json, which replaces `Dashboard` when it has pages; **Reset to default** removes it | Found while building: configuration merges arrays **by index** across files, so 2 pages saved over the shipped 3 would leave the shipped third page in place |
| Rotation on the Screen page | Editable, with "Applies after restart" and a Restart button | Rotation is set when the DRM output starts |

## Task order

```mermaid
flowchart TD
    S1["6.1 Core: ScreenPowerService + tests"] --> S2["6.2 App: IScreenPower (DPMS, black overlay), tap catcher, toast host"]
    S2 --> S3["6.3 Wake sources and quiet rules: context panel, Slack banner, info sheet"]
    N1["6.4 Core: NightModeService + tests"] --> N2["6.5 App: night palette switch, cross-fade"]
    N2 --> S3
    H["6.6 Pi health badge"]
    S3 --> A1["6.7 Admin Screen page"]
    N2 --> A1
    L["6.8 Admin Layout page"]
    A1 --> P["6.9 On the Pi: exit test, night checks"]
    H --> P
    L --> P
    P --> D["6.10 docs/"]
```

## Tasks

### 6.1 Core: `ScreenPowerService` ✅
- [x] `ScreenOptions` (`Screen` section): `OffGraceSeconds` 60, `TouchWakeSeconds` 30, `TreatDisplayOffAsAsleep` true, `CountdownSeconds` 45, `Method` Auto.
- [x] States `On`, `Grace`, `Off`, `TouchWake` ([04 § Screen power](../04-widgets.md#screen-power-not-a-widget-but-driven-by-kvm-state)). "All PCs idle" = every configured machine `Asleep`, `Offline`, or (if `TreatDisplayOffAsAsleep`) `DisplayOff`.
- [x] Inputs: KVM state changes, `NoteTouch()` (from the UI), `Wake(reason)` (context panel), overrides `TurnOffNow()` and `KeepOn(bool)`.
- [x] Outputs: `IsScreenOn`, `State`, `SecondsUntilOff` (for the countdown), `Changed` event; calls `IScreenPower.SetOnAsync` only on a real change.
- [x] At startup: stay on until the first full grace period passes (agents need a few seconds to connect).
- [x] Unit tests with `FakeTimeProvider`: every transition in the diagram, DisplayOff toggle, override behaviour, touch during grace restarts it, no machines configured = never off.

**As built:** [Screen/ScreenPowerService.cs](../../src/DeskDashboard.Core/Screen/ScreenPowerService.cs), [ScreenOptions.cs](../../src/DeskDashboard.Core/Screen/ScreenOptions.cs), [IScreenPower.cs](../../src/DeskDashboard.Core/Screen/IScreenPower.cs). No start-up hold was needed: agents connect within seconds, well inside the 60 s grace, so the screen is back On before anything happens. A context panel wakes the screen only when it's on the selected PC (or none is selected). Calls to `IScreenPower` are made in order and inline, so implementations must not block. 16 tests.

### 6.2 App: screen hardware, tap catcher, toast host ✅
- [x] `IScreenPower` in Core; `DrmDpmsScreenPower` (from the spike's `Dpms.cs`, card from `Display:DrmCard`), `BlackOverlayScreenPower`, `NoScreenPower`. Chosen by `Screen:Method` and DRM vs desktop.
- [x] DPMS failure → log once, switch to the black overlay.
- [x] `ScreenLayer` in `MainView`, above the overlays: black and opaque in black-overlay mode, transparent otherwise; hit-testable only while off; a press wakes the screen and is handled.
- [x] `ToastHost`: one toast at a time, top-centre pill for status toasts ([design/02 § Toasts](../design/02-components.md)), 160 ms fade. Used here for "Screen off in N s".
- [x] Touches anywhere call `ScreenPowerService.NoteTouch()` (same tunnel handler as the idle-return).
- [x] Health payload: `/api/v1/health` reports the screen state and method.

**As built:** [Screen/Dpms.cs](../../src/DeskDashboard.App/Screen/Dpms.cs) (from the spike; now returns success), [ScreenPowers.cs](../../src/DeskDashboard.App/Screen/ScreenPowers.cs) (`DrmDpmsScreenPower` runs on the UI thread beside Avalonia's use of the fd; `BlackOverlayScreenPower`; `ScreenPowerFactory`), [Views/ScreenLayer.cs](../../src/DeskDashboard.App/Views/ScreenLayer.cs) (countdown pill, black overlay, catcher). `AppInfo.UsesDrm` is set before the host starts, so the factory can tell DRM from desktop. When the screen goes off, overlays close, the Slack banner hides and Home shows. `/api/v1/health` has `screen` (e.g. "Off (DPMS)"); `POST /api/v1/screen/{off|on|keep-on}` (admin cookie or agent token). **Checked on the dev PC:** grace → countdown pill → black overlay after 12 s; `screen/on` → TouchWake.

### 6.3 Wake sources and quiet rules ✅
- [x] A context panel arriving on the selected PC wakes the screen (Phase 5 carry).
- [x] Slack banner: suppressed in night mode and while the screen is off; badges still update (5B carry, [12](../12-slack.md)).
- [x] Info sheet: enable **Night mode** (toggle "Night now") and **Screen off** (off now).

**As built:** the context-panel wake is in the service (6.1). `SlackDisplayOptions.ShouldBanner(…, quiet)`. The info sheet's Night mode row has the mockup's switch; Screen off says "until a PC wakes".

### 6.4 Core: `NightModeService` ✅
- [x] `NightOptions` (`Night` section): `Mode` (Off, Sun, Schedule), `Start` "21:00", `End` "07:00".
- [x] `IsNight` from the mode, the weather snapshot's sunrise/sunset (local time zone), or the fixed times; re-evaluated each minute and on settings change; manual flip until the next scheduled change.
- [x] Tests: Sun with and without weather data, schedules across midnight, manual flip expiring at the next boundary, time-zone change.

**As built:** [Screen/NightModeService.cs](../../src/DeskDashboard.Core/Screen/NightModeService.cs). Sun mode takes the latest sunrise or sunset before now from the weather's daily rows (data more than a day old falls back to the fixed times). A manual flip remembers the automatic value at that moment and ends when the automatic value changes. Re-evaluated every 30 s and on weather or settings changes (the time-zone service already clears .NET's cached zone). 16 tests.

### 6.5 App: night palette ✅
- [x] Set `Application.RequestedThemeVariant` to `AppThemeVariants.Night` / `Day` on the UI thread when `IsNight` changes.
- [x] 2 s cross-fade (`BrushTransition` on the main surfaces) per [01 § Night palette](../design/01-design-system.md#night-palette); check nothing flickers or rebuilds.
- [x] design/03 open question 4: **keep the 3-day strip at night** (you, 2026-11-25).

**As built:** [Views/NightFade.cs](../../src/DeskDashboard.App/Views/NightFade.cs). Instead of `BrushTransition`s on every surface, a snapshot of the panel in the old palette is laid on top, the variant is swapped underneath, and the snapshot fades out over 2 s (no fade while the screen is dark). Checked on the dev PC: the whole panel takes the night palette. The cross-fade and the 3-day-strip question still need a look on the panel (6.9).

### 6.6 Pi health badge ✅
- [x] `PiHealthMonitor` (Core, hosted): reads `ISystemStatus` every 30 s; `Problem` = under-voltage now, throttled now, or ≥ 80 °C; `Changed` event.
- [x] Badge in the clock card's top-right corner (warn or danger colour, line icon); tap opens the info sheet. Hidden when fine.
- [x] Status page and info sheet keep the full detail (sticky flags included).

**As built:** [Diagnostics/PiHealthMonitor.cs](../../src/DeskDashboard.Core/Diagnostics/PiHealthMonitor.cs) (`PiHealth.From` holds the rules); the badge is in [ClockWidgetView.axaml](../../src/DeskDashboard.Widgets/Clock/ClockWidgetView.axaml), with a style class so the night palette applies. 8 tests.

### 6.7 Admin Screen page (`/screen`) ✅
- [x] Live state: on/off, which state, seconds until off, method in use (and DPMS fallback if it happened), night now or not and why.
- [x] Settings: grace, touch-wake, DisplayOff counts as asleep, method; night mode (off, sun, schedule with times); rotation 90/270 ("applies after restart" with a Restart button). Save through `SettingsStore`.
- [x] Test buttons: screen off now, screen on, keep on; night now.
- [x] Nav entry.

**As built:** [ScreenPage.razor](../../src/DeskDashboard.Admin/Components/Pages/ScreenPage.razor). Rotation is saved on its own as `Display:Rotation`; changing rotation, or DPMS ↔ black overlay, shows "Restart now". Rendered on the dev PC with a throwaway data directory.

### 6.8 Admin Layout page (`/layout`) ✅
- [x] Pages: add, remove, rename id, reorder (Home stays first).
- [x] Widgets per page: add from the registered types, remove, reorder, width (px or `*`), options form from `OptionsType`.
- [x] Validation with the same rules as `DashboardLayout.Read`: problems listed before Save; at least one page.
- [x] Preview at 1480×320, scaled to the browser width; after Save, the live screenshot.
- [x] Save writes the layout to `settings.json` (as `CustomLayout`, see Decisions); the panel rebuilds live (already supported). **Revert** reloads the saved layout.
- [x] Tests: layout ↔ settings round trip, width parsing, options form type mapping.

**As built:** [LayoutDraft.cs](../../src/DeskDashboard.Core/Layout/LayoutDraft.cs) (the draft, checks, the Grid's width rules for the preview, typed JSON; `OptionField` reads the options class: bool, number, text, enum; nested options are left alone) and [LayoutPage.razor](../../src/DeskDashboard.Admin/Components/Pages/LayoutPage.razor). Saved to `CustomLayout` (see Decisions); `SettingsStore.RemoveSectionAsync` backs **Reset to default**. Nothing forces Home to stay first beyond the label. 10 tests. **Checked on the dev PC:** the page renders the shipped layout (preview: Weather 672 px, as on the panel); a one-page `CustomLayout` written to settings.json rebuilt the panel live to one page.

### 6.9 On the Pi: exit test and night checks
- [x] Deploy. Both PCs to sleep → dark within about a minute (record the time). Wake either PC → on (record). Tap while dark → on, the tap did nothing else. *(2026-11-25; see Results. Found and fixed the frozen-picture bug on the way: see Notes.)*
- [ ] ~~Context panel while dark → on.~~ Skipped on the panel at your call; covered by `ScreenPowerTests.A_context_panel_on_the_selected_pc_wakes_the_screen`.
- [x] Night: the cross-fade "worked beautifully" (you, 2026-11-25). The two palette items carried from Phase 2 (day palette too bright at night? text-3 visible?) weren't reported as problems; left open in design/README for whenever night mode has been lived with.
- [x] Idle CPU with the screen off: **6.8 % of one core** (whole process, 5 min dark throughout, 16:33–16:38). About the same as with the screen on (6.4 % at 14 min), so the cost isn't rendering. Over the 5 % budget: carried to Phase 7. *(An earlier 1.2 % came from per-thread deltas, which miss short-lived threads.)*

### 6.10 `docs/`
- [x] `docs/pi-setup.md`, `docs/power-wiring.md`, `docs/kvm-interface.md`, `docs/agent-install.md`, `docs/adding-a-widget.md`, from the validated plan ([02](../02-raspberry-pi-setup.md), [09](../09-kvm-control-hardware.md), [05](../05-kvm-agent.md), [04 § Guidance](../04-widgets.md)). `docs/README.md` as the index.

## Results

| Item | Value |
|---|---|
| Both PCs asleep → screen dark | **60 s** after the last PC went idle (Home's display off 16:23:44 → DPMS off 16:24:44; Work's display already off), as set. A grace was also cancelled by Home waking 48 s in |
| PC wakes → screen on | **Same second** (Home display on 16:25:08 → DPMS on 16:25:08); the stuck-render kick fired and recovered, no restart |
| Tap while dark → picture | Immediate (DPMS on), with the right time after 2 min dark; the stuck render loop is detected and kicked within 0.6 s |
| Idle CPU, screen on / off | **Off: 6.8 %** of one core (whole process, 5 min dark throughout). On, no admin page open (deployed 2026-11-25): 17 % of one core over the first 30 s, falling to 8 % three minutes after start, almost all on the UI thread; 316 MB RSS, 62 °C, `throttled=0x0`. 6.4 % at 14 min. Over the 5 % budget: Phase 7 |
| Night palette: day too bright at night? | Not reported as a problem; left open |
| Night palette: text-3 visible? | Not reported as a problem; left open |

## Notes and surprises

- **Found by you on the Pi (2026-11-25): after Screen off and a tap, the panel came back frozen on the info sheet** while touch acted on Home underneath. Cause, from Avalonia 12.1.6's source (`DrmOutput.RenderSession.Dispose`): it ignores `drmModePageFlip`'s result and then `poll`s the DRM fd with no timeout for the flip event. A frame drawn while DPMS is off (here, closing the sheet; normally any clock minute tick) has its flip rejected, so the render thread waits forever. Phase 0's spike never drew anything while dark, so it didn't show. Fix: after DPMS on, the screen layer asks for an animation frame; if none comes within 600 ms it flips the CRTC to the buffer it's already showing, on Avalonia's own fd (`Dpms.KickFlip`), whose event releases the wait; then it repaints the whole panel for one frame. If rendering is still stuck it restarts the app. DPMS off also waits 300 ms so the frame that closes overlays is shown first. **Checked on the panel:** dark for 2 min, clock ticked, tap → "flip kicked on fd 329 (crtc 102, fb 724)", right time, buttons responsive, no restart.

- **Configuration merges arrays by index.** A layout saved over `Dashboard` with fewer pages would keep the shipped extras, so the admin site saves `CustomLayout` instead (see Decisions). Anything else saved as a list over a shipped list has the same trap (KVM machines were safe only because the count matched).
- **Configuration turns JSON `true` into "True":** the layout draft normalises booleans so the options form matches.
- **`@bind-Value` on a missing dictionary key throws on first render.** The Layout page's 500 only showed up when the page was actually fetched; fetch every new admin page once.
- MudBlazor 9: `MudTextField` takes `Margin="Margin.Dense"`, not `Dense`.

## Decisions made

See **Decisions before starting** (with the as-built changes) and the decisions log in [08](../08-risks-and-open-questions.md). Added on the way: the Layout page saves `CustomLayout`; the stuck-render kick after DPMS on; keep the weather's 3-day strip at night.

## Docs to update when done

| Doc | What changes |
|---|---|
| [04-widgets.md](../04-widgets.md) | Screen power as built; settings names; Pi health |
| [03-dashboard-app.md](../03-dashboard-app.md) | Night mode, screen layer, toast host |
| [10-web-admin.md](../10-web-admin.md) | Screen and Layout pages as built |
| [design/README.md](../design/README.md) | Tick the night checks; status |
| [design/03-screens-and-flows.md](../design/03-screens-and-flows.md) | Open question 4 answered |
| [12-slack.md](../12-slack.md) | Quiet rules done |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | Decisions above |
| [07-roadmap.md](../07-roadmap.md) | Tick Phase 6 |
| [README.md](../README.md) | `docs/` exists |
