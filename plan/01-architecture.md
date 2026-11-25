# 01: Architecture

## System overview

### Physical and network view

```mermaid
flowchart LR
    Browser["Browser on any LAN PC"]
    OpenMeteo[("Open-Meteo API")]

    subgraph Desk["Desk hardware"]
        PSU["Mean Well LRS-35-12<br/>12 V"]
        LCD["Waveshare 11.9in LCD<br/>1480×320 landscape, touch"]
        Pi["Raspberry Pi 4<br/>DeskDashboard.App"]
        KVM["VP-SW223 KVM<br/>port 1 = Home · port 2 = Work"]
        KM["Keyboard + mouse"]
    end

    subgraph PCs["Windows 11 PCs (Wi-Fi)"]
        Home["Home PC<br/>KvmAgent tray app"]
        Work["Work PC<br/>KvmAgent tray app"]
    end

    PSU -->|"buck 5 A → 5.1 V"| Pi
    PSU -->|"buck 3 A → 5.0 V"| LCD
    Pi -->|"HDMI0"| LCD
    LCD -->|"USB touch"| Pi
    Pi -.->|"screen off: DPMS or 5 V relay"| LCD
    Pi -.->|"GPIO17 → optocoupler<br/>3.5 mm TRS Control port"| KVM
    KM --- KVM
    KVM -->|"USB 3 hub (port 1)"| Home
    KVM -->|"USB 3 hub (port 2)"| Work
    Home <-->|"SignalR over Wi-Fi<br/>agent connects out"| Pi
    Work <-->|"SignalR over Wi-Fi<br/>agent connects out"| Pi
    Browser -->|"HTTP :80 admin site"| Pi
    Pi -->|"HTTPS"| OpenMeteo
```

### Inside the dashboard process

```mermaid
flowchart TB
    subgraph Host["DeskDashboard.App (.NET 10 Generic Host, systemd: deskdashboard.service)"]
        subgraph UI["Avalonia UI (DRM/KMS + libinput)"]
            Pages["Pages of widgets<br/>Clock · Weather · KVM · PC Controls"]
            Panel["Context panel layer (slide-in)"]
            Overlays["Overlays (detail views)"]
        end

        subgraph Services["Data and action services (singletons / IHostedService)"]
            Weather["WeatherService"]
            KvmState["KvmStateService"]
            KvmSwitch["KvmSwitchService"]
            Screen["ScreenPowerService"]
            PcCtl["PcControlService"]
            Ctx["ContextPanelService"]
            Settings["SettingsStore<br/>settings.json, live reload"]
        end

        subgraph Web["Kestrel :80"]
            Api["/api/v1/*"]
            Hub["/hubs/agent (SignalR)"]
            Admin["Blazor admin site"]
        end
    end

    UI --> Services
    Admin --> Services
    Api --> Services
    Hub <--> KvmState
    Hub <--> PcCtl
    Hub <--> Ctx
    KvmSwitch --> GPIO17["GPIO17 → KVM"]
    Screen --> ScreenOff["DRM DPMS or GPIO22 relay"]
    Weather --> OM[("Open-Meteo")]
    Settings -.->|"IOptionsMonitor"| UI
```

### Example flow: tapping "Work" on the panel

```mermaid
sequenceDiagram
    actor You
    participant UI as Dashboard UI
    participant Sw as KvmSwitchService
    participant HW as GPIO17 + optocoupler
    participant KVM as VP-SW223
    participant HomeA as Home agent
    participant WorkA as Work agent
    participant State as KvmStateService

    You->>UI: Tap "Work"
    UI->>Sw: SelectAsync("work")
    Sw->>HW: 200 ms pulse
    HW->>KVM: Simulated button press
    KVM-->>HomeA: USB hub disconnects
    KVM-->>WorkA: USB hub connects
    HomeA->>State: Report (keyboard absent)
    WorkA->>State: Report (keyboard present)
    State-->>Sw: Selection = work (confirmed)
    Sw-->>UI: "Switched ✓"
    State-->>UI: Work highlighted, PC Controls and context panel follow Work
```

## Technology choices

