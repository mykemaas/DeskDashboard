# 04: Widgets

Every widget follows the same pattern. An **options class** is bound from config. A **data service** is added if the widget needs external data. Then come a **view model** derived from `WidgetViewModel` and an **AXAML view**, plus unit tests for the logic (view models and services) without UI.

---

## Clock (`clock`): Phase 1

**Display:** large time; AM/PM or 24 h; optional seconds; day and date line underneath.

**Options**

```json
{ "Format24h": false, "ShowSeconds": false, "ShowDate": true,
  "DateFormat": "dddd, MMM d", "TimeZone": null, "Label": null }
```

- `TimeZone` is an IANA ID, such as `"Europe/London"`. `null` means local time. This allows extra "world clock" instances.
- `Label` shows a small caption, for example "London", when set.

**Behaviour**

- A timer aligns to the next second or minute boundary, so the display doesn't drift.
- **Not-synced indicator:** reads NTP sync status through `timedatectl show -p NTPSynchronized --value`, or through D-Bus `org.freedesktop.timedate1`. Until it reports `yes`, the clock shows a small ⚠ icon. This is behind an `ITimeSyncStatus` interface, which always returns synced on Windows.
- **Tap:** *(optional)* toggles seconds on and off.

---

## Weather (`weather`): Phase 2

**Data source:** Open-Meteo forecast API, no key needed.

```
GET https://api.open-meteo.com/v1/forecast
  ?latitude={lat}&longitude={lon}
  &current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,wind_direction_10m,is_day
  &hourly=temperature_2m,precipitation_probability,weather_code
  &daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset
  &temperature_unit=fahrenheit&wind_speed_unit=mph&timezone=auto&forecast_days=7
```

**Service config** (shared by all weather widgets)

```json
"Weather": {
  "RefreshMinutes": 15,
  "Units": "imperial",
  "Locations": { "desk": { "Name": "Home", "Latitude": 0.0, "Longitude": 0.0 } }
}
```

The location is set in the web admin site, using city search through the Open-Meteo Geocoding API or direct lat/lon entry ([10](10-web-admin.md)).

**`WeatherService`**

- A hosted service that polls every `RefreshMinutes`, with jittered retry and backoff on failure.
- Caches the last good response to `/var/lib/deskdashboard/weather-cache.json`, so the screen isn't empty after a reboot while offline.
- Maps WMO `weather_code` to an internal `WeatherCondition` enum, then to an icon and a text label. Day and night icons come from `is_day`.
- Exposes `IWeatherService.Get(locationId)` (a `WeatherState`: snapshot, last success, last error) and an `Updated` event per location.
- Also exposes `sunrise`/`sunset` for **Night mode** and any other consumers.

**As built (Phase 2):** `DeskDashboard.Core/Weather/`: `OpenMeteoClient` (20 s timeout), `WeatherService` (retry backoff 30 s doubling to a 15 min cap, ±20 % jitter; refetches only when its own settings change, compared by signature), `GeocodingClient`, and `WmoCodes` (the WMO code → icon and label table). The cache is the raw Open-Meteo JSON with its coordinates and units, re-parsed at startup and ignored if the location or units differ. On the Pi it's shown from the first frame; Open-Meteo answers in 140–160 ms. States in `WidgetHost`: loading, error (with retry) and the stale badge. The widget's only option is the location id.

**Compact view (dashboard tile):** icon, current temperature, condition text, high and low, feels-like, wind, precipitation chance, and a 3-day mini forecast.

**Detail view (tap):** full-screen overlay with an hourly temperature line and precipitation bars for the next 24 h, a 7-day list, and sunrise and sunset times. This is the first real test of the touch and overlay framework.

**Staleness:** if the last success is older than 2× the refresh interval, the tile shows "Updated 47 min ago" in a muted style. Checked on the panel with a 35 min offline boot (`deploy/pi/offline-boot-test.sh`).

**Later:** NWS weather alerts (US) as a banner, and an air-quality index from the Open-Meteo Air Quality API.

---

## KVM (`kvm`): Phase 3

**Display:** two large touch buttons, **Home** and **Work**. The selected PC is filled with its accent colour. The other is outlined and shows its power state.

