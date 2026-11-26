# 05: KVM Agent (`KvmAgent`)

## Purpose

A small background app on **each Windows 11 PC** (**Home** and **Work**) connected to the VP-SW223 KVM switch. It:

1. **Reports selection:** whether the KVM's keyboard and mouse are attached to this PC right now.
2. **Reports power state:** awake, display off, going to sleep, resumed, shutting down. The Pi turns its screen off when both PCs are asleep.
3. **Sends control requests:** a global hotkey on the PC asks the Pi to switch the KVM.
4. **Carries out commands from the Pi:** **volume and mute**, and **program launchers** (separate for each PC). See [Command channel](#command-channel-pi--pc).
5. **Watches the foreground app** and activates matching **context panels** (Zoom, StarCraft, …), then runs their button actions. See [11-context-panels.md](11-context-panels.md).

The Pi does the actual switching through GPIO (see [09-kvm-control-hardware.md](09-kvm-control-hardware.md)). The agent never touches the switch.

## Why a per-user tray app, not a Windows Service

The first draft planned a Windows Service. Your answers change that:

| Need | Windows Service | **User-session app** |
|---|---|---|
| Detect USB devices | ✅ | ✅ |
| Suspend/resume events | ✅ | ✅ (`SystemEvents.PowerModeChanged`) |
| **Display on/off state** (needed for screen-off with Modern Standby, see below) | ⚠ Needs a custom service control handler via P/Invoke; .NET's `ServiceBase` drops the data | ✅ `RegisterPowerSettingNotification(GUID_CONSOLE_DISPLAY_STATE)` on a hidden window |
| **Global hotkey** to switch the KVM | ❌ Services can't see the user's desktop (session 0) | ✅ `RegisterHotKey` |
| Future: media now-playing and control, lock, notifications | ❌ | ✅ |
| Runs before logon | ✅ | ❌, but before logon the PC counts as "Offline", which is the right answer for screen-off |

**Decision:** a `net10.0-windows` tray app that starts at logon through a Task Scheduler task, single-instance through a named mutex. Its UI (since Phase 8) is **Avalonia**: a tray icon with a status flyout, one main window, a setup wizard and its own notifications; a hidden Win32 window receives the USB, power, display-state, session-end and hotkey messages. It was WinForms until Phase 8 ([phase 8](phases/phase-8-agent-redesign.md), [agent design](agent-design/README.md)).

## About the switch

The VPFET SW223 is a 2-PC HDMI KVM with a **USB 3.0 hub that is switched between PCs**. When you switch, the USB devices physically disconnect from one PC and enumerate on the other, so presence detection should work. Phase 0 confirms this with the agent's `discover` mode.

Detection targets (choose either, or both):

- **The keyboard and mouse themselves** (VID/PID of your specific devices). Matches your request literally.
- **The KVM's internal USB hub** (VID/PID of the hub chip). Likely more robust, because it doesn't depend on which keyboard is plugged in.

## Behaviour

```mermaid
flowchart LR
    subgraph Events["Events on the PC"]
        Logon["Logon"]
        Usb["USB device change"]
        Poll["Poll every 5 s"]
        Beat["Every 15 s"]
        Disp["Display off / on<br/>GUID_CONSOLE_DISPLAY_STATE"]
        Susp["Suspend"]
        Res["Resume"]
        Key["Hotkey<br/>Ctrl+Alt+Win+K"]
        Bye["Logoff / shutdown"]
    end

    Usb --> Deb["Debounce 1 s"] --> Det["Detect USB presence"]
    Poll --> Det
    Logon --> Det
    Res --> Det
    Det --> Chg{"Changed?"}
    Chg -->|"yes"| RChange["Report: Change"]
    Chg -->|"no"| Skip["Nothing to send"]

    Logon --> RStart["Report: Startup"]
    Res --> RRes["Report: Resume"]
    Beat --> RBeat["Report: Heartbeat"]
    Disp --> RDisp["Report: DisplayOff / DisplayOn"]
    Susp --> RSusp["Report: Suspend<br/>(best-effort, short timeout)"]
    Bye --> RBye["Report: Shutdown<br/>(best-effort)"]
    Key --> Toggle["Ask Pi to toggle KVM"]

    RChange & RStart & RRes & RBeat & RDisp & RSusp & RBye & Toggle --> Pi(["Pi: /hubs/agent<br/>(HTTP fallback)"])
```

- **Debounce:** switching causes a burst of device add and remove events, so the agent waits for things to settle.
- **Retry:** if the Pi is unreachable (for example, Wi-Fi drops), the latest state is retried with backoff. Only the newest report matters, so there is no queue.
- **Heartbeats** let the Pi tell "PC off or asleep" apart from "PC on but not selected".

### Modern Standby caveat

Many Windows 11 PCs, especially laptops, use **Modern Standby (S0ix)** instead of classic S3 sleep. In Modern Standby there may be **no Suspend event**, and the network can stay up, so heartbeats keep arriving. The reliable signal is **the console display turning off**. That's why `DisplayOff` counts as "asleep" for the screen-off rule ([04-widgets.md § Screen power](04-widgets.md#screen-power-not-a-widget-but-driven-by-kvm-state)). On PCs with S3 sleep, the `Suspend` report or the missing heartbeat covers it.

The hotkey works as a toggle: only the selected PC receives keystrokes, so pressing it on Home switches to Work, and pressing it on Work switches back.

## Detection implementation

```csharp
public interface IUsbPresenceDetector
{
    Task<PresenceResult> DetectAsync(CancellationToken ct);
    event EventHandler? DevicesChanged;   // OS device-change notification
}
```

- **Enumeration:** WMI `SELECT DeviceID, Name FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\VID_%'`. WMI only returns present devices. Match `VID_xxxx&PID_yyyy`. If WMI proves slow, switch to the `SetupDiGetClassDevs(DIGCF_PRESENT)` P/Invoke.
- **Change notifications:** `WM_DEVICECHANGE` on the hidden window (`RegisterDeviceNotification` for `GUID_DEVINTERFACE_USB_DEVICE`), which arrives instantly. WMI events are a fallback.
- **Power and display:** `SystemEvents.PowerModeChanged`, `SystemEvents.SessionEnding`, and `WM_POWERBROADCAST`/`PBT_POWERSETTINGCHANGE` for `GUID_CONSOLE_DISPLAY_STATE`.
- **Hotkey:** `RegisterHotKey` on the hidden window. The combination is configurable.
- **Foreground app:** `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` plus `EVENT_OBJECT_NAMECHANGE` (for title changes), then `GetWindowThreadProcessId` → process name. `WindowExists` profiles use `EnumWindows` every 2 s. Matching happens locally; see [11](11-context-panels.md).
- **Key injection:** `SendInput`, with optional scan codes, used for panel buttons.

## Contract changes

`KvmReport` in `DeskDashboard.Contracts` (see [01-architecture.md](01-architecture.md)) gains:

```csharp
bool DisplayOn,
ReportReason Reason   // Startup | Change | Heartbeat | DisplayOff | DisplayOn | Suspend | Resume | Shutdown
```

## Configuration

The agent reads `%LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json` (where it installs itself; `%ProgramData%\DeskDashboard\KvmAgent\` is only the second place it looks):

```json
{
  "Agent": {
    "MachineId": "home",
    "DisplayName": "Home",
    "DashboardUrl": "http://192.168.1.50",
    "Token": "<this PC's token from the admin KVM page>",
    "HeartbeatSeconds": 15,
    "PollSeconds": 5,
    "DebounceMilliseconds": 1000,
    "ToggleHotkey": "Ctrl+Alt+Win+K",
    "ShowTrayIcon": true,
    "Devices": [
      { "Role": "Hub",      "Vid": "05E3", "Pid": "0610" },
      { "Role": "Receiver", "Vid": "046D", "Pid": "C52B" },
      { "Role": "Keyboard", "Vid": "1A2C", "Pid": "4324" }
    ]
  }
}
```

These are the real values from Phase 0.8 (2026-11-24), the same on both PCs because the devices are plugged into the KVM. `05E3:0610` is the KVM's own USB 2 hub (`05E3:0626` is its USB 3 side), `046D:C52B` a Logitech Unifying receiver, and `1A2C:4324` the keyboard. Present = any of them present. Each switch gives a burst of 2 device notifications within 0.4 s, 2–3 s after the press, so the debounce is 1 s. The hub doesn't raise USB-device interface notifications, so use the receiver and keyboard notifications as the trigger and confirm with a WMI snapshot. Re-run `discover` if the keyboard or receiver changes.

**Asleep (Phase 0.8):** the Work laptop (Modern Standby, S0 Low Power Idle Network Connected) sends **no Suspend** on Sleep, only display off and a session lock. Home (S3) sends Suspend. Treat **display off** (`GUID_CONSOLE_DISPLAY_STATE`) as asleep on both, and Suspend as asleep too where it arrives. Non-KVM devices (e.g. a gamepad) can re-enumerate on resume, so only the matchers count.

- The Work PC uses `"MachineId": "work", "DisplayName": "Work"`.
- The easiest way to get this file is to download it from the admin site's **KVM** page, which fills in the URL and token. Then run `discover` to add the device IDs.
- Everything is on **Wi-Fi** (the Pi and both PCs). Give the Pi a **DHCP reservation** and use its IP in `DashboardUrl`; mDNS (`deskdash.local`) from Windows is unreliable. In Windows, set the Wi-Fi network to **Private**. (Wake-on-LAN is off the table over Wi-Fi.)

## Tray, window and notifications (Phase 8)

- **Tray icon** (optional, `ShowTrayIcon`): its colour shows the state (this PC selected, the other, unknown, the Pi unreachable). **Left-click:** a status flyout (both PCs, Switch, volume, Slack and Claude Code at a glance). **Double-click:** the window. **Right-click:** Switch to … (with the hotkey), Open DeskDashboard Agent, Update to … (when offered), Release stuck keys, Send test report, Open log, Exit. With the icon off, the Start menu's **DeskDashboard Agent** opens the window (a second launch signals the running agent).
- **Window:** Overview, Launchers, Panels, Integrations, Settings (everything that was hand-edited in appsettings.json, saved safely and applied live where it can be), About & logs (version, Copy diagnostics, today's log). Pages with their own unsaved changes have a save bar and ask before you leave.
- **Notifications:** the agent's own small window above the tray: switch failed, the Pi unreachable for over a minute, hotkey taken, update ready / updated / failed; never the same one twice within 10 minutes.

Logs go to `%LOCALAPPDATA%\DeskDashboard\KvmAgent\logs`, as rolling files capped at a few MB, readable in **About & logs**.

## CLI modes (same executable)

| Command | Purpose |
|---|---|
| `KvmAgent.exe` | Run normally in the background |
| `KvmAgent.exe list` | Print all present USB devices: VID, PID, name, and DeviceID |
| `KvmAgent.exe discover` | **Guided discovery:** snapshot devices, then wait for the USB set to change while you switch the KVM away and back with its own button (no keypress: the keyboard moves with the KVM), and print what moved as `Devices` entries to paste into the config |
| `KvmAgent.exe test` | Detect once, send one report, and print the HTTP result |
| `KvmAgent.exe toggle` | Ask the Pi to switch the KVM. You can bind this to a Stream Deck or a shortcut. |
| `KvmAgent.exe release-keys` | Release Ctrl/Alt/Shift/Win if Windows thinks they're stuck down |
| `KvmAgent.exe panels [--watch]` | List the context-panel profiles in panels.json; with `--watch`, print the foreground window, the microphone users and the active profile as they change (Phase 5) |
| `KvmAgent.exe slack` | Check that Slack's notifications can be read (counts only) (Phase 5B) |
| `KvmAgent.exe claude` | Claude Code's sign-in mode and whether the status line relay is connected (Phase 5B) |
| `KvmAgent.exe run --open <page>` | Run, opening the window on a page (`settings`, `launchers`…); to a running agent, it hands the page over |
| `KvmAgent.exe uninstall --ui` | The uninstall dialog (what Windows' Installed apps runs) |

The exe is a WinExe (no console at logon); the commands attach to the parent console. From PowerShell add `| Out-Host` so the prompt waits.

## Install and update

- **Get it from the admin site:** the KVM page's **Download agent package** gives a zip per PC: `KvmAgent.exe` (single-file, self-contained, compressed: 50 MB, no .NET needed; it installs itself), `README.txt` and that PC's `appsettings.json`. `deploy.ps1` builds it into the Pi's install (`/opt/deskdashboard/agent/`).
- **Install:** unzip, double-click `KvmAgent.exe`: the **setup wizard** (Phase 8.8) shows this PC and checks the panel, then installs with each step ticking off (or run `KvmAgent.exe install`). No admin rights, no scripts: endpoint protection flags downloaded batch files that start PowerShell. It:
  1. Copies itself to `%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\` and the config to `%LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json` (the previous one kept as `.bak`; an existing install for the same PC keeps its settings and takes only the package's address and token).
  2. Registers a per-user **Task Scheduler** task through the Task Scheduler COM API, at logon, with laptop-safe settings: starts and keeps running on battery, no 72 h time limit, restarts every minute (999 times). If that's refused, a Startup-folder shortcut instead.
  3. Adds the Start menu entry and the **Installed apps** entry (per user).
  4. Sends a test report, checks the KVM devices, and starts the installed copy.
- **Update (Phase 8.9):** the agent updates itself from the Pi. It asks `GET /api/v1/agent/package/info` (agent token) on start, on every reconnect and every 3 h; a **newer build by build time** is offered, and **Update now** downloads `GET /api/v1/agent/package` (this PC's zip), checks KvmAgent.exe's SHA-256, and runs the new exe as `install --keep-config --after <pid> --updated <version>`, which installs over the old agent once it has exited and starts the new one.
- **Uninstall:** Settings, or Installed apps (`uninstall --ui`), or `KvmAgent.exe uninstall [--remove-config]`. It puts Claude Code's settings back. On a managed work PC, ask IT to approve the exe and folder rather than working around their security tools.

**As built (Phase 3):** [src/DeskDashboard.KvmAgent](../src/DeskDashboard.KvmAgent). `AgentCore` holds the behaviour with no Win32 (debounce 1 s, poll 5 s, heartbeat 15 s, retry of the newest report 2/5/10/30 s); `PiConnection` is the hub client (reconnect forever, HTTP fallback, full report on every reconnect); the hotkey waits for its keys to be released before switching, and modifiers still marked down when the keyboard comes back are released (stuck keys after a switch). Measured on Home: 25 MB private memory, 0.23 % of one core idle; a switch is confirmed in a median 4.1 s.

## Command channel (Pi → PC)

You want to control **volume, mute and program launchers** from the panel, so the agent needs a two-way link.

- **Transport:** the agent keeps an outbound **SignalR** connection to the Pi's hub, `/hubs/agent`, authenticated with the bearer token. It reconnects automatically with backoff.
  - The agent stays the client, so **no inbound firewall rules are needed on the PCs**. That suits Wi-Fi PCs.
  - Reports (presence, power) also flow over this connection. The HTTP `POST /api/v1/kvm/report` stays as a fallback and for the CLI `test` command.
  - Connect and disconnect give the Pi an immediate online or offline signal, on top of the heartbeat.
- **Targeting:** panel controls act on the **currently selected PC** by default. You can also choose a PC explicitly. Commands to an offline PC fail fast with a visible message; they are never queued for later.

### Volume and mute

- Uses the Windows Core Audio API (`IAudioEndpointVolume` on the default render device). Implemented through **NAudio's `CoreAudioApi`**, or a thin COM interop if we want no dependency.
- Commands: `SetVolume(0–100)`, `StepVolume(±n)`, `ToggleMute`, `SetMute(bool)`
- The agent **pushes volume and mute changes back** to the Pi through the endpoint's volume-change callback. The panel's slider then follows changes made on the PC itself (keyboard volume keys, the Windows flyout).
- It follows default-device changes, for example when you switch from speakers to a headset.
- *Later:* per-app volume (Zoom vs. Spotify) through audio sessions, and microphone mute, which is very handy for Zoom.

### Program launchers (separate for each PC)

**Each PC has its own launcher list.** Home might have Steam and Spotify while Work has Zoom, VS Code and Outlook. The agent on that PC owns the list. The Pi only displays it and sends "launch `<id>`".

Each PC stores its list in `%LOCALAPPDATA%\DeskDashboard\KvmAgent\launchers.json`:

```json
{
  "Launchers": [
    { "Id": "zoom",    "Name": "Zoom",    "Target": "%APPDATA%\\Zoom\\bin\\Zoom.exe" },
    { "Id": "vscode",  "Name": "VS Code", "Target": "%LOCALAPPDATA%\\Programs\\Microsoft VS Code\\Code.exe",
      "Arguments": "C:\\Git\\DeskDashboard" },
    { "Id": "teams",   "Name": "Teams",   "Target": "shell:AppsFolder\\MSTeams_8wekyb3d8bbwe!MSTeams" },
    { "Id": "standup", "Name": "Standup", "Target": "zoommtg://zoom.us/join?confno=1234567890" },
    { "Id": "outlook", "Name": "Outlook", "Target": "C:\\Users\\me\\Desktop\\Outlook.lnk",
      "IfRunning": "Activate" }
  ]
}
```

- **Supported targets:** `.exe` paths, `.lnk` shortcuts, URLs and URI schemes (`https://`, `zoommtg://`, `vscode://`), Store apps (`shell:AppsFolder\<AUMID>`), and folders. All are launched with `ShellExecute` in your user session.
- **`IfRunning`:** `Launch` (start another instance), `Activate` (bring the existing window to the front), or `Ignore`.
- **Icons:** the agent extracts each target's icon, at 64 px or larger, as a PNG and sends it to the Pi with the list. You can override it with `"Icon": "path.png"`.
- **Advertising:** on connect, and whenever the file changes, the agent sends its full list to the Pi: ids, names and icons, but **not** targets or arguments.
- **Execution:** the Pi sends `Launch("zoom")`. The agent looks up the id in its own list and runs it. **An id not in the list is rejected.** The Pi never sends paths or command lines.

**Launchers are configured on each PC, and only there:**

1. The agent's window, **Launchers** page (Phase 8.4), on that PC. You can:
   - add an app (running apps first, then the Start menu), a program or shortcut, a link, or a folder
   - drag entries to reorder them; **the order here is the order on the panel**, shown in a live preview
   - drag entries between **On the panel** and **Under "More"**
   - test-launch an entry, and undo before saving
2. Or edit `launchers.json` by hand. The agent watches the file and reloads it.

The admin site shows each PC's launchers **read-only**, for reference. The Pi can't add or change them, which is the security boundary: even a compromised Pi could only trigger launchers you set up on that PC.

Launchers use the same **action model** as context panels ([11](11-context-panels.md#action-types-shared-with-launchers)). A launcher is effectively an always-available panel button.

## Slack and Claude Code collectors (Phase 5B)

The agent also gathers two kinds of status for the Pi. Both are configured, and can be turned off, on each PC:

- **Slack notifications** from Windows' notification database (read-only; the Slack API source isn't built). Previews are off by default, and the unseen count resets when Slack is in the foreground. See [12-slack.md](12-slack.md).
- **Claude Code usage** from a status line relay (`ddstatus.exe`, which keeps your own status line working), optional OpenTelemetry on a localhost-only receiver, and `claude auth status` for the mode. Only numbers leave the PC. The agent never reads Claude's credential file. See [13-claude-code-usage.md](13-claude-code-usage.md).

They're set on the window's **Integrations** page (Phase 8.6), which leads with each one's live status, including Claude Code's **Connect / Disconnect** and the projects whose own status line hides the relay.

**As built (Phase 5B):** one **Integrations** page (saves as you change it) writing `integrations.json` beside launchers.json and panels.json. The installer copies `ddstatus.exe` beside the agent. The agent listens on the named pipe `DeskDashboard.ClaudeStatus` (four instances, current user only) and on `127.0.0.1:4318` for OTLP, and keeps this month's spend in `claude-spend.json`. Code: [Integrations/](../src/DeskDashboard.KvmAgent/Integrations).

## Future extensions

- **System stats** in the heartbeat (CPU, RAM, GPU, temperatures)
- **Now playing** (GSMTC): track info plus play/pause/next for the selected PC
- **More PC actions:** lock workstation, sleep, show a notification from the Pi
