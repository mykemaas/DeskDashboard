# Phase 10: Wi-Fi recovery on the panel

**Status:** 🚧 In progress (started 2026-12-09; built, panel test to run) · **Roadmap:** [07-roadmap.md § Phase 10](../07-roadmap.md)

## Goal

When the Pi drops off Wi-Fi and doesn't come back, you can put it back on a network **from the touchscreen**: no SSH, no keyboard, no pulling the SD card.

**Why now (2026-12-09):** the Pi went off Wi-Fi and wouldn't rejoin. Ctrl+Alt+F2 doesn't reach a console while the dashboard holds tty1, so the only way in was to stop the dashboard from starting (`systemd.mask=deskdashboard.service` added to `cmdline.txt` from a PC), log in on a console, and run `nmcli`. The radio worked and could see the network at full signal. `nmcli connection up "Example WiFi"` said `unknown connection`, because the saved profile's name isn't the network's name: Imager or netplan call it `preconfigured` or `netplan-wlan0-Example WiFi`. A fresh `nmcli device wifi connect` fixed it.

## Decisions before starting (2026-12-09)

| Decision | Choice | Why |
|---|---|---|
| Where Wi-Fi can be changed | **The panel only.** The admin site still has no Wi-Fi settings | The admin site needs the network: one wrong click there cuts you off from the page you'd fix it with. The panel works offline ([10-web-admin.md](../10-web-admin.md#system-level-settings-time-zone-reboot)) |
| How the password is typed | **An on-screen keyboard** in the app (you, 2026-12-09) | Rejected: a hotspot on the Pi with a phone page (wlan0 can't be on Wi-Fi and host a hotspot at once, so recovery is slower and fiddlier); a list of saved networks only (no help when the password changed or the profile is gone, as on 2026-12-09) |
| Talking to NetworkManager | **`nmcli`** as the service user, allowed by the polkit rule | Same pattern as `timedatectl` and `systemctl reboot`. No D-Bus library needed |
| Saved profiles | Found **by SSID**, brought up **by UUID** | A profile's name is often not its SSID (`preconfigured`, `netplan-wlan0-…`); that's what broke `connection up "Example WiFi"` |

## Tasks

### 10.1 Wi-Fi service (Core)
- [x] `IWifiControl` / `NmcliWifiControl` ([WifiControl.cs](../../src/DeskDashboard.Core/Network/WifiControl.cs)): status (`device status` + the network in use), scan (turns the radio on if it's off; rescan, falling back to NetworkManager's last results), connect (saved profile by UUID, with `wifi-sec.psk` updated first when a password is typed; otherwise `device wifi connect`, `-w 25`). `LC_ALL=C`, so the parsing and error messages hold on any locale.
- [x] Terse-output parsing (escaped `:`), access points with the same SSID merged (the strongest wins), hidden networks dropped, sorted connected → saved → signal.
- [x] nmcli errors turned into one line for the panel (wrong password, out of range, not allowed, timed out).
- [x] `WifiMonitor`: polls every 15 s; **lost** = Wi-Fi down for 45 s with no Ethernet link. Short drops while NetworkManager reconnects don't show.

### 10.2 Panel UI
- [x] **Clock:** a red **NO WI-FI · TAP TO FIX** badge while lost; a tap on the clock then opens the Wi-Fi sheet instead of toggling seconds.
- [x] **Info sheet:** a **Wi-Fi** row (network name, or "Not connected") above Night mode. The action rows are now 56 px (the minimum target), so four fit.
- [x] **Wi-Fi sheet** ([Wifi/](../../src/DeskDashboard.Widgets/Wifi/)): the networks in three columns (name, Saved / Secured / Open, lock, signal %), Rescan. A saved or open network is joined straight away. A new secured one, or a saved one whose password is refused, opens the password page. Closes itself 3 s after a successful connect.
- [x] **`TouchKeyboard`** ([TouchKeyboard.cs](../../src/DeskDashboard.Core/UI/TouchKeyboard.cs)): four rows over the full width, letters plus two symbol pages (every printable ASCII character, which is what a WPA passphrase allows), one-shot shift and caps lock, the Enter key is Connect. The password shows as dots, with an eye button to show it. Connect stays disabled until it has 8 characters (WPA), or any for WEP.
- [x] `IOverlaySheetPadding`: an overlay can ask for thinner sheet padding (the Wi-Fi sheet uses 12, 10), so the keys are ~49 px high on the 320 px panel.

### 10.3 Permissions and deployment
- [x] [50-deskdashboard.rules](../../deploy/pi/50-deskdashboard.rules) adds NetworkManager's `network-control`, `wifi.scan`, `enable-disable-wifi` and `settings.modify.system` for the `deskdashboard` user.
- [x] *(Done 2026-12-09, then deployed; the sheet worked on a first look.)* Install the new rule on the Pi, once: `scp deploy/pi/50-deskdashboard.rules pi@deskdash.local:/tmp/` then `ssh -t pi@deskdash.local 'sudo install -m 644 /tmp/50-deskdashboard.rules /etc/polkit-1/rules.d/'`. Polkit picks it up without a restart. (`deploy.ps1 -FirstTime` does it too, by re-running `setup.sh`.)

### 10.4 Exit test (on the panel)
- [ ] Long-press the clock → Wi-Fi row shows the network; tap it → the list, the current network marked Connected.
- [ ] `sudo nmcli connection down <uuid>` over SSH (from a wired link or the console), wait a minute → NO WI-FI on the clock → tap → pick the network → joined with its saved password.
- [ ] Change the saved password to a wrong one (`sudo nmcli connection modify <uuid> wifi-sec.psk wrongwrong`) → the sheet asks for the password → type the real one on the keyboard → connected, and it survives a reboot.
- [ ] Record the time from tapping Connect to "Connected", and whether 49 px keys are comfortable.

## Results

| What | Value |
|---|---|
| Connect time (saved network) | 🔬 |
| Connect time (typed password) | 🔬 |
| Keys comfortable at ~49 px? | 🔬 |

## Notes and surprises

- **Ctrl+Alt+F2 doesn't work while the dashboard runs:** the app holds tty1 and draws straight to the display, so the kernel ignores console switching. To get a console, add `systemd.mask=deskdashboard.service` to the end of the single line in `cmdline.txt` (the boot partition, readable from Windows), boot, Ctrl+Alt+F2, and take it out again afterwards. Now in [docs/pi-setup.md § Troubleshooting](../../docs/pi-setup.md#9-troubleshooting).
- **Passwords are on nmcli's command line** for the moment it runs, so `ps` on the Pi could see them. They're never logged. Acceptable on a single-user Pi; NetworkManager's D-Bus API would avoid it if that ever matters.
- **Snapshots of overlays** skip the 160 ms fade-in (`Snapshot.MatchOverlay`); without that, a capture could land mid-fade and differ between runs.
- Tests: nmcli parsing, state mapping, error lines, connect paths (saved by UUID, new password updates the profile first, new network, refused saved password asks for one, wrong typed password is an error), scan turning the radio on and falling back, the monitor's lost rule (Core, 27); the sheet's flows, keyboard (shift, caps lock, layers, max length, Enter, every printable ASCII character reachable), clock tap and info sheet row (Widgets, 13); snapshots of the list, the password page and the info sheet (3).

## Docs to update when done

| Doc | What changes |
|---|---|
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | The polkit rule now covers Wi-Fi |
| [10-web-admin.md](../10-web-admin.md) | The rule's contents; Wi-Fi on the panel, not the site |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | Decision; R8 mitigation |
| [docs/pi-setup.md](../../docs/pi-setup.md) | Wi-Fi recovery and the console trick in Troubleshooting |
| [design/02-components.md](../design/02-components.md) | Wi-Fi sheet, keyboard, the info sheet's fourth row |