```
 ┌──────────────────────┐
 │ ▶ HOME               │   ← selected: filled, accent colour
 └──────────────────────┘
 ┌──────────────────────┐
 │   WORK   · asleep    │   ← tap to switch; state: awake / display off / asleep / offline
 └──────────────────────┘
```

**`KvmStateService`** (in the app, fed by `POST /api/v1/kvm/report`)

- Keeps the latest `KvmReport` per `MachineId`, with the time it was received.
- Persists the last known state to disk so a restart doesn't show "unknown".
- **Selection logic.** Candidates are machines that are **online** (a report within `StaleAfterSeconds`, default 45 s) and report keyboard or mouse present.

  ```mermaid
  flowchart TD
      C["Candidates:<br/>online and reporting<br/>keyboard or mouse present"] --> N{"How many?"}
      N -->|"exactly 1"| Sel(["That machine is selected"])
      N -->|"2 or more"| Amb(["Most recent Change report wins<br/>state flagged 'ambiguous'"])
      N -->|"0"| Inf{"One machine online reporting absent,<br/>the other offline?"}
      Inf -->|"yes"| Asl(["The offline machine is selected<br/>shown as 'Work (asleep?)'"])
      Inf -->|"no"| Unk(["Unknown"])
  ```

  "2 or more" happens, for example, if someone plugs a second keyboard straight into a PC.
- **Power state per machine** (`MachinePowerState`). A machine is `Offline` after 45 s without a report (`StaleAfterSeconds`), from any other state:

  ```mermaid
  stateDiagram-v2
      [*] --> Offline
      Offline --> Awake: Startup report
      Awake --> DisplayOff: DisplayOff report
      DisplayOff --> Awake: DisplayOn report
      Awake --> Asleep: Suspend report
      DisplayOff --> Asleep: Suspend report
      Asleep --> Awake: Resume report
      Awake --> Offline: Shutdown report or no report for 45 s
      DisplayOff --> Offline: no report for 45 s
      Asleep --> Offline: no report for 45 s
  ```
- Machines are declared in config (edited in the admin site), so the order and names are stable and the inference rule knows the full set:

  ```json
  "Kvm": {
    "StaleAfterSeconds": 45,
    "Machines": [
      { "Id": "home", "DisplayName": "Home", "Accent": "#4FC3F7", "Port": 1 },
      { "Id": "work", "DisplayName": "Work", "Accent": "#FFB74D", "Port": 2 }
    ],
    "Switch": { "GpioPin": 17, "PulseMilliseconds": 200, "LockoutMilliseconds": 3000, "ConfirmSeconds": 8, "MaxPulses": 2 }
  }
  ```

**As built (Phase 3):** `KvmStateService` (Core) derives power from each PC's newest report rather than a stored state machine. Refinements of the diagrams above: **Suspend and Shutdown are offline at once**, and a PC whose last report was **Suspend stays Asleep** while silent (an S3-asleep PC never reports); an **Unknown** selection still carries the last known PC; `kvm-state.json` is written only when selection, power or presence change, not on heartbeats. Hub connections count as online, and a disconnect is offline at once. Each PC has its own token (`Token` in each machine). The admin page edits names and ports; colours follow the port (1 blue, 2 orange) because the accents are theme tokens with night variants.

**Touch**

- **Tap the unselected PC:** switch the KVM to it through `KvmSwitchService.SelectAsync` (closed loop; see [09](09-kvm-control-hardware.md)). The button shows "Switching…", then confirms. Tapping the PC that is already selected does nothing.
- **Long-press:** detail overlay with each machine's last report time, power state, agent version, and keyboard and mouse flags. This is useful for diagnosing the agent. It also has a manual **"Pulse button once"** to resync if the state is wrong.

The PC-side agent is specified in [05-kvm-agent.md](05-kvm-agent.md).

---

## PC Controls (`pc-controls`): Phase 4