| Concern | Choice | Why | Alternatives considered |
|---|---|---|---|
| Language/runtime | C#, .NET 10 LTS | Required by you; LTS support through Nov 2028 | — |
| UI | **Avalonia 12.x** (12.1.6 pinned) | Mature cross-platform XAML. Has a **LinuxFramebuffer/DRM backend with libinput**, so it renders full-screen with no window system. Good touch and gesture support. The same code runs on the Windows desktop for development. | Uno Platform (heavier, and its framebuffer path is less proven on the Pi). Blazor + Chromium kiosk (adds a browser and more RAM, and more moving parts). MAUI (no Linux support). |
| MVVM | CommunityToolkit.Mvvm | Source-generated `ObservableProperty` and `RelayCommand`; light | ReactiveUI |
| Hosting/DI/config/logging | Microsoft.Extensions.Hosting | Standard; gives hosted services, `IOptions`, and logging | — |
| HTTP API on Pi | ASP.NET Core minimal API (Kestrel), in the same process | Agents can push state with no extra daemon | Separate process or MQTT broker (overkill for now; keep as an option) |
| Web admin | Blazor Web App (Interactive Server) + MudBlazor, same Kestrel | All C#; shares services with the touchscreen; live updates for free | Static SPA + REST (more code), Razor Pages (no live status) |
| Pi ↔ agent messaging | ASP.NET Core **SignalR** hub; .NET SignalR client in the agent | Two-way, auto-reconnect, typed hub methods, no inbound ports on the PCs | Raw WebSocket (more plumbing), MQTT (extra broker) |
| PC audio | NAudio `CoreAudioApi` (or thin COM interop) | Volume, mute, change notifications | — |
| GPIO / PWM | `System.Device.Gpio` / `System.Device.Pwm` (.NET IoT) | First-party .NET, libgpiod driver | Shelling out to `gpioset` |
| System control | `Tmds.DBus` → timedated/logind, allowed by polkit | No sudo; narrowly scoped | sudoers entries |
| KVM agent | .NET WinForms tray app (no main window), started at logon | Needs the user session for display state, hotkey, media | Windows Service ([05](05-kvm-agent.md) explains why not) |
| Weather | Open-Meteo | No key, generous free tier, includes forecasts and WMO weather codes | OpenWeatherMap (needs a key), NWS (US only) |
| Logging | `Microsoft.Extensions.Logging` → console → journald on Pi | `journalctl -u deskdashboard` just works | Serilog file sink (wears the SD card) |
| Tests | xUnit + Avalonia.Headless for view tests | Headless runs in CI without a display | — |

## Process model on the Pi

One process, one Generic Host:

1. `Program.Main` builds a `WebApplication` (Kestrel, DI, configuration, logging).
2. It registers data services as singletons and `IHostedService`s, then registers widgets.
3. It starts the host (Kestrel and background services) **without blocking**.
4. It starts Avalonia on the main thread:
   - On the Pi (`--drm` flag, or auto-detected when no `DISPLAY`/`WAYLAND_DISPLAY` is set): `StartLinuxDrm(...)`
   - On Windows/macOS: `StartWithClassicDesktopLifetime(...)`, with the window locked to 1480×320
5. When Avalonia shuts down, the host stops gracefully.

Why one process: shared in-memory state (KVM status arrives over HTTP and appears immediately), one service to manage, one deploy artifact.

## Data flow principles

- **Services own data; widgets only display it.** A `WeatherService` polls on its own schedule, caches the latest result, and publishes changes through an observable or event. Widgets subscribe. Several widgets can share one service, such as a compact weather tile and a detailed forecast panel.
- **Every service exposes a status:** `Loading | Ok | Stale | Error`, with a last-updated timestamp. Widgets show a subtle indicator when data is stale instead of going blank.
- **Offline-first:** the dashboard must render and keep the clock running with no network. Widgets that depend on the network degrade gracefully.
- **UI-thread safety:** services raise changes on background threads. View models marshal to the UI thread with `Dispatcher.UIThread.Post`, wrapped in a helper on the widget base class.

## Shared contracts (`DeskDashboard.Contracts`)

A small library with no dependencies, referenced by both the app and the agent:

```csharp
public sealed record KvmReport(
    string MachineId,          // "home" | "work"
    string DisplayName,        // "Home" | "Work"
    bool KeyboardPresent,
    bool MousePresent,
    bool DisplayOn,            // console display state (Modern Standby-safe "awake" signal)
    DateTimeOffset Timestamp,
    ReportReason Reason,
    string AgentVersion);

public enum ReportReason { Startup, Change, Heartbeat, DisplayOff, DisplayOn, Suspend, Resume, Shutdown }

// Computed on the Pi per machine
public enum MachinePowerState { Awake, DisplayOff, Asleep, Offline }
```

`System.Text.Json` source-generated context (`JsonSerializerContext`) for trim/AOT friendliness.

**As built (Phase 3):** [src/DeskDashboard.Contracts](../src/DeskDashboard.Contracts): the records above plus `KvmStateDto`/`MachineStateDto` (what the Pi pushes and `/kvm/state` returns), `SelectionConfidence` (Confirmed, Inferred, Ambiguous, Unknown), `SwitchResult`, `KvmRoutes`, the hub contracts `IAgentHub` (`Report`, `Toggle`) and `IAgentClient` (`State`), and `ContractsJsonContext` (camelCase, enums as strings).

## Security model (LAN-only)

- Kestrel listens on the LAN on **port 80** (agent API and admin site).
- Agents send `Authorization: Bearer <token>`, **one token per PC** (`Kvm:Machines[].Token`), so the token says which PC is calling and a report for the other PC is refused (403). Tokens are generated and rotated on the admin KVM page and stored in `/var/lib/deskdashboard/settings.json`; the page downloads a ready-made agent package per PC (exe, install script, config).
- The admin site uses cookie auth with an admin password ([10](10-web-admin.md)).
- **Control endpoints** (`/api/v1/kvm/select`, `/toggle`) require the agent token or an admin cookie.
- No inbound internet exposure. Optional: `ufw` on the Pi, allowing port 80 only from the LAN subnet.
