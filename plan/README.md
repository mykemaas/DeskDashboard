# DeskDashboard: Master Plan

A touch-enabled desk dashboard running on a **Raspberry Pi 4** and a **Waveshare 11.9" HDMI LCD**. The panel is natively 320×1480 portrait and will be used in landscape, at **1480×320**. Everything is written in **C# / .NET**.

## Goals

| # | Goal | Phase |
|---|------|-------|
| 1 | Pi boots straight into a full-screen dashboard with no desktop, login, or cursor | 1 |
| 2 | **Clock** widget | 1 |
| 3 | **Weather** widget (current conditions plus a short forecast) | 2 |
| 4 | **KVM** widget showing which PC (**Home** or **Work**) is selected on the VPFET VP-SW223 KVM switch | 3 |
| 5 | Small **KVM agent** on each Windows 11 PC that reports whether the KVM's keyboard and mouse are attached, and whether the PC is awake | 3 |
| 6 | **Control the KVM** from the touchscreen (tap to switch) and from a PC hotkey, using GPIO and an optocoupler on the switch's control port | 3 |
| 7 | **PC Controls:** volume and mute, plus **program launchers configured separately for each PC**, acting on the selected PC | 4 |
| 8 | **Context panels** that slide in for the app in use on the selected PC (Zoom controls, StarCraft macros, …), configured on each PC | 5 |
| 9 | **Screen turns off when both PCs are asleep** (DPMS or a display power relay; no soldering); wakes with the PCs or a tap; night palette | 6 |
| 10 | **Web admin site** on the LAN for location, time zone, units, KVM setup, launchers, layout, status | 2–5 |
| 11 | Widget framework where new widgets are easy to add and can respond to touch | 1–2 |
| 12 | Reproducible Raspberry Pi setup instructions and scripts, including the Mean Well/buck-converter power setup | 0–1 |
| 13 | **Slack:** DM and mention notifications from both PCs (badges, banner, feed) and a huddle context panel | 5B |
| 14 | **Claude Code usage** for each PC: session and weekly limits, or spent vs limit or budget, depending on how Claude Code is signed in | 5B |
| 15 | Future widgets and controls: mic mute, GitHub activity, now playing, calendar, system stats, and others | 8+ |

## System at a glance

```mermaid
flowchart LR
    Home["Home PC<br/>KvmAgent"] <-->|"Wi-Fi"| Pi
    Work["Work PC<br/>KvmAgent"] <-->|"Wi-Fi"| Pi
    Browser["Browser<br/>(admin site)"] --> Pi
    Pi["Raspberry Pi 4<br/>DeskDashboard"] -->|"HDMI (+ screen off)"| LCD["11.9in touch display"]
    LCD -->|"touch"| Pi
    Pi -->|"GPIO → optocoupler"| KVM["VP-SW223 KVM"]
    KVM -->|"USB"| Home
    KVM -->|"USB"| Work
```

More detail is in [01-architecture.md](01-architecture.md).

## Plan documents

| File | Contents |
|------|----------|
| [01-architecture.md](01-architecture.md) | System overview, technology choices, solution layout, data flow |
| [02-raspberry-pi-setup.md](02-raspberry-pi-setup.md) | Step-by-step Pi setup: OS, display, touch, kiosk boot |
| [03-dashboard-app.md](03-dashboard-app.md) | Avalonia app design: hosting, widget framework, layout, touch, theming |
| [04-widgets.md](04-widgets.md) | Specs for the Clock, Weather, and KVM widgets, plus the future widget backlog |
| [05-kvm-agent.md](05-kvm-agent.md) | PC-side agent: USB detection, reporting protocol, install |
| [06-deployment-and-operations.md](06-deployment-and-operations.md) | Build, deploy, update, config, logging, and reliability |
| [07-roadmap.md](07-roadmap.md) | Phased milestones with task checklists |
| [08-risks-and-open-questions.md](08-risks-and-open-questions.md) | Unknowns to resolve, risks, answered questions, decisions log |
| [09-kvm-control-hardware.md](09-kvm-control-hardware.md) | Pi → KVM control-port circuit (optocoupler), closed-loop switching, backlight/screen-off options |
| [10-web-admin.md](10-web-admin.md) | Blazor admin site: settings pages, storage and live reload, system permissions, security |
| [phases/](phases/README.md) | **Detailed plan for each phase**, phase status, and results recorded during implementation |
| [11-context-panels.md](11-context-panels.md) | App-aware slide-in panels: matching, action model, key injection, UI, game and Zoom caveats |
| [12-slack.md](12-slack.md) | Slack notifications (Windows notification listener or Slack API), banners, feed, huddle panel, privacy |
| [13-claude-code-usage.md](13-claude-code-usage.md) | Claude Code usage widget: data sources (status line, OpenTelemetry, auth status), modes, freshness, contracts |
| [design/](design/README.md) | **Visual and interaction design:** design system, component specs, screens and flows, and HTML mockups plus a clickable prototype ([mockups/index.html](design/mockups/index.html)) |
| [agent-design/](agent-design/README.md) | **PC agent redesign** (draft for review): tray flyout and menu, one main window (Overview, Launchers, Panels, Integrations, Settings, About & logs), setup wizard; HTML mockups in light and dark ([mockups/index.html](agent-design/mockups/index.html)) |

