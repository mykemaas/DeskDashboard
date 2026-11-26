# Windows agent

`KvmAgent.exe` runs on each PC (Home and Work) as a tray app in your user session. It tells the Pi whether this PC has the KVM's keyboard and mouse and whether it's awake, switches the KVM with **Ctrl+Alt+Win+K**, carries out the panel's volume, launcher and context-panel buttons, and sends Slack and Claude Code status if you turn those on. It never touches the switch itself; the Pi does that ([kvm-interface.md](kvm-interface.md)).

Design and reasoning: [plan/05-kvm-agent.md](../plan/05-kvm-agent.md), [plan/11-context-panels.md](../plan/11-context-panels.md), [plan/12-slack.md](../plan/12-slack.md), [plan/13-claude-code-usage.md](../plan/13-claude-code-usage.md).

## Before you start

- The Pi is set up and you've set the admin password ([pi-setup.md](pi-setup.md)).
- The Pi has a DHCP reservation. The agent talks to it by IP address.
- In Windows, the Wi-Fi network is set to **Private**.
- No admin rights, PowerShell scripts or .NET install are needed on the PC.

## Install

1. In the admin site, open **KVM**. For the PC you're on, click **Generate token** if it has none, then **Download agent package**. The zip holds:
   - `KvmAgent.exe` (self-contained, about 50 MB)
   - `ddstatus.exe` (the Claude Code status line relay)
   - `README.txt`
   - `appsettings.json`: **this PC's** settings, with the Pi's IP address and this PC's token. Keep it to this PC.
2. Unzip the whole folder anywhere (Downloads is fine).
3. Double-click `KvmAgent.exe`. The setup wizard shows this PC's name and checks that the panel can be reached, then **Install**:
   - copies the agent (and `ddstatus.exe`) to `%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\`
   - saves the settings as `%LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json` (an existing file is kept as `appsettings.json.bak`). If the agent is already installed for this PC, its settings are kept and only the package's address and token are taken.
   - registers a Task Scheduler task for your user, **"DeskDashboard KVM agent"**, that starts it at sign-in, keeps running on battery and restarts it if it stops. If Task Scheduler is blocked, it uses a Startup-folder shortcut instead.
   - adds **DeskDashboard Agent** to the Start menu and to Windows' **Installed apps**
   - sends a test report to the Pi, checks whether the KVM's devices are here, and starts the agent

   Each step ticks off as it's done. If the test report doesn't get through, the wizard says what to check and offers **Try again**; the agent is installed either way and keeps trying. **Set up launchers** on the last page opens the agent on its Launchers page.
4. Look for the monitor icon in the tray (it may be under the **^** arrow):

   | Icon | Means |
   |---|---|
   | Blue, filled | This PC has the keyboard and mouse |
   | Grey | The other PC has them |
   | Amber | The Pi doesn't know which PC has them |
   | Red | The agent can't reach the Pi |

5. Repeat on the other PC with **its** package.

On a managed work PC, if endpoint protection or policy blocks the agent, ask IT to approve `KvmAgent.exe`, `ddstatus.exe` and the install folder rather than working around it.

### Update

The agent updates itself from the Pi: after `deploy.ps1` puts a newer agent on the Pi, each PC's agent offers it (a notification, **Update to …** in the tray menu, and Overview) within a few seconds of reconnecting, or within 3 hours. **Update now** downloads it from the Pi, checks it, installs it in place and restarts; settings, launchers and panels are kept, and it says **Updated to …** when it's back. An older build on the Pi is never offered. **About & logs › Check now** asks straight away.

You can also download a fresh package and run it: the wizard updates the installed agent, keeping its settings.

From a command prompt, `KvmAgent.exe install` does the same without the dialog; add `--config <path>` to use a different settings file, or `--no-start` to not start it.

### Uninstall

**Settings › Uninstall the agent**, or Windows' **Installed apps › DeskDashboard Agent › Uninstall**. It removes the sign-in task (or shortcut), the Start menu entry and the installed exe, and puts Claude Code's settings back as they were. Your launchers, panels and settings are kept unless you tick **Also remove my settings, launchers and panels**.

From a command prompt: `"%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\KvmAgent.exe" uninstall` (add `--remove-config` to delete the settings too).

## Files on the PC

| Path | What |
|---|---|
| `%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\` | `KvmAgent.exe`, `ddstatus.exe` |
| `%LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json` | Connection, token, hotkey, USB device matchers |
| `…\KvmAgent\launchers.json` | This PC's launchers |
| `…\KvmAgent\panels.json` | This PC's context-panel profiles |
| `…\KvmAgent\integrations.json` | Slack and Claude Code settings |
| `…\KvmAgent\logs\` | Rolling log files |

**Settings** in the agent's window (double-click the tray icon) changes everything in `appsettings.json`: the panel's address and token (checked against the panel before saving, or imported from a downloaded package), this PC's name, the hotkey (click it and press the new keys; **Reset** goes back to the default), the KVM devices (**Find devices…**), starting at sign-in, the tray icon, and the timing. Each change is saved at once, with the previous file kept as `appsettings.json.bak`. The hotkey, devices, name and tray icon apply straight away; a new address or token restarts the agent; timing applies at the next restart (**Restart the agent** is next to it). **Settings file › Open folder** opens the folder.

You can still edit the file by hand while the agent is stopped. The agent looks for `appsettings.json` in `%LOCALAPPDATA%\DeskDashboard\KvmAgent`, then `%ProgramData%\DeskDashboard\KvmAgent`, then next to the exe. Its `Agent` section:

| Key | Default | Meaning |
|---|---|---|
| `MachineId` | from the package | `home` or `work`; must match the admin KVM page |
| `DisplayName` | from the package | Shown in messages |
| `DashboardUrl` | `http://<pi-ip>` | The Pi |
| `Token` | from the package | This PC's token. Rotating it on the KVM page means downloading a new package. |
| `HeartbeatSeconds` | `15` | |
| `PollSeconds` | `5` | |
| `DebounceMilliseconds` | `1000` | Wait after a USB change before checking |
| `ToggleHotkey` | `Ctrl+Alt+Win+K` | |
| `ShowTrayIcon` | `true` | Off: open the agent from the Start menu's **DeskDashboard Agent** (starting it again while it runs opens its window) |
| `Devices` | KVM hub, receiver, keyboard | USB devices (`Role`, `Vid`, `Pid`) that mean "the KVM is on this PC". Present if **any** is present. |

