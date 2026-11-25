# Phase 2: Weather, touch framework, admin site basics

## Goal

The panel shows live weather. Tapping it opens a detail overlay, the first real use of the touch and overlay framework. A browser on the LAN can change the location, units and time zone, with no SSH.

**Exit criteria (from the [roadmap](../07-roadmap.md#phase-2-weather-touch-framework-and-admin-site-basics)):** you change the location in a browser on your PC, and the panel's weather updates within seconds, with no SSH.

## Prerequisites

- Phase 1 done: the app boots to the dashboard on the Pi and `deploy.ps1` updates it ([phase 1](phase-1-skeleton-clock.md)).
- Specs: [04 § Weather](../04-widgets.md#weather-weather-phase-2), [10 Web admin](../10-web-admin.md), [design/02 § WidgetHost, Weather tile, Overlay, Info sheet](../design/02-components.md), the mockups in [design/mockups](../design/mockups/).

## Task order

```mermaid
flowchart LR
    W1["2.1 WeatherService"] --> W2["2.2 WidgetHost states"]
    W2 --> W3["2.3 Weather tile"]
    W3 --> T1["2.4 Overlay host"]
    T1 --> W4["2.5 Weather detail"]
    T1 --> I1["2.6 Clock info sheet"]
    A1["2.7 Admin site skeleton + login"] --> A2["2.8 Location & Time"]
    A2 --> A3["2.9 Status + System"]
    W4 --> P["2.10 On the panel"]
    I1 --> P
    A3 --> P
```

2.1–2.6 are the panel side; 2.7–2.9 are the browser side. They meet in 2.8, where saving the location must update the weather tile live.

## Tasks

### 2.1 WeatherService (`DeskDashboard.Core/Weather`) ✅

- [x] `WeatherOptions` (`Weather` section): `RefreshMinutes` (15), `Units` (`imperial`/`metric`), `Locations` keyed by id (`Name`, `Latitude`, `Longitude`).
- [x] `OpenMeteoClient`: builds the forecast URL from [04](../04-widgets.md#weather-weather-phase-2), parses the response with `JsonDocument` (times need the location's UTC offset) into `WeatherSnapshot` (current, 24 h hourly, 7-day daily, sunrise/sunset, fetched-at).
- [x] `WeatherCondition` enum and a WMO `weather_code` → condition → label + icon (day/night) mapping, covering every WMO code Open-Meteo returns.
- [x] `WeatherService` (hosted): polls each location every `RefreshMinutes`; on failure retries with jittered exponential backoff (30 s → 15 min cap); raises `Updated` per location; refetches at once when the options change (`IOptionsMonitor`).
- [x] Disk cache `weather-cache.json` in the data dir: the raw Open-Meteo JSON per location (with its coordinates and units), written atomically after each success and re-parsed at startup, so the tile isn't empty offline. A cache for a different location or unit system is ignored.
- [x] Tests with recorded JSON fixtures (a real Open-Meteo response, an error body, a truncated body), a fake `HttpMessageHandler` and `FakeTimeProvider`: parsing, mapping, backoff timing, cache round trip, options change.
- [x] Registered in the App: `Weather` options with validation, a typed `HttpClient` (20 s timeout, `DeskDashboard/<version>` user agent), the hosted service. The shipped location is 0,0, which counts as "not set up": the service reports "Set the location in the admin site" and makes no requests.

### 2.2 WidgetHost states ✅

- [x] **Stale badge** (top right): refresh icon + "Updated 47 min ago", 13 px `--text-3`; content dims. Driven by `Status = Stale` and `LastUpdated`.
- [x] **Loading** caption ("Loading weather…"), only if the first data takes longer than 1 s.
- [x] **Error** title + one line (already partly there: give it a title).
- [x] Tests: the weather view model's Loading / Ok / Stale / Error states and the badge text (`WidgetHost.FormatAge`). The template itself was checked by eye on the desktop build.

### 2.3 Weather tile (`weather` widget) ✅

- [x] View model fed by `WeatherService` for its `Location` option; `Status` follows the data (Loading → Ok, Stale after 2 × refresh, Error with no cache).
- [x] View per [design/02 § Weather tile](../design/02-components.md#weather-tile): 96 px icon, 72 px temperature, condition, H/L, meta row (feels-like, wind, rain, humidity) that drops items from the right, 3-day strip hidden under 600 px.
- [x] Weather icons as `LineIcon` geometries in `Icons.axaml` (sun, moon, partly cloudy day/night, cloud, fog, drizzle, rain, snow, sleet, thunder, wind, plus thermo, droplet, sunrise/sunset, refresh, close). Views pick icons and tints by resource key through `ResourceKeyConverter`; the meta row uses a new `OverflowRow` panel.
- [x] Replace the `weather-home` placeholder in the default layout.

### 2.4 Overlay host (touch framework) ✅

- [x] `IOverlayService` with `Show(WidgetViewModel)` / `Close()`; one overlay at a time; closed overlays' view models are disposed.
- [x] `OverlayHost` in `MainView`: scrim (72 % black, tap closes), sheet inset 12 px, 56 px close button, closes after 30 s without input.
- [x] Tap and long-press already reach widgets (`WidgetHost`); a tap on a widget with `HasDetailView` raises the bubbling `WidgetHost.DetailRequested` event, and `MainView` opens the detail.
- [ ] Swallow the tap that wakes the screen. **Moved to Phase 6**, with screen power; the place for it is a tunnel handler on `MainView`.

### 2.5 Weather detail overlay ✅

- [x] 24 h hourly temperature line + precipitation bars, 7-day list with each day's range on the week's scale, sunrise and sunset ([04](../04-widgets.md#weather-weather-phase-2), mockup).
- [x] Drawn with Avalonia primitives (no chart library): `HourlyChart` and `RangeBar` controls.

### 2.6 Clock long-press info sheet ✅

- [x] Admin URL as text and a **QR code** (QRCoder 1.6.0 for the encoding; a `QrCode` control draws the modules, black on white with the quiet zone). The QR encodes `http://<ip>/`, since phones resolve `.local` unreliably.
- [x] Rows per [design/02 § Info sheet rows](../design/02-components.md#info-sheet-rows-sw): host name, IP, version, uptime, CPU temperature and throttling, Wi-Fi signal, time sync (from a shared `ISystemStatus`, also for the admin Status page), and "Restart dashboard" (two-tap confirm within 3 s; `IAppControl` stops the host and systemd restarts it). Night mode and screen off are shown disabled until Phase 6.

### 2.7 Admin site skeleton and login (`DeskDashboard.Admin`) ✅

- [x] Razor class library, Blazor Web App, Interactive Server, hosted by the App's Kestrel on port 80. MudBlazor 9.12.0 (9.13/9.14 were under two weeks old). The App moved to `Microsoft.NET.Sdk.Web` with `RequiresAspNetWebAssets` so `blazor.web.js` and the library's static assets are published.
- [x] First-run "set admin password" page (only until a password exists; 8+ characters); PBKDF2 hash (`PasswordHasher`) in `settings.json` (`Admin:PasswordHash`); cookie login (30-day sliding, `SameSite=Strict`); login rate limit 5/min per address; anti-forgery on every form; local-only `returnUrl`. Login and setup are static SSR forms posting to `/account/*` endpoints (a cookie can't be set from a live circuit). Data-protection keys live in `<DataDir>/keys`.
- [x] Layout: nav for Status, Location & Time, System (placeholders until 2.8/2.9), sign out.
- [x] Measure the memory cost on the Pi (budget 250 MB total): ~300 MB RSS, ~120 MB of it heap and GPU buffers. See Results.

### 2.8 Location & Time page ✅

- [x] City/ZIP search via the Open-Meteo **Geocoding API** (`GeocodingClient`); pick a result to fill name, lat, lon; manual lat/lon.
- [x] Units (°F/°C, mph/km/h), 12/24-hour, date format (6 presets with a live preview). 12/24-hour and the date format moved to a global `Clock` section; a clock instance can still override them.
- [x] **System time zone**: picker with search, suggesting the zone from the geocoding result; applied with `timedatectl set-timezone` (no D-Bus library needed), allowed by the existing polkit rule (checked on the Pi). .NET's cached local zone is cleared and clocks redraw at once. On Windows: read-only, with a message.
- [x] Save through `SettingsStore` → `IOptionsMonitor` → the weather tile and clock update with no restart. The page shows the live weather line for the saved location.

### 2.9 Status and System pages ✅

- [x] **Status:** app version and uptime, `firstFrameMs`, display mode, weather last update and last error per location, Pi address, CPU temperature and `get_throttled` (decoded), Wi-Fi signal, time sync, system uptime, and a live panel screenshot (`/api/v1/screenshot`, `RenderTargetBitmap` of the root view, admin-only), all refreshed every 5 s.
- [x] **System:** live log tail (last 500 lines from an in-memory `LogBuffer`, since the service user can't read its unit's journal), restart app, reboot / power off (`systemctl`, allowed by the polkit rule), export (`/api/v1/settings/export`) / import `settings.json` (import keeps the current admin password if the file has none; previous file kept as `.bak`), change the admin password. Every action asks for confirmation.

### 2.10 On the panel, and carried over from Phase 1

- [x] Deploy; weather tile shows real data; tap opens the detail; overlay closes on ✕, scrim and 30 s.
- [x] Long-press the clock: the QR code scans on a phone and opens the admin site.
- [x] **Exit test:** change the location in the browser; the tile updates within seconds. **Passed 2026-11-24.** Time format and time zone changes also showed on the panel at once.
- [x] Offline boot: weather comes from the cache with the stale badge; the clock shows NOT SYNCED until the network returns. *(Carried from Phase 1.)* Run `sudo bash offline-boot-test.sh [minutes]` ([deploy/pi/offline-boot-test.sh](../../deploy/pi/offline-boot-test.sh)): it reboots with Wi-Fi held down for 35 min (the tile goes stale after 30), then reconnects by itself. **Passed 2026-11-25.**
- [x] The design checklist in [design/README.md § Validate on the panel](../design/README.md#validate-on-the-panel). *(Carried from Phase 1.)* The two night-palette items move to Phase 6, where night mode is switched on. **Done 2026-11-25:** readable at about 45 cm, edge targets easy, text crisp, icon tints distinguishable. The overlay had no fade at all; added the specified 160 ms fade-in.
- [x] Memory and idle CPU with the admin site loaded (see Results; Workstation GC).

## Results

*(Fill in as you go.)*

| Item | Value |
|---|---|
| Open-Meteo response time (Pi, Wi-Fi) | 140–160 ms (`curl`, 5 runs) |
| Weather tile first data after boot (cache / network) | Cache: loaded before the first frame (cold boot: cache at 20.3 s, first frame at 25.1 s of uptime), so the tile is never empty |
| Overlay open latency (tap → drawn) | No visible delay; 160 ms fade-in |
| RSS with the admin site, idle / with a browser connected | ~300 MB RSS with the Status page open, of which 75 MB heap (anonymous), 42 MB GPU buffers (shmem), 182 MB mapped libraries (clean, reclaimable). Heap flat over 3 min of 5 s screenshots: no leak. Server GC (the Web SDK default) was ~20 MB more |
| Idle CPU with the admin site | 5.2% of one core (1.3% of the Pi) with the Status page refreshing every 5 s, after the tiered JIT settles (~12% in the first 2 min) |
| Location change in browser → tile updated | Within seconds (confirmed on the panel, 2026-11-24) |
| Offline boot: cache shown, stale badge, NOT SYNCED | Passed (35 min offline, 2026-11-25): cache from the first frame, NOT SYNCED, stale badge after 30 min, both cleared when Wi-Fi returned |

## Decisions made

| Decision | Value | Reason |
|---|---|---|
| GC mode | Workstation, concurrent (`ServerGarbageCollection=false`) | The Web SDK turns on Server GC (a heap per core); one browser user doesn't need it, and it cost ~20 MB |
| Memory budget | Judge the heap and GPU buffers (~120 MB), not raw RSS | Raw RSS (~300 MB) is mostly mapped, clean library pages the kernel can drop; 1.5 GB stays available on the 2 GB Pi |

## Notes and surprises

- **The overlay didn't animate** (2.10): `OverlayHost` just toggled `IsVisible`. It now fades in over `DurationFade` (160 ms, opacity only); closing stays instant.
- **The Web SDK switched on Server GC** (2.10): moving the App to `Microsoft.NET.Sdk.Web` in 2.7 silently set `System.GC.Server: true` in the runtimeconfig. Set back to Workstation GC in the csproj.
- **CPU right after a restart is misleading** (2.10): for the first couple of minutes the `.NET Tiered Compilation` thread recompiles hot code (~12% of a core); it settles to ~5% with the admin Status page open. Measure after 5+ minutes.
- **`blazor.web.js` 404** (2.7): in .NET 10 it's a static web asset from `Microsoft.AspNetCore.App.Internal.Assets`, which the Web SDK only adds to projects that contain Razor components themselves. The components live in `DeskDashboard.Admin`, so the App sets `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>`.
- **Every settings save refetched the weather** (2.7): `IOptionsMonitor<WeatherOptions>` fires for any change to `settings.json` (saving the admin password, say). The service now compares a signature of its own settings first.

- **Long-press never fired with a mouse** (2.6): Avalonia's `Holding` gesture checks `IsHoldWithMouseEnabled` on the element under the pointer (the clock's `TextBlock`), not on the `WidgetHost` that set it. `WidgetHost` now detects long-press itself: a 600 ms timer from the press, cancelled on release or a move over 10 px, and the tap that follows a long-press is swallowed. Same behaviour for touch and mouse.

## Exit criteria

- [x] You change the location in a browser on your PC, and the panel's weather updates within seconds, with no SSH. **Passed 2026-11-24.**

## Docs to update when done

| Doc | What changes |
|---|---|
| [04-widgets.md](../04-widgets.md) | Weather as built: options, states, the WMO mapping table location |
| [10-web-admin.md](../10-web-admin.md) | Pages as built, auth details, measured memory |
| [design/02-components.md](../design/02-components.md) | Any spec changes found on the panel |
| [03-dashboard-app.md](../03-dashboard-app.md) | Overlay host API, measured performance with the admin site |
| [07-roadmap.md](../07-roadmap.md) | Tick the Phase 2 items |