Controls for the **currently selected PC**: when you switch the KVM, the widget switches with it. It uses the agent command channel ([05](05-kvm-agent.md#command-channel-pi--pc)).

```
┌──────────────────────────────────────────────────────────────┐
│ WORK                                                🔊  42%  │
│ [🔇]  ━━━━━━━━━━━━━●────────────────────  [ − ] [ + ]          │
│ ┌──────┐ ┌──────┐ ┌──────┐ ┌──────┐ ┌──────┐ ┌──────┐         │
│ │ Zoom │ │VSCode│ │Teams │ │Stand-│ │Outlk │ │  ⋯   │         │
│ │ icon │ │ icon │ │ icon │ │  up  │ │ icon │ │ more │         │
│ └──────┘ └──────┘ └──────┘ └──────┘ └──────┘ └──────┘         │
└──────────────────────────────────────────────────────────────┘
```

- **Volume:** a big slider, plus −/+ buttons (5% steps). It follows changes made on the PC in real time.
- **Mute:** a toggle. Its icon reflects the PC's actual state.
- **Launchers:** a grid of icon buttons from **that PC's own list**, configured on that PC (Home and Work show different buttons). The first N appear; "⋯" opens an overlay with the rest. A tap sends `Launch(id)`, the button shows a brief "launched ✓", or an error if the PC is offline.
- **Long-press the PC name:** target the *other* PC without switching the KVM. For example, mute Home while working on Work.
- **When the selected PC is asleep or offline:** controls are greyed out with "Work is asleep".
- **Layout:** the panel is only 320 px tall, so this widget fits best as a **second page** (swipe left), or as a ~600 px-wide tile on the home page with 4–5 launchers. This is configurable.

**Options:** `{ "Target": "selected" | "home" | "work", "MaxLaunchers": 8, "ShowVolume": true }`

**As built (Phase 4):** page 2 (`controls`) holds a 300 px KVM and `pc-controls`. The view fits as many 120 px tiles as the width allows, with More only when something doesn't fit or is "More only"; the More overlay lists every launcher in two rows. Volume changes are optimistic (the PC's echoes are ignored for 0.8 s after a local change), the slider sends at most 10 updates a second plus the final value, and it opts out of page swiping. An unknown volume shows "–". The long-press override ends on a KVM switch or after 30 s without a command. Commands go through `IPcControl` to the PC's agent as SignalR client results; an asleep or offline PC answers at once with Offline.

---

## Context panels (slide-in): Phase 5

These aren't a fixed widget. They're app-specific button panels that **slide in** when the selected PC is in a matching app, for example Zoom (mute, video, chat…) or StarCraft II (macro keys). They're configured on each PC. Full spec: [11-context-panels.md](11-context-panels.md).

---

## Slack (`slack`) and Claude Code (`claude-usage`): Phase 5B

Both live on a third page, the **Work page**: Claude Code (620 px) beside the Slack feed (fills the rest).

- **Slack:** recent DMs and mentions from both PCs, each tagged with its PC. Unseen counts appear as badges on the KVM buttons, and a banner slides down when one arrives. Spec: [12-slack.md](12-slack.md).
- **Claude Code:** one row per PC. Subscription PCs show session (5 h) and weekly meters with reset times; API, gateway and cloud PCs show spent of limit or budget. Spec: [13-claude-code-usage.md](13-claude-code-usage.md).

---

## Screen power (not a widget, but driven by KVM state)

**`ScreenPowerService`**

"All PCs idle" means every configured machine is `Asleep`, `DisplayOff`, or `Offline`.

```mermaid
stateDiagram-v2
    [*] --> On
    On --> Grace: all PCs idle
    Grace --> On: any PC awake
    Grace --> Off: 60 s pass (OffGraceSeconds)
    Off --> On: any PC awake, or a context panel arrives
    Off --> TouchWake: screen tapped (tap swallowed)
    TouchWake --> Off: 30 s pass with all PCs still idle
    TouchWake --> On: any PC awake
```

- **Turns off** when **every** configured machine is `Asleep`, `DisplayOff`, or `Offline` for `OffGraceSeconds` (default 60).
- **Turns on** immediately when any machine becomes `Awake`, or when the screen is touched.
- **A touch while off** wakes the screen for `TouchWakeSeconds` (default 30), then it turns off again if all PCs are still asleep. The waking tap is swallowed.
- **Manual override** from the admin site or the long-press sheet: force on, or force off until the next PC wakes.
- **Hardware abstraction:**

  ```csharp
  interface IScreenPower { Task SetOnAsync(bool on); Task SetBrightnessAsync(double level); }
  ```

  Implementations:
  - **`DrmDpmsScreenPower`** (option A: DRM connector DPMS off; no hardware). **Chosen in Phase 0.6.** Avalonia has no DPMS API, so it calls libdrm on Avalonia's own DRM fd ([Dpms.cs](../src/DeskDashboard.App/Screen/Dpms.cs)). The tap that wakes the screen must be swallowed. **A frame drawn while dark hangs Avalonia's render thread** (it waits forever for a page flip the switched-off output rejected), so after every wake the app checks rendering and, if stuck, kicks a flip on the same fd (Phase 6).
  - ~~**`GpioRelayScreenPower`** (option B: relay on the display 5 V, GPIO22)~~ Not needed, and it wouldn't work: the board is back-powered through the touch USB.
  - The method was chosen in Phase 0 ([09](09-kvm-control-hardware.md#screen-backlight-screen-power)): DPMS. Touch keeps working while dark, so tap-to-wake works. The PWM mod is shelved, so there is no hardware dimming.
  - `BlackOverlay` (fallback; also what a desktop window uses, so screen-off is visible when developing on Windows)
- **Brightness:** set once with the display's ON/OFF long press. **Night mode** is a darker software palette (scheduled or sunrise/sunset).
- Settings: `Screen:OffGraceSeconds`, `Screen:TouchWakeSeconds`, `Screen:TreatDisplayOffAsAsleep`, `Screen:Method`.

---

## Future widget backlog

Rough priority order. Each is a self-contained phase item.

| Widget | Data source | Interaction ideas | Notes |
|---|---|---|---|
| **GitHub activity** | GitHub REST/GraphQL API with a fine-grained PAT, entered on the admin site's Integrations page | Tap for a list of open PRs and review requests; swipe between repos | Show: PRs awaiting your review, your open PRs with CI status, the latest Actions runs, and a contribution heat strip. Poll every 2–5 min with ETag/`If-None-Match` to save rate limit. |
| **Calendar / next meeting** | ICS URL (Google or Outlook publish link) or Microsoft Graph | Tap for today's agenda | Countdown to the next meeting, with a colour change in the last 5 min |
| **System stats** | Local `/proc`, plus each PC's agent (extend the agent to send CPU, RAM, and temps) | Tap to cycle machines | Reuses the agent channel, which is a strong reason to keep the agent extensible |
| **Pi health** | `/sys/class/thermal`, `vcgencmd get_throttled` | — | Small status badge, and a warning if throttling |
| **Home Assistant** | HA REST/WebSocket API, long-lived token | Tap to toggle lights and scenes | Good showcase for touch |
| **Now playing** | Agent (Windows GSMTC API) | Play, pause, and skip on the **selected** PC | Extends the PC Controls widget and the command channel |
| **Mic mute** | Agent (Core Audio capture endpoint) | Big mute button, red when muted | Great for Zoom calls; small addition to PC Controls |
| **PC quick actions** | Agent command channel | Lock the PC, sleep | Fits the "actions" pattern |
| **Timer / Pomodoro** | Local | Tap to start, long-press to reset | Pure touch widget; cheap to build |
| **Network / internet status** | Ping or HTTP probe | — | Latency sparkline |
| **Stocks / crypto ticker** | Various | — | Horizontal marquee suits a 1480×320 strip |
| **Notes / message of the day** | `POST /api/v1/notes` from any device | Tap to dismiss | |

**Guidance for adding a widget** (this becomes `docs/adding-a-widget.md`):

1. Add `Options`, `Service` (if needed), `ViewModel`, and `View` under `DeskDashboard.Widgets/<Name>/`.
2. Register them with `services.AddWidget<TViewModel, TOptions>(typeId, displayName, minWidth, preferredWidth, chrome)` in `AddBuiltInWidgets()` ([WidgetsServiceCollectionExtensions.cs](../src/DeskDashboard.Widgets/WidgetsServiceCollectionExtensions.cs)).
3. Add a config example and unit tests.
4. Add the widget to a page in `appsettings.json`.
