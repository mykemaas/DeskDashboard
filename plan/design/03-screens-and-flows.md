# 03: Screens and Flows

## Screen inventory

| Screen | Layer | Opened by | Closed by | Mockup |
|---|---|---|---|---|
| Home page | Pages | Default; 30 s of inactivity on another page | Swipe left | [01](mockups/01-home.html) |
| PC Controls page | Pages | Swipe left; tap the page dots | Swipe right; 30 s of inactivity | [04](mockups/04-pc-controls.html) |
| Work page | Pages | Swipe left from PC Controls; tap the page dots | Swipe right; 30 s of inactivity | [11](mockups/11-claude-code.html), [12](mockups/12-slack.html) |
| Slack banner | Overlay (top) | A DM or mention arrives (not in night mode, not over a call panel) | 6 s; tap opens the Slack feed | [12](mockups/12-slack.html) |
| Slack feed | Overlay | Tap a Slack banner or the Slack widget | ✕, scrim, 30 s | [12](mockups/12-slack.html) |
| Claude Code sessions | Overlay | Tap the Claude Code widget | ✕, scrim, 30 s | [11](mockups/11-claude-code.html) |
| Weather detail | Overlay | Tap the weather tile | ✕, scrim, 30 s, context panel arrives | [02](mockups/02-weather-detail.html) |
| KVM details | Overlay | Long-press either KVM button | ✕, scrim, 30 s | [03](mockups/03-kvm.html) |
| More launchers | Overlay | Tap "More" | ✕, scrim, launching an app, 30 s | [04](mockups/04-pc-controls.html) |
| Info sheet | Overlay | Long-press the clock | ✕, scrim, 30 s | [07](mockups/07-info-sheet.html) |
| Context panel | Context | The selected PC's agent reports an active profile | Profile ends; KVM switches; swipe right | [05](mockups/05-context-zoom.html), [05b](mockups/05b-context-teams.html), [06](mockups/06-context-sc2.html) |
| Call ringing on the other PC | KVM button | That PC reports a profile with `NotifyWhenNotSelected` (Teams incoming call) | Call answered elsewhere or stops ringing; tapping switches the KVM | [05b](mockups/05b-context-teams.html) |
| Edge tab | Context | Tap ◀ on a context panel | Tap the tab (restores the panel) | [05](mockups/05-context-zoom.html) |
| Toasts | Overlay (top) | State changes | 2 s | all |
| Screen off | — | All PCs idle for 60 s; info sheet; admin site | Any PC wakes; a tap; a context panel | [08](mockups/08-screen-and-night.html) |

## Layers

