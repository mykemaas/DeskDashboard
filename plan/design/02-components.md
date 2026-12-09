# 02: Components

Each component's size, states and behaviour. Class names in [components.css](mockups/assets/components.css) and functions in [parts.js](mockups/assets/parts.js) match the names here. Each Avalonia control should keep the same name too (for example, `.kvm-btn` becomes `KvmButton`).

## WidgetHost (card)

Wraps every widget instance ([03-dashboard-app.md](../03-dashboard-app.md#widget-framework-deskdashboardcore)).

| Part | Spec |
|---|---|
| Surface | `--surface`, 1 px `--border`, 20 px radius, 24 px padding, height 296 |
| Stale badge | Top right: a refresh icon plus "Updated 47 min ago", 13 px, `--text-3`. Content dims to `--text-2`, and icons go grey. |
| Error | Centred: a 36 px icon in `--danger`, a title ("Weather unavailable"), and one line saying what to do. The card keeps its slot. |
| Loading | Centred caption "Loading weather…". There's no spinner. Shown only if the first data takes longer than 1 s. |
| Transparent variant | The KVM uses an invisible host, because its two buttons are the cards. |

```mermaid
stateDiagram-v2
    [*] --> Loading
    Loading --> Ok: first data
    Loading --> Error: first fetch fails and there's no cache
    Loading --> Stale: no fetch yet, but cached data exists
    Ok --> Stale: last success older than 2 × refresh
    Stale --> Ok: fetch succeeds
    Error --> Ok: fetch succeeds
```

## Clock

| Part | Spec |
|---|---|
| Width | 400 (default), 300–340 for extra time-zone instances |
| Time | `--fs-display` 120 px, weight 250, −0.04 em, tabular. No leading zero in 12-hour mode. |
| AM/PM | 22 px, weight 500, `--text-2`, top-aligned 14 px below the top of the digits. Hidden in 24-hour mode. |
| Date | 22 px, `--text-2`, 18 px below the time. Format from settings (`dddd, MMMM d`). |
| Label | For extra instances: `--fs-micro` upper case, top left ("LONDON") |
| Not synced | Top right: ⚠ plus "NOT SYNCED" in `--warn`, until NTP reports synced |
| No Wi-Fi | Top right, first: Wi-Fi-off icon plus "NO WI-FI · TAP TO FIX" in `--danger`, once Wi-Fi has been down 45 s with no Ethernet. While it shows, a tap opens the Wi-Fi sheet (Phase 10). |
| Long-press | Opens the info sheet |

## Weather tile

| Part | Spec |
|---|---|
| Current | A 96 px icon tinted by condition, a 72 px temperature with a 28 px "°F", condition text 26 px/550, and H/L 18 px `--text-2` |
| Meta row | Feels-like, wind and rain chance, each with an 18 px icon. Humidity in `--text-3`. 17 px. The row doesn't wrap: items drop off the right end first. |
| 3-day strip | Three `--surface-2` chips (padding 10 px, 6 px gaps): day, 28 px icon, rain % (only when ≥ 30%), high in bold and low in `--text-3`. The temperatures always get their width; the rain % is dropped whole if it doesn't fit (beside the 360 px KVM slot a chip is ~180 px wide; 32 px icons and 10 px gaps clipped the low on the panel). Hidden when the tile is narrower than 600 px. |
| Tap | Opens the weather detail overlay |

## KVM button (`KvmButton`)

Two per KVM widget, splitting the card height (142 px each with a 12 px gap).

| Part | Spec |
|---|---|
| Layout | 32 px monitor icon in the accent colour · name (28 px/650, upper case) above the state line (15 px) · a right-side glyph |
| State line | Power dot (9 px) plus words: `Selected · Awake`, `Asleep`, `Display off`, `Offline`, `Switching…`, or a reason |
| Right glyph | Keyboard + mouse (selected and confirmed) · refresh (switching) · ⚠ (warning) |

| State | Fill | Border | Notes |
|---|---|---|---|
| Selected (confirmed) | Accent | Accent | Ink text (`--home-ink` / `--work-ink`) |
| Selected (inferred) | Accent at 70% opacity | Accent | State line "Selected? · Asleep or off" |
| Not selected | `--surface` | `--border` 2 px | Tap to switch |
| Switching | `--surface` | Accent, dashed | 4 px progress bar along the bottom, static |
| Not confirmed / ambiguous | `--surface` (or accent when selected) | `--warn` | ⚠ glyph, and a reason on the state line |
| Call ringing (not selected) | `--surface` | Accent, 2 px plus a 2 px inner ring | State line "Teams call ringing · tap to switch"; from a `NotifyWhenNotSelected` profile |
| Offline (not selected) | `--surface` at 55% opacity | `--border` | |

Power dot colours: Awake `--ok` · Display off `--warn` · Asleep `--info` · Offline and no agent `--text-3`.

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Switching: tap the other PC
    Switching --> Confirmed: target agent reports keyboard present
    Switching --> NotConfirmed: no confirmation within 4 s
    Confirmed --> Idle: toast hides after 2 s
    NotConfirmed --> Switching: tap to retry
    NotConfirmed --> Idle: a later report settles the selection
```

### KVM button badges

- Pills, 28 px high, between the name and the right glyph. When a badge is present on a selected button, the keyboard and mouse glyphs are hidden to make room.
- **Slack:** `#` plus the unseen count. Accent fill (ink text) for DMs and mentions; `--surface-3` with `--text-2` when only threads or keywords are unseen. On a selected (filled) button the colours flip to ink with accent text.
- **Claude Code:** a gauge icon plus the session % in `--danger`, shown only at 90% or more.
- At most two badges per button.

## Tile (launcher and panel button)

| Part | Spec |
|---|---|
| Size | Launcher 120 × 120. Panel: flexible width × full height. Overlay launcher 118 × 104. |
| Content | Icon (40–48 px, or a 48 px app icon with a 12 px radius) above a label (15–17 px/550, at most 2 lines) |
| Corner badge | 22 px circle at top right: ✓ on `--ok` (Ok) or ⚠ on `--warn` (refused). Shown for 1.5 s. |
| Toggle badge | "TOGGLE" at top left, 10 px, outlined. Marks codes that are switched off by sending them again. |
| Destructive (`Style: Danger`) | Icon in `--danger`. With `Confirm`, armed (first tap): filled `--danger`, white text "Tap again to …", disarms after 2 s. |
| Positive (`Style: Positive`) | Icon in `--ok` and a faint green border. Used for Accept call. |
| Disabled | 35% opacity. Still laid out, never hidden. |
| Pressed | Scale 0.97 plus `--surface-3`, 90 ms |

## Volume row

Mute (72 px) · − (64) · slider (fills) · + (64) · value (40 px numerals, 96 px wide).

- Track 12 px `--surface-3`. Fill in the target PC's accent colour, or `--text-3` when muted. Thumb 36 px white.
- **The hit area is the whole 56 px row height.** Dragging anywhere on the track moves the thumb to that point.
- Sends at most 10 updates per second while dragging, and the final value on release.
- Dragging the slider never turns the page (it opts out of the pages layer's swipe).
- When muted, the mute button is solid `--danger` with a volume-x icon.

## Overlay

- Scrim: `--scrim` (72% black) over the whole panel. Tapping it closes the overlay.
- Sheet: inset 12 px, `--surface`, 20 px radius, 20–24 px padding. An overlay that needs the room (the Wi-Fi sheet's keyboard) asks for 10–12 px with `IOverlaySheetPadding`, and keeps its top row 66 px clear of the close button.
- Close: a 56 px round button, top right, 10 px from the corner.
- Opens with a 160 ms opacity fade (scrim and sheet together, `DurationFade`); closes instantly.
- Closes on ✕, a scrim tap, 30 s of inactivity, or when a context panel arrives.
- Only one overlay at a time.

## Context panel (`ContextPanel`)

| Part | Spec |
|---|---|
| Position | Absolute: top and bottom 12, right 12, left 424 (Wide) · right 384 (Half) · left 12 (Full) |
| Surface | `--surface`, 4 px left border in the **target PC's accent**, shadow −24 px |
| Header (40 px) | Minimise (56 × 40, chevron) · profile name 22/650 · PC chip (16 px monitor icon plus name, in the accent) · optional tabs · optional header note (13 px `--warn`, right-aligned) or hint (13 px `--text-3`, for example "Camera, hand and blur briefly focus Teams") |
| Tabs | 40 px high, at least 56 px wide, 16 px/600. Selected: accent fill with `--bg` text. |
| Body | Tiles share the width equally, 12 px gaps. Up to 10 per page; more page sideways. |
| Edge tab (minimised) | 44 × 168, right edge, vertically centred, 4 px accent left border, chevron plus the vertical name. The page's right padding grows to 56 px. |

```mermaid
stateDiagram-v2
    [*] --> Hidden
    Hidden --> Shown: selected PC reports an active profile
    Shown --> Minimised: tap ◀
    Minimised --> Shown: tap the edge tab
    Shown --> Dismissed: swipe right
    Dismissed --> Hidden: profile deactivates
    Shown --> Hidden: profile deactivates, or the KVM switches to a PC without one
    Minimised --> Hidden: profile deactivates
    Hidden --> Shown: the KVM switches to a PC with an active profile
```

## Meter (Claude Code)

- Label (14 px `--text-2`) and value (28 px; units 15 px) on one line; a 10 px bar below; a 13 px caption (reset time, budget source) under that.
- The bar fill is `--text-2`, turning `--warn` at 75% and `--danger` at 90%. The value takes the same colour.
- **Muted** (a window that reset with no new reading since): 55% opacity, value 0%.
- Money values show "of $limit" in the small unit style, with "est." in the label when the amount is an estimate.

## Claude Code row

- A 4 px left border in the PC's accent colour. Header (24 px): monitor icon and PC name in the accent, a mode chip ("Max plan", "API key", "Gateway · spend limit"), an "N active" chip with a green dot, and the reading's age right-aligned once it's older than 5 minutes.
- Body: two meters (subscription) or one (spend), or a single line saying what to do.

## Slack item and banner

- **Item** (feed and widget): 50 px minimum height, `--surface-2`, 4 px left border in the PC's accent colour. A 32 px round kind icon (DM chat bubble, `@` mention, `#` thread, bell keyword) · sender in bold and conversation in `--text-2` · preview, or "Preview off on Work" in italic `--text-3` · PC tag and age on the right. Seen items are at 70% opacity.
- **Banner:** 64 px high, from x = 424 to the right edge (never over the clock), `--surface-3` with a strong shadow and a 4 px accent left border. It drops in from the top in 250 ms, stays 6 s, and goes back up in 200 ms. A burst replaces the content and adds "+N more"; it never stacks.

## Toast

- A pill: `--surface-3`, 1 px border, 16 px/550, a 20 px icon (tinted by meaning), shadow.
- Bottom centre, 18 px from the edge. Status toasts ("Screen off in 45 s") go top centre, so they don't cover the KVM.
- Shows for 2 s, fading in and out over 160 ms. A new toast replaces the current one; they never stack.
- Never the only signal: a toast always accompanies a state change that is visible somewhere else.

## Page dots

- Bottom centre, 4 px from the bottom edge, in the gutter.
- 6 px dots in `--text-3`. The current page is a 16 × 6 pill in `--text-2`.
- Hidden when a page has a context panel or an overlay over it.
- Tapping the dots goes to the next page, as a fallback for swiping. *(As built: the tap area is about 24 px tall around the 6 px dots, mostly in the bottom gutter; a 6 px target was impossible to hit.)*

## Info sheet rows (`.sw`)

- 56 px high (64 before Phase 10, when a fourth row arrived), 8 px apart, 16 px radius, `--surface-2`. 24 px icon plus a 18 px/550 label.
- Rows, top to bottom: **Wi-Fi** (network name or "Not connected" underneath, chevron; opens the Wi-Fi sheet), Night mode, Screen off, Restart dashboard.
- Toggle: 56 × 32 track with a 24 px knob. On: `--ok`.
- Actions with side effects (Restart dashboard) use the two-tap confirm.

## Wi-Fi sheet (Phase 10)

- **List:** Wi-Fi icon and "Connected to …" / "Not connected" (22 px/600), the last result under it (`--ok`, or `--danger` for errors), Rescan on the right. Networks in three columns of 64 px buttons: name (19 px/600), Saved / Secured / Open (13 px, `--text-3`), a lock for secured ones, signal %. The connected one has an `--ok` border.
- **Password:** a 56 px top row: back, "PASSWORD FOR" plus the network, the field (dots, or the text with the eye button; the hint or error on its right), Connect (`--info`, disabled until 8 characters). Below it the keyboard.
- **Keyboard (`TouchKeyboard`):** four rows filling the width, 6 px gaps (~49 px high keys, ~130 px wide on the panel). Keys `--surface-2`, special keys `--surface-3`, Enter (Connect) and an active shift `--info`; caps lock underlines the shift arrow. Layers: letters, `?123` (digits and common symbols), `=\<` (the rest of printable ASCII).
- **Connecting:** an indeterminate bar and "Connecting to …", up to ~25 s.
