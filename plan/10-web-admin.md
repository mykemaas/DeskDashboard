# 10: Web Admin Site

## Goal

Manage the dashboard from any computer on the LAN at **`http://<pi-ip>/`** (or `http://deskdash.local/`) without SSH. You can set the location, time zone, units, KVM machines, layout and screen power, see live status, and trigger actions.

## Technology

- **Blazor Web App (Interactive Server render mode)**, hosted in the **same Kestrel and process** as the dashboard and agent API. It's all C#, and its components can inject the same singleton services the touchscreen uses. Live status (KVM state, weather) streams to the browser over Blazor's SignalR circuit without extra code.
- Component library: **MudBlazor** for forms, tables, and dialogs with little CSS work. Plain Bootstrap is the lighter alternative.
- **Port 80**, so the URL needs no port. The systemd unit grants `AmbientCapabilities=CAP_NET_BIND_SERVICE`, so the service still runs as the unprivileged `deskdashboard` user. The agent API moves to the same port at `/api/v1/...`.
- Memory: Blazor Server adds roughly 30–60 MB. The budget in [03](03-dashboard-app.md) rises to about 250 MB, which is fine on a 2 GB+ Pi 4. **Measured (Phase 2):** ~300 MB RSS with the Status page open, of which 75 MB heap and 42 MB GPU buffers; the rest is mapped library pages. 5 % of one core with the Status page refreshing. Workstation GC (the Web SDK defaults to Server GC).
- **As built (Phase 2):** MudBlazor 9.12.0. Login and first-run setup are static SSR forms posting to `/account/*` (no circuit needed); every other page is Interactive Server and `[Authorize]`. `DeskDashboard.App` uses the Web SDK with `RequiresAspNetWebAssets` so `blazor.web.js` is published. Built so far: Status, Location & Time, System.

## Pages

