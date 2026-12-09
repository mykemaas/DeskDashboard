# 02: Raspberry Pi Setup (draft instructions)

> **Verified on the hardware in Phase 0 (2026-11-24)** with Raspberry Pi OS Lite 64-bit (Debian 13 trixie, kernel 6.18). Sections 3 and 4 record what actually worked; see [phase 0](phases/phase-0-hardware-spikes.md) for the measurements.

## Hardware checklist

- Raspberry Pi 4 (2 GB+ is plenty; 4 GB is comfortable)
- Waveshare 11.9" HDMI LCD (320×1480, 5-point capacitive touch over USB)
- Micro-HDMI to HDMI cable (use the Pi's **HDMI0** port, the one nearest the USB-C power port)
- USB-A to the display's **Touch** port, for touch
- **Mean Well supply with two buck converters**: one feeds the Pi, the other feeds the display's **Power** port (see Power below)
- KVM control interface: phono cable and optocoupler ([09-kvm-control-hardware.md](09-kvm-control-hardware.md))
- A good-quality microSD card (A1/A2, 16 GB+). An SSD over USB 3 is optional, for durability.

## Power (Mean Well LRS-35-12 + buck converters)

The supply is a **Mean Well LRS-35-12**: 12 V, 3 A, 36 W, enclosed, with screw terminals.

```mermaid
flowchart LR
    Mains["Mains AC<br/>L / N / earth"] --> PSU["Mean Well LRS-35-12<br/>12 V · 3 A · 36 W"]
    PSU -->|"12 V via 2 A fuse"| B1["Buck 1 (5 A)<br/>set to 5.1–5.2 V"]
    PSU -->|"12 V via 1.5 A fuse"| B2["Buck 2 (3 A)<br/>set to 5.0 V"]
    B1 -->|"USB-C pigtail<br/>or GPIO 5V/GND"| Pi["Raspberry Pi 4"]
    B2 -->|"Power port"| LCD["Waveshare display"]
    Pi -->|"HDMI0"| LCD
    LCD -->|"USB touch"| Pi
    Pi -.->|"screen off: DRM DPMS (no hardware)"| LCD
    Adapter["KVM's own 12 V adapter"] --> KVM["VP-SW223 KVM"]
    Pi -.->|"GPIO17 → optocoupler"| KVM
```

The KVM stays on its own 12 V adapter (see the power budget below).

**Power budget** (12 V side, assuming bucks are about 90% efficient):

| Load | Typical | Worst case |
|---|---|---|
| Pi 4 (CPU load, USB touch) | ~5 W | ~15 W (5.1 V × 3 A) |
| Display (backlight dimmed to full) | ~3–5 W | ~10 W (5 V × 2 A) |
| Losses in the bucks (~10%) | ~1 W | ~3 W |
| **Total** | **~9–11 W** | **~28 W of 36 W** |

That leaves comfortable headroom for the Pi and display. **Don't add the KVM** without measuring it first. Its 4-port USB 3.0 hub can power your peripherals, which could push the worst case past 36 W. Keep it on its own adapter.

**Mains safety:** the LRS series has **exposed screw terminals for mains (L/N/⏚)**.
- Mount it in an enclosure, or at least fit the terminal cover.
- Use a fused, grounded IEC inlet or a grounded cord with strain relief.
- **Connect earth (⏚).**
- Never adjust the trim pot (`+V ADJ`, roughly 10.2–13.8 V) while touching the board. Leave it at 12 V; the bucks handle the 5 V conversion.

- **Pi rail:** the **5 A buck** is plenty; the Pi peaks around 3 A. Set it to **5.1–5.2 V** *at the Pi*, under load.
- **Display rail:** the **3 A buck**, set to 5.0 V. The display's worst case is about 2 A.
  - **USB-C pigtail (preferred):** keeps the Pi's input protection.
  - **GPIO pins 2/4 (5 V) and 6 (GND):** this **bypasses the Pi's polyfuse**, so put a fuse on that rail.
  - Use short, thick wires (20 AWG or heavier); voltage drop at 3 A adds up fast.
- **Grounds:** the Pi and display grounds end up joined through the HDMI and USB cables. That's fine, since both bucks share the PSU's negative. The **KVM signal stays isolated** by the optocoupler, even if the KVM also runs off this PSU.
- **Check before connecting:** set both buck outputs with a multimeter **before** plugging anything in. Bucks often ship at random settings.
- **Check after first boot:** `vcgencmd get_throttled` must return `throttled=0x0` under load (try `stress-ng --cpu 4` for a few minutes). Any undervoltage bit means you need to raise the voltage or use thicker wires.
- **Screen off:** done in software with DRM **DPMS** (Phase 0.6): the backlight goes fully dark and touch keeps working. **No relay.** A relay on the display's 5 V wouldn't work anyway: the board stays powered through the touch USB cable. The PWM backlight mod stays shelved.

## 1. Flash the OS

1. Install **Raspberry Pi Imager** on your PC.
2. Choose **Raspberry Pi 4**. On the OS step, Lite isn't in the top-level list: scroll down, open **Raspberry Pi OS (other)**, and pick **Raspberry Pi OS Lite (64-bit)**, the current release.
3. In the **Customisation** step (Imager 2.x; older versions use the gear icon), set:
   - Hostname: `deskdash`. It will be reachable as `deskdash.local` over mDNS.
   - Username: `pi` (or your choice), with a password
   - Wi-Fi SSID and password, and your Wi-Fi country (skip these if using Ethernet)
   - Locale and **time zone** (you can change this later from the web admin site)
   - **Enable SSH** with public-key auth, pasting your PC's `~/.ssh/id_ed25519.pub`
4. Flash the card, insert it, and boot. SSH in: `ssh pi@deskdash.local`

## 2. Base system

```bash
sudo apt update && sudo apt full-upgrade -y
sudo apt install -y \
  libgbm1 libegl1 libgles2 libdrm2 libinput10 libudev1 \
  libfontconfig1 fonts-dejavu-core libicu-dev \
  libinput-tools evtest \
  rsync
sudo reboot
```

- `libgbm`, `libegl`, and `libgles2` are needed by Avalonia's DRM/EGL renderer.
- `libinput` handles touch input.
- `fontconfig` and the fonts are a fallback; the app also embeds its own fonts.
- `libicu` is needed by .NET for time zones and culture data. `libicu-dev` pulls in the versioned runtime package (`libicu72`, `libicu76`, …). `deploy/pi/setup.sh` installs only the runtime package.
- `libinput-tools` and `evtest` are only for diagnostics.
- Also install `gpiod` (`sudo apt install -y gpiod`) to test the KVM control by hand.

**Wi-Fi tuning (the Pi is on Wi-Fi):** turn off Wi-Fi power saving. Otherwise incoming agent reports can stall for hundreds of milliseconds, and the connection may drop:

```bash
nmcli -t -f NAME,TYPE connection show            # find the Wi-Fi connection: the name is the part BEFORE ":802-11-wireless"
sudo nmcli connection modify "<wifi-name>" 802-11-wireless.powersave 2   # 2 = disable
sudo nmcli connection up "<wifi-name>"
iw dev wlan0 get power_save                       # expect: Power save: off
```

Also give the Pi a **DHCP reservation** on your router. The agents use its IP address.

## 3. Display configuration

Edit `/boot/firmware/config.txt`. Keep the default `dtoverlay=vc4-kms-v3d`, and **append** the following. These timings come from Waveshare's wiki for this panel:

```ini
# --- Waveshare 11.9" HDMI LCD (320x1480) ---
hdmi_force_hotplug=1
max_framebuffer_height=1480
hdmi_group=2
hdmi_mode=87
hdmi_timings=320 0 80 16 32 1480 0 16 4 12 0 0 0 60 0 42000000 3
disable_splash=1
```

Edit `/boot/firmware/cmdline.txt`. It is a **single line**. Add the following at the **start** of that line:

```
video=HDMI-A-1:320x1480,rotate=90
```

> **Finding (Phase 0, 2026-11-24): no `M`, no refresh rate.** The panel's EDID reports its native mode as **320x1480 @ 57.68 Hz** (59.4 MHz pixel clock; h 320/100/32/230, v 1480/10/10/10). `video=…320x1480M@60` didn't match that refresh rate, so the kernel built its own CVT mode (59.99 Hz, vertical back porch 41 instead of 10). The result was a landscape console with a smeared, cut-off band along the left edge (the start of each frame). Leaving out the refresh rate makes `video=` pick the EDID mode. Under KMS the `hdmi_*` lines in `config.txt` affect only the firmware stage. Check the modes with `kmsprint -m` (package `kms++-utils`): the EDID mode is flagged `P|D`, and a mode the kernel made up is flagged `U`.

Also append these to the end of the same line, for a clean, silent boot:

```
quiet loglevel=3 logo.nologo vt.global_cursor_default=0 consoleblank=0
```

Also change `console=tty1` to **`console=tty3`**, so kernel and boot messages go to a console the panel doesn't show, and disable cloud-init once the first boot has applied Imager's settings: `sudo touch /etc/cloud/cloud-init.disabled`. Otherwise cloud-init prints banners and network tables on every boot. Then run **`sudo sync`**: `/boot/firmware` is FAT, and an edit can be lost if the power is pulled soon after. `setup.sh` does all three.

> **About rotation:** `rotate=90` rotates the **text console** (fbcon) and sets a panel-orientation hint. A DRM app like ours draws to the raw 320×1480 framebuffer, so **the app must rotate its own output** (see [03-dashboard-app.md § Rotation](03-dashboard-app.md#rotation-and-touch-mapping)). Whether to use 90 or 270 depends on which way you mount the screen.

Reboot. The console text should appear in landscape.

## 4. Touch verification and rotation

```bash
sudo libinput list-devices        # find the Waveshare touch device; note its name
sudo libinput debug-events        # tap corners; note raw coordinates
```

**Result (Phase 0.5, 2026-11-24): option A, with no udev rule.** The touch device is `WaveShare WaveShare`, USB `0712:000a`. Leave the board's **Rotate Touch** setting at **factory** (portrait). Avalonia rotates touch along with its output (`Display:Rotation` = `270`), so if the board also rotates touch, it gets rotated twice and the axes swap. Each 4 s hold of Rotate Touch turns touch 90°, and the setting is stored on the board. If touch is rotated, keep holding until `libinput debug-events` gives top-left ≈ `5/99` and top-right ≈ `2/1` (as mounted, console landscape). Option B below is kept for reference only.

Touch rotation has two options:

- **Option A (chosen):** Avalonia rotates both its output and the touch input. No udev rule is needed.
- **Option B:** the app renders a rotated root visual, and libinput rotates the touch coordinates with a udev rule. Create `/etc/udev/rules.d/99-waveshare-touch.rules`:

  ```
  # 90° (use "0 1 0 -1 0 1" for 270°)
  ENV{ID_INPUT_TOUCHSCREEN}=="1", ENV{LIBINPUT_CALIBRATION_MATRIX}="0 -1 1 1 0 0"
  ```

  Then run `sudo udevadm control --reload && sudo udevadm trigger`, or reboot.

## 5. Service account and directories

```bash
sudo useradd --system --create-home --home-dir /var/lib/deskdashboard \
             --shell /usr/sbin/nologin \
             --groups video,render,input,gpio deskdashboard
sudo mkdir -p /opt/deskdashboard /etc/deskdashboard
sudo chown -R pi:pi /opt/deskdashboard           # deploy user can rsync here
sudo chown root:deskdashboard /etc/deskdashboard
sudo chmod 750 /etc/deskdashboard
```

- The `video` and `render` groups give access to `/dev/dri/*`. `input` gives access to `/dev/input/event*` (touch). `gpio` gives access to `/dev/gpiochip*` (KVM control and backlight).
- `/opt/deskdashboard` holds the app binaries.
- `/etc/deskdashboard` holds `appsettings.Production.json` and `secrets.env`.
- `/var/lib/deskdashboard` holds the app's state, such as the weather cache and last KVM state.

## 6. Install the app

From your Windows dev PC (see [06-deployment-and-operations.md](06-deployment-and-operations.md)):

```powershell
./deploy/scripts/deploy.ps1 -PiHost deskdash.local
```

This publishes a self-contained `linux-arm64` build, copies it to `/opt/deskdashboard` as a tarball over scp, installs the systemd unit and config the first time, and restarts the service.

## 7. Boot straight into the dashboard

`/etc/systemd/system/deskdashboard.service` (shipped in `deploy/pi/`):

```ini
[Unit]
Description=DeskDashboard
After=systemd-user-sessions.service
# Take over tty1 so nothing else draws on the screen
Conflicts=getty@tty1.service
After=getty@tty1.service

[Service]
Type=notify
User=deskdashboard
Group=deskdashboard
SupplementaryGroups=video render input gpio
WorkingDirectory=/opt/deskdashboard
EnvironmentFile=-/etc/deskdashboard/secrets.env
Environment=DOTNET_ENVIRONMENT=Production
Environment=DESKDASH_CONFIG_DIR=/etc/deskdashboard
ExecStart=/opt/deskdashboard/DeskDashboard.App --drm
Restart=always
RestartSec=3
TimeoutStopSec=15
# Phase 7: the app pings while its UI thread and renderer are alive; a hang restarts it
WatchdogSec=30
WatchdogSignal=SIGKILL
# Allow binding port 80 for the admin site without running as root
AmbientCapabilities=CAP_NET_BIND_SERVICE
TTYPath=/dev/tty1
StandardOutput=journal
StandardError=journal

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload
sudo systemctl disable getty@tty1.service      # no login prompt on the panel
sudo systemctl enable --now deskdashboard.service
```

The service intentionally does **not** wait for `network-online.target`. The UI comes up immediately, and network widgets fill in as the network appears.

**Polkit rule** for the admin site (time zone, reboot, shutdown) and the panel's Wi-Fi sheet (NetworkManager: scan, join, save; Phase 10): install `/etc/polkit-1/rules.d/50-deskdashboard.rules` from `deploy/pi/` (contents in [10-web-admin.md](10-web-admin.md)).

**First run:** open `http://<pi-ip>/` from any PC, set the admin password, then set the location, time zone, and KVM machines. On the Pi's screen, a long-press on the clock shows the admin URL and a QR code.

## 8. Time sync

The Pi 4 has **no real-time clock**, so the time is wrong until NTP syncs.

- Leave `systemd-timesyncd` enabled (it is by default).
- Confirm with `timedatectl` that `System clock synchronized: yes` and that the time zone is correct.
- The Clock widget shows a small "not synced" indicator until sync completes (see [04-widgets.md](04-widgets.md)).

## 9. Hardening and longevity (recommended)

- `sudo systemctl disable --now bluetooth hciuart` if you don't use Bluetooth.
- Keep the journal small: in `/etc/systemd/journald.conf`, set `SystemMaxUse=50M`.
- Consider `Storage=volatile` in journald to minimise SD writes. You will lose logs across reboots.
- ~~**Optional:** enable the read-only overlay filesystem~~ Dropped (2026-11-25, Phase 7 scope): every deploy would need reboots and settings need a writable place. Minimal writes and limited journald cover SD wear.
- Firewall, optional:

  ```bash
  sudo apt install -y ufw
  sudo ufw allow from 192.168.0.0/16 to any port 22,80 proto tcp
  sudo ufw enable
  ```

  Adjust the subnet to your LAN.

## 10. Troubleshooting

| Symptom | Check |
|---|---|
| Blank screen, green LED flashing on the panel | No HDMI signal. Check the cable is in HDMI0, check the `hdmi_timings`, and check `hdmi_force_hotplug=1`. |
| App crash loop | `journalctl -u deskdashboard -b -e` |
| "Permission denied /dev/dri/card*" | Is the service user in the `video` and `render` groups? |
| Touch offset or mirrored | Revisit step 4; check the calibration matrix and the app's rotation setting. |
| Wrong DRM card | On a Pi 4 with KMS, vc4 (HDMI) and v3d come up as `card0`/`card1` in either order, so use `/dev/dri/by-path/platform-gpu-card` (the default). `drmModeGetResources failed` means the path points at the v3d node. Set `Display:DrmCard` in config. |
| Screen doesn't turn off when the PCs sleep | Check `GET /api/v1/kvm/state` for each machine's power state. Check the backlight method in [09](09-kvm-control-hardware.md#screen-backlight-screen-power). |
| KVM doesn't switch from the dashboard | Test with `gpioset` by hand ([09](09-kvm-control-hardware.md)). Check the optocoupler's output polarity. Check the service user is in the `gpio` group. |
| Random reboots or lightning-bolt icon | Undervoltage: `vcgencmd get_throttled`. Raise the Pi buck converter to 5.1–5.2 V, or use thicker wires. |
| Agent reports arrive late | Wi-Fi power save is still on (§2). |
