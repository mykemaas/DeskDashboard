# Raspberry Pi setup

From a blank microSD card to the dashboard on the panel. Tested on Raspberry Pi OS Lite 64-bit (Debian 13 trixie, kernel 6.18) on a Pi 4 with the Waveshare 11.9" HDMI LCD (320×1480).

Background and the measurements behind each setting: [plan/02-raspberry-pi-setup.md](../plan/02-raspberry-pi-setup.md) and [phase 0](../plan/phases/phase-0-hardware-spikes.md).

## What you need

- Raspberry Pi 4 (2 GB or more) with heatsinks. Under a 5-minute 4-core stress test the SoC still reaches its soft temperature limit with stick-on heatsinks in still air. That was accepted (risk R27 in [plan/08](../plan/08-risks-and-open-questions.md)); add a fan if it bothers you.
- A good microSD card (A1/A2, 16 GB or more).
- Waveshare 11.9" HDMI LCD, a micro-HDMI to HDMI cable, and a USB cable for touch.
- The power supply and buck converters, wired and set: see [power-wiring.md](power-wiring.md).
- Optional for now: the KVM interface ([kvm-interface.md](kvm-interface.md)).
- On your Windows PC: the .NET 10 SDK (the version is pinned in [global.json](../global.json)), the OpenSSH client (built into Windows), and an SSH key (`~/.ssh/id_ed25519.pub`).

Cabling:

- Micro-HDMI into the Pi's **HDMI0** port (the one nearest the USB-C power port) and into the display's HDMI input.
- A USB-A port on the Pi to the display's **Touch** port.
- Buck 2 to the display's **Power** port, buck 1 to the Pi.

## 1. Flash the OS

1. Install **Raspberry Pi Imager** on your PC.
2. Choose **Raspberry Pi 4**. For the OS, scroll down to **Raspberry Pi OS (other)** and pick **Raspberry Pi OS Lite (64-bit)**.
3. In the customisation step, set:
   - Hostname `deskdash` (it then answers as `deskdash.local`)
   - Username `pi` and a password. The scripts assume `pi`; if you pick another name, pass `-User` to `deploy.ps1`.
   - Wi-Fi name, password and country
   - Locale and time zone (the time zone can be changed later from the admin site)
   - **Enable SSH** with public-key authentication, pasting your PC's `~/.ssh/id_ed25519.pub`