The root view has three layers, drawn bottom to top ([03-dashboard-app.md](../03-dashboard-app.md#concepts)):

```mermaid
flowchart BT
    Pages["Pages layer<br/>Home · PC Controls (swipe between them)"]
    Context["Context layer<br/>context panel or edge tab"]
    Overlays["Overlay layer<br/>scrim + one overlay · toasts"]
    Pages --> Context --> Overlays
```

- A context panel arriving **closes any open overlay**, because the panel is about what you're doing right now.
- Toasts are drawn above everything, including overlays.
- The clock is never covered except by Full-width panels and overlays.

## Navigation

```mermaid
flowchart LR
    Home["Home page"] -- "swipe left" --> Controls["PC Controls"]
    Controls -- "swipe right · 30 s idle" --> Home
    Controls -- "swipe left" --> Work["Work page<br/>Claude Code · Slack"]
    Work -- "swipe right" --> Controls
    Work -- "tap Slack" --> Feed["Slack feed"]
    Work -- "tap Claude Code" --> CS["Claude Code sessions"]
    Home -- "tap weather" --> WD["Weather detail"]
    Home -- "long-press clock" --> Info["Info sheet"]
    Home -- "long-press KVM" --> KD["KVM details"]
    Controls -- "tap More" --> More["More launchers"]
    WD & Info & KD & More & Feed & CS -- "✕ · scrim · 30 s" --> Back(("previous page"))
    Info -- "Screen off" --> Off["Screen off"]
    Off -- "tap (swallowed) · PC wakes" --> Home
```

## Gesture map

| Where | Tap | Long-press (600 ms) | Swipe |
|---|---|---|---|
| Clock | — | Info sheet | Page change |
| Weather tile | Weather detail | — | Page change |
| KVM button (other PC) | Switch the KVM to it | KVM details | Page change |
| KVM button (selected) | Nothing | KVM details | Page change |
| PC name (PC Controls) | Return to the selected PC | Target the other PC | — |
| Launcher tile | Launch on the target PC | — | — |
| Context panel tile | Send the action (two taps if `Confirm`) | — | Right: dismiss the panel |
| Context panel header | ◀ minimises | — | Right: dismiss the panel |
| Slack banner | Open the Slack feed | — | Up: dismiss |
| Slack widget / Claude Code widget | Open the feed / the sessions overlay | — | Page change |
| Page dots | Next page | — | — |
| Anywhere, screen off | Wake for 30 s (the tap is swallowed) | — | — |

## Timings

| Behaviour | Value | Setting |
|---|---|---|
| Inactivity: close overlays, return to Home | 30 s | `Dashboard:InactivitySeconds` |
| KVM confirmation timeout | 4 s | `Kvm:Switch:ConfirmSeconds` |
| Confirmed toast | 2 s | — |
| Tile ✓ / ⚠ badge | 1.5 s | — |
| Two-tap confirm window | 2 s | — |
| Screen-off grace | 60 s (countdown toast for the last 45 s) | `Screen:OffGraceSeconds` |
| Touch-wake | 30 s | `Screen:TouchWakeSeconds` |
| Context profile debounce (on the PC) | 1.5 s | agent `panels.json` |
| Target-other-PC timeout | 30 s | — |

## Key flows

### Switch the KVM from the panel

```mermaid
sequenceDiagram
    actor You
    participant Btn as KVM button
    participant Sw as KvmSwitchService
    participant State as KvmStateService
    You->>Btn: Tap "Work"
    Btn->>Btn: Dashed outline, "Switching…" (immediately)
    Btn->>Sw: SelectAsync("work")
    Sw->>State: Wait for confirmation (up to 4 s)
    alt Work agent reports keyboard present
        State-->>Btn: Work selected
        Btn->>Btn: Work fills, toast "Switched to Work"
    else No confirmation
        State-->>Btn: Unconfirmed
        Btn->>Btn: ⚠ "Didn't confirm", neither PC filled
    end
```

### A context panel follows the KVM

1. Zoom starts a meeting on **Work** while **Home** is selected. The Work agent reports `zoom-meeting`, but nothing appears, because Work isn't selected.
2. You tap Work. Once the switch is confirmed, the Zoom panel slides in with Work's orange edge.
3. You switch back to Home. The panel slides out; Home has no active profile.
4. The meeting ends. The Work agent reports no profile, and nothing changes on the panel.

### Answer a Teams call ringing on the other PC

1. You're on **Home**. A Teams call rings on **Work**. The Work agent reports `teams-incoming`, which has `NotifyWhenNotSelected`.
2. The Work KVM button gets a ring in Work's accent colour and reads "Teams call ringing · tap to switch". A toast says "Teams call on Work". The screen wakes if it was off.
3. You tap Work. The KVM switches, and the incoming-call panel slides in: Accept with video, Accept audio, Decline.
4. You tap Accept audio. Teams answers, `teams-incoming` ends, and the `teams-meeting` panel replaces it while the call lasts.

## Admin site information architecture

```mermaid
flowchart LR
    Status["Status<br/>live panel image · KVM · Pi health · events"]
    Loc["Location and Time"]
    KVM["KVM<br/>machines · token · agent configs · switch"]
    PCC["PC Controls<br/>launchers + panels per PC (read-only)"]
    Screen["Screen<br/>power rules · night mode · rotation"]
    Layout["Layout<br/>pages · widget widths · options · preview"]
    Int["Integrations (later)"]
    Sys["System<br/>logs · restart · reboot · backup"]
    Status --- Loc --- KVM --- PCC --- Screen --- Layout --- Int --- Sys
```

- A left navigation on desktop; on a phone it collapses to a top menu, with cards stacked in one column.
- Every editing page has a **live preview** built from the real panel components, plus **Save** and **Cancel/Revert**. Nothing applies until you save.
- Pages that only show state (Status, PC Controls) update live over the Blazor circuit.

## Open design questions

| # | Question | Leaning |
|---|---|---|
| 1 | Should the KVM tile on page 2 be 300 px, or should page 2 drop the KVM entirely and use a coloured header for the target PC? | Keep it. It's the control you reach for most, and it explains which PC the controls act on. |
| 2 | Should Zoom's mute button show real mute state (v2, UI Automation)? | Yes, once the spike proves it. Until then, buttons are stateless and the panel never shows "muted". |
| 3 | Seconds on the clock? | Off by default (one redraw per minute saves CPU). A setting only. |
| 4 | Should night mode also hide the 3-day strip and meta row, for a calmer screen? | Try it on the panel in Phase 6. It's a layout option, not a palette change. |
| 5 | Should launcher icons be full-colour app icons, or monochrome to match the line icons? | Full colour. Recognition matters more than consistency here, and they sit on their own page. |
| 6 | Is a light theme needed for a bright room? | No, not for v1. Revisit only if the panel washes out in daylight. |
