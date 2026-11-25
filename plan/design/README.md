# Design

The visual and interaction design for DeskDashboard: the 1480×320 touch panel, the web admin site, and the PC agent's tray menu and editor.

**Status:** ✅ Validated on the panel (2026-11-25, Phase 2). The night palette and its 2 s cross-fade are in use since Phase 6; its two contrast items below stay open until it has been lived with.

## Contents

| File | Contents |
|---|---|
| [01-design-system.md](01-design-system.md) | Canvas and physical size, colour tokens (day and night), type scale, spacing, shape, motion, icons, touch targets, and how the tokens map to `Theme.axaml` |
| [02-components.md](02-components.md) | Each component's dimensions, states and behaviour: card host, Clock, Weather, KVM button, tile, slider, overlay, context panel, toast, page dots |
| [03-screens-and-flows.md](03-screens-and-flows.md) | Screen inventory, UI layers, navigation and gestures, timings, the admin site's information architecture, and open design questions |
| [mockups/](mockups/index.html) | **HTML mockups at 1:1** and a **clickable prototype**. Open `mockups/index.html` in a browser. |

## Mockups

All mockups are plain HTML, CSS and JS. They need no build and open straight from disk, but they load the Inter font from Google Fonts.

| Page | Shows |
|---|---|
| [00-prototype.html](mockups/00-prototype.html) | **Clickable prototype:** KVM switching (confirmed and unconfirmed), weather overlay, info sheet, page swipe, PC Controls, Zoom, Teams (meeting and incoming call) and StarCraft II panels, Slack banners and badges, Claude Code usage, the Work page, screen-off flow, night mode |
| [01-home.html](mockups/01-home.html) | Home page: default, Work selected, degraded (offline), first run, alternative layout |
| [02-weather-detail.html](mockups/02-weather-detail.html) | Weather detail overlay (day and night) |
| [03-kvm.html](mockups/03-kvm.html) | Every KVM state, plus the long-press details overlay |
| [04-pc-controls.html](mockups/04-pc-controls.html) | PC Controls page: Work, Home muted, "More" overlay, asleep, targeting the other PC |
| [05-context-zoom.html](mockups/05-context-zoom.html) | Zoom panel: in, ✓ and armed, refused, minimised, mid-slide, Half width |
| [05b-context-teams.html](mockups/05b-context-teams.html) | Teams panel: meeting, ✓ and armed, focus refused, incoming call, call ringing on the other PC |
| [06-context-sc2.html](mockups/06-context-sc2.html) | Grouped panel with tabs (StarCraft II Cheats) |
| [07-info-sheet.html](mockups/07-info-sheet.html) | Long-press the clock: admin URL, QR code, quick toggles |
| [08-screen-and-night.html](mockups/08-screen-and-night.html) | Night palette, screen off, touch-wake, grace countdown |
| [11-claude-code.html](mockups/11-claude-code.html) | Claude Code usage widget: subscription, API, gateway, stale, cost-only, shared account, not connected; KVM badge; detail overlay |
| [12-slack.html](mockups/12-slack.html) | Slack: arrival banner, KVM badges, burst, feed overlay, Work-page widget, huddle panel |
| [09-admin-site.html](mockups/09-admin-site.html) | Admin site: Status, Location & Time, KVM, Layout |
| [10-agent-editor.html](mockups/10-agent-editor.html) | PC agent: tray menu and the Launchers & Panels editor |

On a panel page, press **m** to outline every card and tile, and **n** to switch to the night palette. Add `?full` to the URL to stop the page from scaling the panel down to fit the window.

The mockups are built from shared parts in [mockups/assets/](mockups/assets/):

- `tokens.css`: the design tokens. The app's `Theme.axaml` is generated from it by `dotnet run tools/gen-theme.cs` (see [01 § Mapping to Avalonia](01-design-system.md#mapping-to-avalonia-themeaxaml)).
- `components.css`: component styles. Class names match the components in [02](02-components.md).
- `parts.js`: one function per component and state, used by every mockup and the prototype, so they can't drift apart
- `overlays.js`: the weather detail and info sheet overlays
- `icons.js`: the line icon set (24 px grid, 2 px stroke)

To change how a component looks everywhere, edit `components.css` or `parts.js`, not the individual pages.

## Design principles

1. **Glanceable from arm's length.** The panel sits below the monitors, 60–80 cm away. The time, the temperature and the selected PC must read in under a second without leaning in. Big numerals, few words, one accent colour per PC.
2. **Hit it without looking.** Your hands come from the keyboard, often mid-game or mid-meeting. Targets are at least 56 px (11 mm), and context-panel buttons are around 115–190 px wide. Destructive actions need two taps.
3. **Fill means confirmed.** A PC is drawn filled only when its agent confirms it is selected. Pending, inferred and uncertain states are outlines with words. The panel never claims more than it knows (see [03-kvm.html](mockups/03-kvm.html)).
4. **Never blank.** Every widget has loading, stale and error states that keep their slot and say what to do. The clock always runs.
5. **Quiet by default.** It's a dark, still screen on your desk. Nothing animates unless something changed, and colour is reserved for meaning: PC identity, status, and weather tints.
6. **The panel shows; the PC configures.** Text entry happens in the admin site or the agent editor, never on the panel. The panel's only "settings" are the info sheet's toggles.
7. **One look, two densities.** The admin site uses the same tokens at web density. The agent follows Windows 11 conventions, so it feels native on the PC.

## Layout at a glance

```
┌──────────────┬──────────────────────────────────────┬──────────────┐
│ Clock 400    │ Weather *  (672 at the default)       │ KVM 360      │   12 px gutter all round
│              │                                       │  HOME ███    │   and between cards
│  10:42 AM    │  ☀ 72°F Sunny   3-day strip           │  WORK ░░░    │
└──────────────┴──────────────────────────────────────┴──────────────┘
            ← swipe → Page 2: [KVM 300] [PC Controls *]
            ← swipe → Page 3 (Work): [Claude Code 620] [Slack *]
            Context panel slides in over everything right of the clock
```

## Validate on the panel

These can't be settled in a browser. Checked in Phase 2 with the real panel and the Avalonia build ([phase-2 Results](../phases/phase-2-weather-touch-admin.md#results)):

- [x] The clock, temperature and KVM labels read easily from your seat. Note the distance. **Comfortable at about 45 cm (1.5 ft).** KVM labels to confirm in Phase 3.
- [ ] *(Phase 6)* The day palette isn't too bright at night with the panel's brightness set once. If it is, consider starting night mode earlier rather than adding dimming.
- [ ] *(Phase 6)* Night palette text-3 (contrast 2.3:1) is still visible. It's only used for hints, but confirm it isn't invisible.
- [x] 56 px targets near the bezel edges are easy to hit, given the touch layer's accuracy at the panel's edges.
- [x] Inter renders crisply at the panel's density (about 127 ppi) with Avalonia's Skia text rendering, and the tabular numerals don't shift.
- [x] The 250 ms slide-in holds 60 fps on the Pi 4. If not, fall back to a 120 ms fade. **Phase 4.6:** the page slide (300 ms) holds 62–69 fps on the Pi as a compositor implicit animation (a UI-thread transition managed ~40); context panels in Phase 5 should slide the same way.
- [x] The weather icons' tints are distinguishable on this LCD's viewing angle (it's viewed from above).