4. Flash the card, put it in the Pi and power up. Wait for the first boot to finish (Imager's settings are applied on this boot), then check you can log in:

   ```powershell
   ssh pi@deskdash.local
   ```

5. On the Pi, bring it up to date:

   ```bash
   sudo apt update && sudo apt full-upgrade -y
   sudo reboot
   ```

6. On your router, give the Pi a **DHCP reservation**. The agents on the PCs use its IP address, because `deskdash.local` is unreliable from Windows.

## 2. Bootstrap and first deploy

One command from the repo root on your PC does both:

```powershell
./deploy/scripts/deploy.ps1 -PiHost deskdash.local -FirstTime
```

It builds the app for `linux-arm64`, copies [deploy/pi/](../deploy/pi) to `~/deskdash-setup` on the Pi, runs [setup.sh](../deploy/pi/setup.sh) with sudo (it asks for the `pi` password once), then installs the build and starts the service.

Then reboot once so the display settings take effect:

```powershell
ssh -t pi@deskdash.local sudo reboot
```

### What setup.sh does

It is safe to run again; each step checks whether it's already done.

- Installs the packages the app needs (DRM/EGL, libinput, fonts, the current `libicuNN`) plus `libinput-tools`, `evtest`, `gpiod` and `rsync`.
- Adds the panel block to `/boot/firmware/config.txt` and edits `cmdline.txt` (see [Display and touch](#3-display-and-touch)). The originals are saved as `config.txt.deskdash-orig` and `cmdline.txt.deskdash-orig`.
- Disables cloud-init (it has done its job by then and only prints banners on every boot).
- Creates the `deskdashboard` service user (groups `video`, `render`, `input`, `gpio`) and the directories:

  | Path | Holds | Owner |
  |---|---|---|
  | `/opt/deskdashboard` | The app, replaced on every deploy | the deploy user |
  | `/etc/deskdashboard` | `appsettings.Production.json` (bootstrap settings), optional `secrets.env` | root, group `deskdashboard`, mode 750 |
  | `/var/lib/deskdashboard` | `settings.json`, caches, login keys | `deskdashboard`, mode 750 |

- Installs `/etc/deskdashboard/appsettings.Production.json` **only if it doesn't exist yet**.
- Installs the systemd unit ([deskdashboard.service](../deploy/pi/deskdashboard.service)), enables it, and disables the login prompt on tty1.
- Installs the polkit rule ([50-deskdashboard.rules](../deploy/pi/50-deskdashboard.rules)) so the admin site can set the time zone, reboot and shut down, and the panel's Wi-Fi sheet can scan for and join networks.
- Writes `/etc/sudoers.d/deskdashboard`, so the deploy user can start, stop, restart and check the service without a password, and adds the deploy user to `systemd-journal` so it can read the log.
- Turns Wi-Fi power saving off (it delays agent reports otherwise). This takes effect the next time the connection comes up, so after the reboot.
- Caps the journal at 50 MB.

Options, as environment variables after `sudo`:

| Variable | Effect |
|---|---|
| `DEPLOY_USER=pi` | The user that deploys. Default: the user running sudo. `deploy.ps1` passes its `-User`. |
| `ROTATE=90` | Console rotation in `cmdline.txt`, 90 (default) or 270, depending on how the panel is mounted |
| `SKIP_DISPLAY_CONFIG=1` | Leave `config.txt` and `cmdline.txt` alone |
| `TOUCH_MATRIX="0 -1 1 1 0 0"` | Install a libinput calibration udev rule. Only for rotation strategy B, which isn't used. |
| `DISABLE_BLUETOOTH=1` | Turn Bluetooth off |

To run it by hand with an option:

```powershell
scp -r deploy/pi pi@deskdash.local:~/deskdash-setup
ssh -t pi@deskdash.local 'sudo DISABLE_BLUETOOTH=1 bash ~/deskdash-setup/setup.sh'
```

## 3. Display and touch

`setup.sh` does all of this. It's listed here so you can check it or redo it by hand.

**`/boot/firmware/config.txt`**, appended below the default `dtoverlay=vc4-kms-v3d`:

```ini
# >>> deskdashboard >>>
hdmi_force_hotplug=1
max_framebuffer_height=1480
hdmi_group=2
hdmi_mode=87
hdmi_timings=320 0 80 16 32 1480 0 16 4 12 0 0 0 60 0 42000000 3
disable_splash=1
# <<< deskdashboard <<<
```

**`/boot/firmware/cmdline.txt`** (a single line):

- At the start: `video=HDMI-A-1:320x1480,rotate=90`. Don't add `M` or `@60`: without a refresh rate the kernel uses the panel's own EDID mode (57.68 Hz). With `M@60` it invents a mode with the wrong blanking and the left edge smears.
- `console=tty1` changed to `console=tty3`, so boot messages go to a console the panel doesn't show.
- At the end: `quiet loglevel=3 logo.nologo vt.global_cursor_default=0 consoleblank=0`.

`/boot/firmware` is a FAT partition: run `sudo sync` after editing it by hand, before pulling the power.

**Rotation.** Two settings, for two different things:

| Setting | Where | Value | Rotates |
|---|---|---|---|
| `rotate=` | `cmdline.txt` | `90` | The text console only |
| `Display:Rotation` | app config | `270` | The dashboard's output **and** its touch input |
| `Display:RotationStrategy` | app config | `Backend` | Avalonia's DRM backend does the rotation |

Avalonia's direction is the opposite of the console's, which is why the numbers differ. These values are upright for the panel as mounted; if you mount it the other way round, change both. The app values are in `/etc/deskdashboard/appsettings.Production.json`, and rotation can also be changed on the admin **Screen** page (it's saved in `settings.json` and applies after a restart).

**Touch.** Leave the display board's **Rotate Touch** setting at the factory default (portrait). The app rotates touch itself, so if the board rotates it too, the axes swap. Each 4-second hold of the Rotate Touch button turns touch by 90° and the board remembers it; if someone has changed it, keep holding until `sudo libinput debug-events` shows a tap at the top-left (as mounted) at about `5/99` and top-right at about `2/1`. No udev rule is needed.

**DRM card.** The app uses `/dev/dri/by-path/platform-gpu-card` by default. Don't point it at `/dev/dri/card0` or `card1`: on a Pi 4 the HDMI and 3D nodes swap numbers between boots.

To check the display mode: `sudo apt install -y kms++-utils`, then `kmsprint -m`. The EDID mode is flagged `P|D`; a mode the kernel made up is flagged `U`.

## 4. Deploy updates

From the repo root on your PC:

```powershell
./deploy/scripts/deploy.ps1                 # build, copy, restart, show the log and /api/v1/health
./deploy/scripts/deploy.ps1 -SkipAgent      # faster: keep the Windows agent package already on the Pi
```

| Parameter | Default | Effect |
|---|---|---|
| `-PiHost` | `deskdash.local` | The Pi's name or IP |
| `-User` | `pi` | The SSH user |
| `-FirstTime` | off | Run `setup.sh` first (section 2) |
| `-SkipBuild` | off | Deploy the last build in `artifacts/` again |
| `-SkipAgent` | off | Don't rebuild the Windows agent; keep `/opt/deskdashboard/agent/` on the Pi |
| `-NoRestart` | off | Install without starting the service |

A deploy replaces everything in `/opt/deskdashboard` and nothing else. Your settings in `/var/lib/deskdashboard` and `/etc/deskdashboard` are kept. The build also includes the Windows agent package that the admin site hands out ([agent-install.md](agent-install.md)).

## 5. First run: the admin site

1. Open `http://<pi-ip>/` from any PC on the network. On the panel, a long-press on the clock shows the address and a QR code.
2. The first visit asks you to **set the admin password** (at least 8 characters). This page is only available until a password is set.
3. **Location & Time:** search for your city, check the time zone and units.
4. **KVM:** check the two machines (Home on port 1, Work on port 2), generate a token for each, and download each PC's agent package ([agent-install.md](agent-install.md)).

Admin pages: Status, Location & Time, KVM, PC Controls, Context panels, Screen, Layout, Integrations, System. **System** has the log, restart and reboot buttons, the password change, and **Export settings** / import for backups.

## 6. Where settings live

Later layers win:

1. `/opt/deskdashboard/appsettings.json`: defaults shipped with each build.
2. `/etc/deskdashboard/appsettings.Production.json`: **bootstrap only**: DRM card, rotation, port, logging. Edited by hand, rarely. `setup.sh` never overwrites it.
3. `/var/lib/deskdashboard/settings.json`: **everything you change in the admin site**, including the admin password hash and the agent tokens. Survives deploys. The previous version is kept as `settings.json.bak`.
4. Environment variables (`/etc/deskdashboard/secrets.env`, optional) and command-line arguments.

Changes saved in the admin site apply on the panel straight away; layers 2 and 3 are reloaded when the files change. `settings.json` is plain JSON and can be edited over SSH (as root, or `sudo -u deskdashboard`).

Because `settings.json` wins over the bootstrap file, a value saved from the admin site (for example rotation, from the Screen page) overrides the same value in `appsettings.Production.json`.

The layout saved from the admin **Layout** page goes into a `CustomLayout` section, which replaces the shipped `Dashboard` layout while it has pages. **Reset to default** on that page removes it.

Why it's split this way: [plan/10-web-admin.md § Settings storage](../plan/10-web-admin.md#settings-storage-and-live-reload) and [plan/06 § Configuration layering](../plan/06-deployment-and-operations.md#configuration-layering-pi).

## 7. Screen power and night mode

> Built in Phase 6 and checked on the dev PC. **The exit test on the Pi hasn't been run yet** ([phase 6 § 6.9](../plan/phases/phase-6-screen-power-polish.md#69-on-the-pi-exit-test-and-night-checks)).

**Screen off.** The panel goes dark (DRM DPMS: the backlight turns fully off, touch keeps working) when **every** configured PC is asleep, off, offline or has its display off for `Screen:OffGraceSeconds` (default 60 s). For the last `Screen:CountdownSeconds` (default 45 s) a "Screen off in N s" pill shows at the top; any touch restarts the wait. It comes back on as soon as any PC wakes.

**Tap to wake.** A tap on the dark screen turns it on for `Screen:TouchWakeSeconds` (default 30 s). That tap is swallowed: it never reaches a button underneath. If the PCs are still idle afterwards, it goes dark again. A context panel arriving for the selected PC also wakes it. Slack notifications don't.

**Night mode** swaps in a dim, warm palette (the backlight itself can't be dimmed in software; set its brightness once with a long press on the display's ON/OFF button).

| `Night:Mode` | When |
|---|---|
| `Sun` (default) | Sunset to sunrise, from the weather data. Uses the fixed times until weather data arrives. |
| `Schedule` | From `Night:Start` to `Night:End`, local time, `HH:mm` (defaults `21:00` and `07:00`) |
| `Off` | Never automatically |

**Where to change it:** the admin **Screen** page (`/screen`) has all of these, plus "DisplayOff counts as asleep" (`Screen:TreatDisplayOffAsAsleep`, on by default, needed for laptops with Modern Standby), the method (`Screen:Method`: `Auto`, `Dpms`, `BlackOverlay`, `None`), rotation, and test buttons: screen off now, on, keep on, night now. On the panel, long-press the clock for the info sheet's **Night mode** switch and **Screen off** button. "Night now" lasts until the next automatic change; "Keep on" lasts until you turn it off or the app restarts.

If DPMS fails, the app logs it once and uses a black overlay instead (the backlight stays on); the Screen page shows which method is in use.

The rules in full: [plan/04-widgets.md § Screen power](../plan/04-widgets.md#screen-power-not-a-widget-but-driven-by-kvm-state).

## 8. Day to day

If the app ever hangs, systemd's watchdog restarts it in about 35 s (the log says "Watchdog timeout" and why the app stopped pinging).


```bash
journalctl -u deskdashboard -f              # live log (the deploy user can read it without sudo)
journalctl -u deskdashboard -b -e           # this boot, jump to the end
sudo systemctl restart deskdashboard        # no password needed for the deploy user
curl http://localhost/api/v1/health         # version, uptime, screen state, per-service status
timedatectl                                 # "System clock synchronized: yes"?
vcgencmd get_throttled                      # see power-wiring.md
```

- The Pi has no real-time clock. Until NTP syncs after boot, the clock shows **NOT SYNCED**. `systemd-timesyncd` is on by default; leave it on.
- If the Pi is under-volted, throttling, or at 80 °C or more, a small badge appears in the clock card's top-right corner. The Status page and the clock's info sheet have the detail.
- Wi-Fi power saving: check it's off with `/sbin/iw dev wlan0 get power_save` (`iw` isn't on the normal user's PATH).

Optional hardening (in [plan/02 § 9](../plan/02-raspberry-pi-setup.md#9-hardening-and-longevity-recommended)): `ufw` limited to your LAN.

## 9. Troubleshooting

| Symptom | Check |
|---|---|
| Blank screen, panel's green LED flashing | No HDMI signal. Cable in **HDMI0**? `hdmi_force_hotplug=1` in `config.txt`? |
| Left edge smeared or cut off | `cmdline.txt` has `M` or `@60` in the `video=` entry. Remove them. |
| Text on the panel during boot | `console=tty3` and the quiet flags in `cmdline.txt`; cloud-init disabled (`/etc/cloud/cloud-init.disabled` exists). Re-run `setup.sh`. |
| App restarts over and over | `journalctl -u deskdashboard -b -e` |
| `drmModeGetResources failed` | `Display:DrmCard` points at the 3D node. Use `/dev/dri/by-path/platform-gpu-card`. |
| "Permission denied" on `/dev/dri/*` | The `deskdashboard` user must be in `video` and `render` (`setup.sh` does this). |
| Touch rotated or mirrored | The board's Rotate Touch setting isn't at factory, or `Display:Rotation` is wrong. See section 3. |
| Lightning-bolt icon, random reboots | Under-voltage: see [power-wiring.md](power-wiring.md#check-the-pi-isnt-under-volted). |
| Agent reports arrive late | Wi-Fi power save still on; reboot after `setup.sh`, then check with `/sbin/iw`. |
| **NO WI-FI** on the clock | Tap the clock, pick the network, and type the password if asked. See [Wi-Fi recovery](#wi-fi-recovery). |
| Wi-Fi sheet says it isn't allowed to change Wi-Fi | The polkit rule on the Pi predates Phase 10. Install it again: see [Wi-Fi recovery](#wi-fi-recovery). |
| KVM doesn't switch | [kvm-interface.md § Testing](kvm-interface.md#test-it-by-hand) |
| Admin changes lost on the panel | Compare `settings.json` with `settings.json.bak` in `/var/lib/deskdashboard`. |

### Wi-Fi recovery

**From the panel (Phase 10).** When Wi-Fi has been down for about a minute, the clock shows **NO WI-FI · TAP TO FIX**. Tap the clock (or long-press it and tap **Wi-Fi** on the info sheet) to open the Wi-Fi sheet:

- A **saved** or **open** network is joined as soon as you tap it.
- A new secured network, or a saved one whose password no longer works, asks for the password on an on-screen keyboard. `?123` and `=\<` switch to digits and symbols; ⇧ once is one capital letter, twice is caps lock.
- The sheet closes itself 3 s after it connects.

The panel needs the Phase 10 polkit rule. On a Pi set up before then, install it once:

```powershell
scp deploy/pi/50-deskdashboard.rules pi@deskdash.local:/tmp/
ssh -t pi@deskdash.local 'sudo install -m 644 /tmp/50-deskdashboard.rules /etc/polkit-1/rules.d/'
```

**If the panel can't do it** (the app won't start, say), you need a console. Ctrl+Alt+F2 does nothing while the dashboard runs, because it holds tty1. So:

1. Power off, put the SD card in a PC, and open `cmdline.txt` on the **bootfs** drive. It's one line: add ` systemd.mask=deskdashboard.service` to the end of it, without a line break.
2. Boot with a USB keyboard attached. Press **Ctrl+Alt+F2** and log in as `pi`.
3. Fix Wi-Fi with `nmcli`. A saved profile's name is often not the network's name (`preconfigured`, `netplan-wlan0-…`), so list them first:
   ```bash
   nmcli connection show                         # saved profiles (NAME, UUID, TYPE)
   nmcli device wifi list                        # what the Pi can see
   sudo nmcli connection up <name or UUID>       # a saved profile
   sudo nmcli --ask device wifi connect "<SSID>" # or a new one; asks for the password
   ```
4. Take the mask out again and reboot:
   ```bash
   sudo sed -i 's/ systemd.mask=deskdashboard.service//' /boot/firmware/cmdline.txt && sudo sync && sudo reboot
   ```