| Page | Contents |
|---|---|
| **Status** (home) | Live KVM state per machine (selected, power state, last report, agent version), weather last-update time, Pi CPU temperature, throttling, uptime, Wi-Fi signal, app version. A **live screenshot** of the panel, refreshed every few seconds. |
| **Location & Time** | **Location search** by city name or ZIP using the Open-Meteo **Geocoding API** (no key), which fills in latitude, longitude, and name. Manual lat/lon entry. **Time zone** picker (system-wide, see below), with the zone guessed from the location's coordinates. Units (°F/°C, mph/km/h), 12/24-hour, date format. |
| **KVM** | Machines: ID, display name, KVM port (defaults: Home = 1, Work = 2; the panel colour follows the port). Agent **token** per PC: generate or rotate it, and **download the agent package** (`KvmAgent.exe`, `ddstatus.exe`, `README.txt` and that PC's `appsettings.json`) or the config alone. Live state per PC (power, keyboard/mouse, last report, connection, agent version). Buttons: switch to Home, switch to Work, press once. *(Built in Phase 3; the pulse length stays a settings.json value.)* |
| **PC Controls** | *(Built in Phase 4 at `/pc`: per-PC tab with state, agent version, volume and mute with test buttons, launchers read-only with icons and Test launch.)* **A tab per PC (Home, Work)** showing that PC's launchers and context-panel profiles, **read-only**. They're configured on each PC ([05](05-kvm-agent.md), [11](11-context-panels.md)). Shows which profile is active right now. Test-launch and volume test buttons. Dashboard-side panel settings: enable or disable context panels, slide-in width, auto-show vs. tab only. |
| **Context panels** | *(Built in Phase 5 at `/panels`.)* Each PC's active profile with a Test button per panel button; display settings: enable or disable context panels, width (Wide, Half, Full), slide in vs. edge tab only (`ContextPanels` in settings.json). |
| **Screen** | *(Built in Phase 6 at `/screen`.)* Live state (on, grace countdown, off, woken; why; method in use; night mode and why). Screen-power rules: grace period, how long a tap wakes it, the countdown, whether DisplayOff counts as asleep, method (`Auto`, `Dpms`, `BlackOverlay`, `None`). Night mode: sunset to sunrise, fixed times, or off. Rotation 90/270, saved as `Display:Rotation` in settings.json (so it overrides `/etc/deskdashboard/appsettings.Production.json`); applies after a restart. **Test** buttons: screen off now, screen on, keep on, night now. |
| **Layout** | *(Built in Phase 6 at `/layout`.)* Pages and widget slots: add, remove, reorder, change width, edit each widget's options (a form built from the widget's options class). A scaled HTML preview at 1480×320 with the panel's width rules, and the live screenshot after saving. Saves a separate `CustomLayout` section (configuration merges arrays by index, so saving over `Dashboard` can't remove pages); **Reset to default** removes it. |
| **Integrations** | *(Built in Phase 5B at `/integrations`: banners on/off, DMs only, duration; same Claude account, warn/danger levels; each PC's Slack and Claude status read-only.)* **Slack** (display only): banners on or off, DMs only, banner duration, widget on the Work page; each PC's Slack source and status, read-only. **Claude Code**: "Home and Work use the same Claude account" (merge limit readings), warning thresholds, each PC's mode and data sources, read-only. *(Later)* GitHub token and repos, calendar ICS URL, Home Assistant URL and token. |
| **System** | View the last 500 log lines (live tail; each message cut at 1,000 characters; a Clear button empties it), restart the dashboard app, reboot or shut down the Pi, change the admin password, export or import settings as JSON (a backup) |

## Settings storage and live reload

- All settings that can be edited on the web are kept in **`/var/lib/deskdashboard/settings.json`** (mode `600`, owned by the service user; secrets such as tokens are included).
- The config layers become:
  1. `/opt/deskdashboard/appsettings.json`: shipped defaults
  2. `/etc/deskdashboard/appsettings.Production.json`: **bootstrap only** (DRM card, port, logging). Edited by hand, rarely.
  3. **`/var/lib/deskdashboard/settings.json`: web admin settings. Highest file layer.**
  4. Environment variables and command line
- A `SettingsStore` service validates changes (DataAnnotations or FluentValidation), writes atomically (temp file and rename), and keeps the previous copy as `settings.json.bak`.
- Components use `IOptionsMonitor<T>`, so the touchscreen **updates instantly** when you click **Save**. No restart is needed.

```mermaid
sequenceDiagram
    actor You as You (browser)
    participant Page as Admin page
    participant Store as SettingsStore
    participant File as settings.json
    participant Monitor as IOptionsMonitor
    participant Panel as Touchscreen widgets

    You->>Page: Change location, click Save
    Page->>Store: Save(settings)
    Store->>Store: Validate
    alt invalid
        Store-->>Page: Show field errors (nothing written)
    else valid
        Store->>File: Copy to .bak, write temp file, rename
        File-->>Monitor: File change detected
        Monitor-->>Panel: New options, so widgets refresh
        Store-->>Page: "Saved ✓"
    end
```
- Hand-editing over SSH still works. `settings.json` is plain JSON.

## System-level settings (time zone, reboot)

The app runs unprivileged, so system changes go through narrowly scoped permissions:

- **Time zone:** call `org.freedesktop.timedate1.SetTimezone` over D-Bus (using the `Tmds.DBus` library), or run `timedatectl set-timezone`. A **polkit rule** allows only the `deskdashboard` user to do this, in `/etc/polkit-1/rules.d/50-deskdashboard.rules`:

  ```js
  polkit.addRule(function(action, subject) {
      if (subject.user != "deskdashboard") return polkit.Result.NOT_HANDLED;
      if (action.id == "org.freedesktop.timedate1.set-timezone" ||
          action.id == "org.freedesktop.login1.reboot" ||
          action.id == "org.freedesktop.login1.power-off" ||
          action.id == "org.freedesktop.NetworkManager.network-control" ||       // Phase 10: the panel's Wi-Fi sheet
          action.id == "org.freedesktop.NetworkManager.wifi.scan" ||
          action.id == "org.freedesktop.NetworkManager.enable-disable-wifi" ||
          action.id == "org.freedesktop.NetworkManager.settings.modify.system") {
          return polkit.Result.YES;
      }
  });
  ```

- **Reboot and shutdown** go through `org.freedesktop.login1` (systemd-logind), which is covered by the same rule.
- **Restart the app:** the app simply exits with a "restart requested" code, and systemd's `Restart=always` brings it back.
- **Wi-Fi changes are deliberately out of scope for the admin site.** One wrong click would cut off the web UI you need to fix it. Wi-Fi is changed **on the panel** instead (Phase 10: the info sheet's Wi-Fi row, or a tap on the clock while it shows NO WI-FI), which works with no network at all ([phase-10](phases/phase-10-wifi-recovery.md)).

## Security

- LAN-only HTTP is acceptable for a home network. Optional later: HTTPS with a self-signed certificate.
- **Admin password:** on first boot the site shows a "set admin password" page, reachable only until a password is set. The password is stored as a PBKDF2 hash (ASP.NET Core `PasswordHasher`) in `settings.json`. Login uses **cookie auth** with a long sliding expiry (30 days), so you aren't asked to log in again constantly. Data-protection keys live in `<DataDir>/keys`, so sessions survive restarts. Minimum password length 8.
- The **agent API** still uses bearer tokens. It doesn't use cookies.
- Anti-forgery is on (Blazor default). Login attempts are rate-limited (ASP.NET Core rate-limiting middleware, 5 per minute).
- Optional `ufw` rule: allow port 80 only from your LAN subnet.

## Touchscreen settings (small subset)

The touchscreen isn't the main place for configuration; there's no keyboard. A long-press on the clock opens a small **on-panel info sheet**. It shows the admin URL as text **and a QR code**, so you can scan it with your phone. It also offers a few toggles: night mode now, and screen off now. Its **Wi-Fi** row opens the Wi-Fi sheet, with an on-screen keyboard for the password: the one setting that has to work without the network (Phase 10).

## Endpoints summary (port 80)

| Path | Who | Auth |
|---|---|---|
| `/`, `/kvm`, `/screen`, … | Browser (admin site) | Cookie (admin password) |
| `/api/v1/kvm/report`, `/api/v1/kvm/toggle`, `/api/v1/kvm/select/{id}` | KVM agents | Bearer token |
| `/hubs/agent` (SignalR) | KVM agents: reports, volume, launchers | Bearer token |
| `/api/v1/agent/package/info`, `/api/v1/agent/package` | KVM agents: self-update (the package's version, exe SHA-256 and build time; this PC's zip, the machine taken from the token) (Phase 8) | Bearer token |
| `PUT /api/v1/agent/name` | KVM agents: rename this PC on the panel from the agent's Settings, saved into `Kvm:Machines` like the KVM page does (Phase 8) | Bearer token |
| `/api/v1/health` | Monitoring | None |
| `/api/v1/kvm/state`, `/api/v1/screenshot` | Admin site, tools | Cookie or bearer |