## Key decisions at a glance

- **UI framework:** [Avalonia UI](https://avaloniaui.net/) 12.x (12.1.6 pinned). It is cross-platform C#/XAML and can render **directly to the display through Linux DRM/KMS with libinput touch**, so no X11, Wayland, or desktop is needed. The same app also runs as a normal window on Windows for development.
- **Runtime:** .NET 10 (LTS), published **self-contained for `linux-arm64`**, so the Pi doesn't need .NET installed.
- **OS:** Raspberry Pi OS **Lite** (64-bit). The app runs as a `systemd` service that starts at boot and restarts on failure.
- **Single process on the Pi:** the Avalonia UI, background data services, the **agent HTTP API**, and the **Blazor web admin site** all share one Generic Host and one Kestrel server on port 80.
- **Weather:** [Open-Meteo](https://open-meteo.com/). It's free and needs no API key. Its Geocoding API powers location search in the admin site.
- **KVM detection:** each Windows 11 PC runs a small **tray app that starts at logon**. It watches for the KVM's USB devices by VID/PID and reports presence plus power and display state to the Pi. The Pi works out which PC is selected.
- **KVM control:** the switch has only a toggle button (front panel, or an external button on its Control port). The Pi pulses GPIO17 through an **optocoupler** wired across that external button, then confirms the result using the agents' reports.
- **PC controls:** agents keep an outbound **SignalR** connection to the Pi for volume, mute, launching programs, and **context panels**. Launchers and panels are **configured on each PC**; the Pi only displays them and sends "button X tapped".
- **Power:** a Mean Well LRS-35-12 (12 V) feeds two buck converters, one for the Pi and one for the display. The screen is turned off by stopping the HDMI signal (DPMS) or by a relay on the display's 5 V. The PWM backlight mod is shelved because it needs fine soldering.
- **Settings:** edited in the web admin site, stored in `/var/lib/deskdashboard/settings.json`, and applied live without a restart.
- **Development loop:** build and test on Windows in a 1480×320 window, with a fake KVM agent. Deploy to the Pi with one script.

## Proposed repository layout

```
DeskDashboard/
├─ plan/                         ← this plan
├─ docs/                         ← finished user docs (Pi setup, agent install), promoted from plan/ once validated
├─ src/
│  ├─ DeskDashboard.App/         ← Avalonia app + host + embedded API (runs on Pi and Windows)
│  ├─ DeskDashboard.Admin/       ← Blazor admin site (Razor class library hosted by the App)
│  ├─ DeskDashboard.Core/        ← widget abstractions, layout model, shared services
│  ├─ DeskDashboard.Contracts/   ← DTOs shared between dashboard and KVM agent
│  ├─ DeskDashboard.Widgets/     ← built-in widgets (Clock, Weather, Kvm, …)
│  └─ KvmAgent/                  ← Windows 11 tray agent (starts at logon)
├─ tests/
│  ├─ DeskDashboard.Core.Tests/
│  ├─ DeskDashboard.Widgets.Tests/
│  └─ KvmAgent.Tests/
├─ hardware/                     ← KVM interface schematic, power wiring notes, photos, measurements
├─ spikes/                       ← throwaway feasibility programs (Phase 0); never referenced by src/
├─ deploy/
│  ├─ pi/                        ← setup.sh, systemd unit, udev + polkit rules, config.txt snippets
│  └─ scripts/                   ← deploy.ps1 (the agent installs itself: `KvmAgent.exe install`)
├─ DeskDashboard.sln
└─ Directory.Build.props
```