The package ships the matchers found on this setup: `05E3:0610` (the KVM's USB 2 hub), `046D:C52B` (a Logitech Unifying receiver) and `1A2C:4324` (the keyboard). If you change the keyboard or receiver, use **Settings › KVM devices › Find devices…**: switch the KVM away and back when it asks, and it lists what moved. The device list there shows whether each one is present right now. (`discover`, below, does the same from the command line.)

## Tray menu

Left-click: a status flyout (both PCs, Switch, volume, Slack and Claude Code at a glance). Double-click: the agent's window. Right-click: **Switch to …** (with the hotkey) · **Open DeskDashboard Agent** · **Release stuck keys** · **Send test report** · **Open log** · **Exit**

## Command line

The same exe. It has no console of its own, so from PowerShell add `| Out-Host` to make the prompt wait for the output. Run it from the install folder:

```powershell
cd "$env:LOCALAPPDATA\Programs\DeskDashboard\KvmAgent"
.\KvmAgent.exe test | Out-Host
```

| Command | What it does |
|---|---|
| `KvmAgent.exe` | Run in the background (what the sign-in task does) |
| `list` | Print the USB devices present: VID:PID, name, device id |
| `discover [--rounds N] [--settle s]` | Switch the KVM away and back **with its own front button** while it watches; prints the devices that moved, ready to paste into `Devices` |
| `test` | Detect once, send one report, print the Pi's answer |
| `toggle` | Ask the Pi to press the KVM button and wait for confirmation (bind it to a Stream Deck key or shortcut if you like) |
| `install [--config path] [--no-start]` | Install or update for this user |
| `uninstall [--remove-config]` | Remove the task and the installed exe |
| `release-keys` | Release Ctrl/Alt/Shift/Win if Windows thinks they're stuck down |
| `volume [n\|mute\|unmute]` | Show or set this PC's volume |
| `launchers [--icons folder]` | List this PC's launchers, optionally saving their icons as PNGs |
| `launch <id>` | Run one launcher, as the panel would |
| `editor [panels]` | Open the Launchers & Panels editor, optionally on the Panels page |
| `panels [--watch]` | List the context-panel profiles; with `--watch`, print the active profile, foreground window and microphone users as they change (Ctrl+C to stop) |
| `slack` | Check Slack's notifications can be read (counts only, no content) |
| `claude` | Show Claude Code's sign-in mode and whether the status line relay is connected |

Every command accepts `--config path`. `KvmAgent.exe help` prints the list.

## Launchers & Panels editor

Open it from the tray (**Launchers & Panels…**). It has three pages. Launchers and panels are set **only on the PC**: the Pi just shows names and icons and asks for an item by id, so it can't add or change what runs. The admin site's **PC Controls** and **Context panels** pages show them read-only.

**Launchers.** Add an app by browsing for an `.exe` or `.lnk`, picking from the Start menu's apps, or typing a URL (`https://`, `zoommtg://`, …). The order here is the order on the panel. Untick **Show on the panel** to put an entry under **More** instead. Test-launch from the editor. Saved to `launchers.json`, which you can also edit by hand; the agent reloads it.

**Panels.** Context-panel profiles: a set of buttons that slides in on the panel while a matching app is in front on the selected PC (Zoom, StarCraft II, …). A profile matches on process name and optionally a window-title regex, and can require the app to be using the microphone (so a call panel shows only during a call). Buttons send keys, text, launch things, or change volume. Starter templates are under **Add ▾**. Matching happens on the PC; only the active profile's labels and icons go to the Pi. Use `KvmAgent.exe panels --watch` to see what matches. Profile format: [plan/11-context-panels.md](../plan/11-context-panels.md).

**Integrations.** Settings save as you change them, to `integrations.json`.

## Integrations

### Slack

Tick **Show this PC's Slack notifications on the panel** and choose the kinds (direct messages, mentions, thread replies, keywords).

- The agent reads the notifications Slack desktop already shows on this PC, from Windows' notification database (read-only). Nothing to install in Slack and no tokens; it follows your Slack notification preferences.
- **Previews are off** unless you turn them on for this PC. Without a preview, only the workspace, conversation, sender, time and kind leave the PC.
- The unseen count resets when Slack is in the foreground on that PC.
- The Pi keeps notifications in memory only (the latest 50 per PC).
- Check it works with `KvmAgent.exe slack | Out-Host`.

The database format is undocumented. If a Windows update changes it, the panel says it can't read Windows' notifications for that PC. Banner settings (on/off, DMs only, duration) are on the admin **Integrations** page.

### Claude Code

Click **Connect**. It:

- sets `statusLine` in `%USERPROFILE%\.claude\settings.json` to `ddstatus.exe`, which forwards Claude Code's status JSON to the agent. **Your own status line keeps working**: it runs behind the relay.
- optionally (the checkbox) sends Claude Code's cost events to the agent over OpenTelemetry on `127.0.0.1:4318`, localhost only.
- backs up the file first as `settings.json.ddbak`. **Disconnect** puts your settings back.

Things to know:

- Only the `claude` CLI **in a terminal** draws a status line, so the session and weekly limit meters need a terminal session. Sessions in the VS Code extension or the desktop app still count towards cost through telemetry.
- Claude Code reads its settings when a session starts, so restart running sessions (and VS Code) after Connect.
- The mode (subscription, API key spend, cloud) is detected with `claude auth status`; you can override it in the editor, and set a monthly budget for API-key mode.
- Only numbers leave the PC. The agent never reads Claude Code's credentials file.
- If your employer's managed settings set `statusLine`, the relay can't be installed; that PC shows cost but no limits.
- Check with `KvmAgent.exe claude | Out-Host`.

> 🔬 Unverified: whether Team and Enterprise seats get the limit windows in the status line (the docs list Pro, Max and Ultra). If not, those PCs show cost and sessions but no meters. See [plan/13 § Risks](../plan/13-claude-code-usage.md#risks-and-unknowns).

"Home and Work use the same Claude account" and the warning levels are on the admin **Integrations** page.

## Troubleshooting

| Symptom | Check |
|---|---|
| Red tray icon | The Pi's IP in `DashboardUrl`; the Pi is up (`http://<pi-ip>/api/v1/health`); the network is **Private** in Windows. `KvmAgent.exe test` shows the Pi's answer. |
| Amber icon, or the panel doesn't know which PC is selected | The KVM devices: **Settings › KVM devices** shows which are present; **Find devices…** finds them again. |
| Hotkey does nothing | **Settings › Switch hotkey** says "Taken by another app" when another app has it: record a different one. |
| Modifier keys act stuck after a switch | Tray → **Release stuck keys**, or `KvmAgent.exe release-keys` |
| "No config found" in the log | Download the package again and reinstall. |
| Installed but not running after sign-in | Task Scheduler → **DeskDashboard KVM agent**; or a shortcut in the Startup folder if the task was refused |
