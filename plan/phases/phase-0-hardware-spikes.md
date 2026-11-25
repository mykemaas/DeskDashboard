# Phase 0: Hardware and Feasibility Spikes

**Status:** 🚧 In progress (started 2026-10-29) · **Roadmap:** [07-roadmap.md § Phase 0](../07-roadmap.md#phase-0-hardware-and-feasibility-spikes)

## Goal

Prove every risky hardware and platform assumption **before** building the real app. Phase 0 produces measurements, verified settings, and two throwaway spike programs. It produces no product code.

Every 🔬 *verify* marker in the plan gets answered here:

| Question | Answered in |
|---|---|
| Do the bucks hold 5.1 V under load without the Pi throttling? | 0.2 |
| Do the Waveshare timings work under KMS? | 0.4 |
| Can Avalonia render through DRM, rotated, with correctly mapped touch, as a non-root user? | 0.5 |
| Can the Pi turn the screen fully dark without fine soldering (DPMS, or a relay on the display 5 V)? Does touch still work while it is dark? | 0.6 |
| Does an optocoupler on GPIO17 toggle the KVM reliably? Is there a status line? | 0.7 |
| Which USB devices move when the KVM switches? | 0.8 |
| Do the PCs use Modern Standby, and do display-off events arrive? | 0.8 |

## Prerequisites

**Hardware:** Pi 4, microSD card, Waveshare 11.9" display, LRS-35-12, two buck converters (5 A and 3 A), fuse holders and fuses (2 A and 1.5 A), USB-C pigtail, micro-HDMI cable, USB cable for touch, 3.5 mm TRS cable, optocoupler(s), 330 Ω resistor, breadboard and jumpers.

**Tools:** multimeter, wire strippers, small screwdriver, a phone camera. *(Optional for 0.6 B: a 1-channel 5 V relay module with a 3.3 V-compatible input.)*

**On your Windows PC:**
- .NET 10 SDK
- Raspberry Pi Imager
- An SSH key (`ssh-keygen -t ed25519` if you don't have one)
- Git

## Task order

```mermaid
flowchart TD
    T1["0.1 Repo + spikes folder"] --> T5
    T2["0.2 Bench power"] --> T3["0.3 OS + base setup"]
    T3 --> T4["0.4 Display + touch bring-up"]
    T4 --> T5["0.5 Avalonia DRM spike"]
    T4 --> T6["0.6 Screen-off method"]
    T3 --> T7["0.7 KVM control interface"]
    T1 --> T8["0.8 USB + power discovery on PCs"]
    T5 & T6 & T7 & T8 --> T9["0.9 Record results, update docs"]
```

Tasks 0.7 and 0.8 don't need the display working. Do them whenever convenient, for example while waiting on parts.

---

## Tasks

### 0.1 Repository and spikes folder

**Why:** the spike code and plan docs should be under version control from the start.

**Steps**
- [x] `git init` in `c:\Git\DeskDashboard`. Add a `.gitignore` for .NET (`bin/`, `obj/`, `artifacts/`, `*.user`, `.vs/`). (2026-11-24)
- [x] Create `spikes/` at the repo root. (2026-11-24) Spikes are throwaway: they never ship and never get referenced by `src/`.
- [x] Create `hardware/` for photos, measurements, and wiring notes. (2026-10-29, `hardware/display/`)
- [x] First commit: the plan docs. (2026-11-24, pushed to the private repo `mykemaas/DeskDashboard` on GitHub)

**Done when:** the repo exists with `plan/`, `spikes/`, and `hardware/`.

---

### 0.2 Bench power

**Why:** a bad power rail corrupts SD cards and causes ghost bugs. Prove it before anything else gets connected.

⚠ **Mains safety:** the LRS-35-12 has exposed screw terminals.
- Do the mains wiring **unplugged**.
- Fit the terminal cover, or put the supply in an enclosure.
- **Connect earth (⏚)**, and give the cord strain relief.
- Never touch the board while it's powered.

**Steps**
- [x] Wire mains to L, N and ⏚. Check the LRS-35-12's output with nothing attached (expect about 12.0 V).
- [x] Wire 12 V → 2 A fuse → **Buck 1 (5 A)**, and 12 V → 1.5 A fuse → **Buck 2 (3 A)**.
- [x] With **no load attached**, adjust Buck 1 to **5.15 V** and Buck 2 to **5.00 V**.
- [x] Check the USB-C pigtail polarity with the meter (VBUS +, GND −) before plugging it into the Pi.
- [x] Connect the Pi (no display yet), boot any OS image, and measure 5 V at GPIO pins 2/4 against pin 6 **under load**.
- [x] Connect the display to Buck 2 and check that it powers up (expect the backlight on and "no signal").

**Record** (in [Results § Power](#power)): voltages unloaded and under load, the measurement point, and any buck heating after 10 minutes.

**Done when:** the Pi measures ≥ 5.05 V at the GPIO header under load, and nothing gets hot. The final throttling check happens in 0.3, once the OS is installed.

---

### 0.3 OS and base setup

**Why:** a clean, reproducible base. These steps become `deploy/pi/setup.sh` in Phase 1.

**Steps**: follow [02 §1–2](../02-raspberry-pi-setup.md#1-flash-the-os):
- [x] Flash **Raspberry Pi OS Lite (64-bit)** with Imager: hostname `deskdash`, user, SSH key, Wi-Fi, locale, time zone.
- [ ] Boot, SSH in, `sudo apt update && sudo apt full-upgrade -y`
- [ ] Install the packages from [02 §2](../02-raspberry-pi-setup.md#2-base-system), plus `gpiod` and `stress-ng`.
- [x] Record the OS release (`cat /etc/os-release`), the kernel (`uname -a`), and the libgpiod version (`gpioset --version`).
- [x] **Wi-Fi power save off** with `nmcli`, then confirm with `iw dev wlan0 get power_save`.
- [x] **DHCP reservation** for the Pi on your router. Record the IP.
- [x] **Throttling check:** run `stress-ng --cpu 4 --timeout 300s` and then `vcgencmd get_throttled`. It must return `throttled=0x0`. Also run `vcgencmd measure_temp`. (2026-11-24: no under-voltage; soft temperature limit reached at 83–84 °C. **Accepted**: see R27)
- [x] Ping latency from your PC over Wi-Fi: `ping -n 50 <pi-ip>`. Record the average and maximum.

**Done when:** you can SSH in by IP, the throttle check shows `0x0`, and Wi-Fi power save is off.

---

### 0.4 Display and touch bring-up

**Why:** the panel's unusual 320×1480 mode must come up under KMS before any app work.

**Steps**: follow [02 §3–4](../02-raspberry-pi-setup.md#3-display-configuration--verify):
- [x] Connect the HDMI to **HDMI0**, and the touch USB to the Pi.
- [x] Append the Waveshare block to `/boot/firmware/config.txt`, and add `video=HDMI-A-1:320x1480,rotate=90` to `cmdline.txt`. (Not `M@60`: see the finding in [02 §3](../02-raspberry-pi-setup.md#3-display-configuration--verify).)
- [x] Reboot. The console should appear **landscape and readable**.
  - If it's upside down, use `rotate=270`.
  - Decide which way the panel will be mounted, and record the final value.
- [x] `ls -l /dev/dri/`, and use `cat /sys/class/drm/card*-HDMI-A-1/status` to find **which card has HDMI-A-1**. Expect `card1`.
- [x] `sudo libinput list-devices`: record the touch device's name, vendor and product IDs, and capabilities.
- [x] `sudo libinput debug-events --device /dev/input/eventN`: tap each of the four corners, as the panel is mounted. Record the raw coordinates.
- [x] **Rotate Touch button** (on the back of the board): hold it, then repeat the corner taps. Each hold should turn the touch direction one step. Power-cycle the display and check **whether the setting persists**. If it does, the board can match touch to `rotate=90` itself, and strategy B wouldn't need a udev calibration matrix.
- [x] **ON/OFF button:** note what a short press does (backlight off?) and what a long press does (the wiki says brightness). Also note whether the state survives a power cycle.

**Record:** [Results § Display and touch](#display-and-touch).

**Done when:** you have a stable landscape console, a known DRM card, and a known touch device with raw coordinates for each corner.

---

### 0.5 Avalonia DRM spike (`spikes/AvaloniaDrmHello`)

**Why:** the whole UI depends on Avalonia rendering through DRM with rotation and correct touch ([R1](../08-risks-and-open-questions.md)).

**What to build** (one small Avalonia app, about 200 lines):
- **Command-line options:**
  - `--drm`
  - `--card /dev/dri/cardN`
  - `--rotation 0|90|180|270`
  - `--strategy backend|root`
- **Startup:** `--drm` uses `StartLinuxDrm(args, card, scaling: 1.0, …)`. Without it, the app starts as a 1480×320 desktop window, for testing on Windows.
- **Strategy `backend`:** pass the rotation through Avalonia's DRM/framebuffer output options.
  - First, find the property in the Avalonia version you're using. Look at `DrmOutputOptions` or `LinuxFramebufferPlatformOptions` for an orientation or rotation member.
  - Record the exact API. If none exists, note that, and use strategy B.
- **Strategy `root`:** a root `LayoutTransformControl` with a `RotateTransform`, hosting a 1480×320 surface.
- **Test screen:**
  - **Four corner buttons** (TL, TR, BL, BR, 120×120 each) that flash when tapped.
  - A **crosshair and a coordinate label** at the last touch point, plus a short **drag trail**.
  - An **info line**: resolution, rotation, strategy, time to first frame, and a frame counter.
  - A **Quit** button, because there's no keyboard.
- **Startup timing:** log the elapsed time from `Main` to the first rendered frame (`TopLevel.RequestAnimationFrame`) to the console.

**Steps**
- [x] Pin the Avalonia packages to the latest stable version (11.x, or 12 if it has been released and its DRM backend is confirmed). Record the version. **12.1.6** (2026-11-24; 12.2.0 was a day old, so not used yet). Pinned for the whole repo in `Directory.Packages.props`.
- [x] Run it on Windows (desktop mode) to sanity-check the layout. (2026-11-24: renders 1480×320, first frame 478 ms on the dev PC.) The spike is in [spikes/AvaloniaDrmHello](../../spikes/AvaloniaDrmHello/README.md), and `dotnet publish` for `linux-arm64` succeeds.
- [x] Publish:

  ```
  dotnet publish spikes/AvaloniaDrmHello -c Release -r linux-arm64 --self-contained -p:PublishReadyToRun=true -o artifacts/spike-drm
  ```

- [x] Copy it over: `scp -r artifacts/spike-drm pi@<ip>:~/spike-drm`
- [x] **Run as the pi user first:** `~/spike-drm/AvaloniaDrmHello --drm --card /dev/dri/card1 --rotation 90 --strategy backend` (90 was upside down; **270** is right)
- [x] **Strategy A (backend):** does it render landscape? Do all four corner taps hit the right buttons? Does the drag trail follow your finger, without mirroring or swapped axes?
- [ ] ~~**Strategy B (root),** if A fails~~ (not needed: A works) or isn't available. Add the udev calibration-matrix rule from [02 §4](../02-raspberry-pi-setup.md#4-touch-verification-and-rotation--verify), reboot, and repeat the tests.
- [x] **Run as a non-root service-style user.** Create the `deskdashboard` user from [02 §5](../02-raspberry-pi-setup.md#5-service-account-and-directories), then run `sudo -u deskdashboard ~/spike-drm/...` (copy the spike somewhere that user can read). Confirm there are no permission errors on `/dev/dri` or `/dev/input`.
- [x] **Performance:**
  - Idle CPU: `top -p $(pgrep AvaloniaDrm)` for 60 s with nothing moving.
  - Memory: `ps -o rss= -p <pid>`.
  - Startup: the time to first frame.
  - Smoothness while dragging, by eye.
- [x] **Exit and restart cleanly** five times in a row. Check that the console comes back and that DRM releases properly.

**Record:** [Results § Avalonia DRM](#avalonia-drm).

**Done when:** one strategy gives correct rendering and touch as a non-root user. Targets: idle CPU < 5%, RSS < 150 MB, first frame < 5 s.

**If both strategies fail:** try the fallback from R1: `cage` (a Wayland kiosk) with Avalonia on X11 or Xwayland, and `wlr-randr --transform 90`. Record the outcome, and stop to rethink before Phase 1.

---

### 0.6 Screen-off method (no fine soldering)

**Why:** the screen has to go dark when both PCs are asleep ([09 § Screen backlight](../09-kvm-control-hardware.md#screen-backlight-screen-power)).

**Change (2026-10-29):** the PWM backlight mod is **shelved**. The parts are too small to solder comfortably by hand (0603 resistors and SOT23-6 legs). The board investigation is kept under [Notes § PWM mod (shelved)](#pwm-mod-shelved), in case it's ever done with help or better tools. Below are no-solder methods, tested in order. **Stop at the first one that works.**

**Do 0.4 first.**

#### A. Stop the HDMI signal (DPMS): no hardware at all

Many HDMI panels turn their backlight off when the signal goes away. The status LED flashes green for "no signal".

- [ ] ~~**Quick test:**~~ (skipped: the cable couldn't be unplugged; the software test covers it) with the console showing, **unplug the HDMI cable**. Does the backlight go fully dark? If so, after how long? Plug it back in. How long until the picture returns, and is it correct?
- [x] **Software test:** `sudo sh -c 'echo 4 > /sys/class/graphics/fb0/blank'` (powerdown) blanks the screen; `echo 0` restores it. Does the backlight go dark the same way as when unplugged, or does it only show black?
- [x] While it's dark, run `sudo libinput debug-events` and tap: **does touch still report?** Tap-to-wake needs this.
- [x] If A works: add a **"DPMS off 10 s"** button to the 0.5 spike that sets the DRM connector's `DPMS` property from inside the Avalonia process (P/Invoke `drmModeConnectorSetProperty`), and confirm that Avalonia keeps rendering correctly afterwards.

#### B. Switch the display's 5 V with a relay module: screw terminals only

The display's power comes from buck #2, so cut that feed with a relay.

- **Part:** a 1-channel 5 V relay module with an optocoupled input and a **high/low trigger jumper** (one that works with a 3.3 V input). It has screw terminals, so there's nothing to solder.
- **Wiring:**
  - buck #2 **+5 V → COM**, and **NC → display +5 V**
  - module VCC → Pi 5 V (pin 2), GND → Pi GND, IN → **GPIO22 (pin 15)**
  - Using NC means the display is **on whenever the relay is idle** (during boot, or if the app has crashed). This is fail-safe. The app energises the relay to turn the screen off.
- [ ] ~~`gpioset` GPIO22 on, then off. Does the display cut out and come back? **Time to picture** after power returns, with HDMI already active?~~ (B not needed)
- [ ] ~~**Back-powering check:** with the relay off, is anything still lit (the status LED, a faint backlight)? The board may partly power itself through the HDMI 5 V pin or the touch USB. Measure the voltage on the display's 5 V input while it's switched off.~~ (B not needed)
- [ ] ~~**Touch while off:** does `libinput debug-events` still see taps? (The touch chip may be powered by the touch USB from the Pi.) If touch dies, tap-to-wake has to come from elsewhere: the KVM widget wakes it when a PC wakes up, and a tap does nothing.~~ (B not needed)
- [ ] ~~Ten off/on cycles: the picture comes back correct every time, and the Pi logs no USB or HDMI errors (`dmesg`).~~ (B not needed)

#### C. Last resorts

- **Optocoupler across the ON/OFF button:** this still means soldering two wires to the button's legs. They're bigger than the resistors, but still small. It's a toggle with no state feedback, so it's not recommended.
- **Black overlay:** the app draws black and the backlight stays on. This always works, but it isn't a real screen-off. It's the development and fallback mode.

**Dimming without the mod:** set a comfortable brightness once with a long press on ON/OFF. Night mode becomes a darker palette in software (Phase 6).

**Record:** [Results § Screen off](#screen-off).

**Done when:** one method turns the screen fully dark and back on from the Pi, reliably, and you know whether touch still works while it's dark.

---

### 0.7 KVM control interface

**Why:** the Pi must be able to "press" the KVM's external button ([09](../09-kvm-control-hardware.md)).

**Steps**: identify the conductors
- [ ] ~~**Map the cable:** with the TRS plug *not* inserted, use continuity mode to match each wire colour to **T**, **R** and **S**.~~ (skipped: found the button pair by shorting red–black directly; not needed)
- [ ] ~~**Map the original button:** probe the supplied external-controller plug while pressing and releasing the button. Which pair does it short?~~ (skipped: found the button pair by shorting red–black directly; not needed)
- [x] **Measure with the KVM powered,** your TRS cable plugged into the Control port, and nothing else connected. Measure the DC voltage across T–S, R–S and T–R. (red–black: +3 V)
- [x] **Look for a status line:** switch PCs with the front button and measure again. Does any conductor's voltage change with the selected PC?
- [ ] ~~**Measure the short-circuit current:** with the meter on mA, briefly bridge the button pair through the meter. The switch should toggle, and you'll know the current the optocoupler must sink.~~ (skipped: found the button pair by shorting red–black directly; not needed)

Then wire and test the optocoupler. With the Pi **off**, wire it per [09 § Interface circuit](../09-kvm-control-hardware.md#interface-circuit-parts-purchased-35-mm-trs-cable--optocoupler): GPIO17 → 330 Ω → LED anode, cathode → GND, collector → the higher-voltage contact, emitter → the lower one.

- [x] Check the KVM's **front button still works**, with the opto idle.
- [x] Pulse it by hand. Use `gpioset --version` to see which syntax applies:

  ```bash
  # libgpiod v2:
  gpioset -t 200ms,0 -c gpiochip0 17=1
  # libgpiod v1:
  gpioset --mode=time --usec=200000 gpiochip0 17=1
  ```

- [x] **Reliability:** 20 pulses, 2 s apart. Each must toggle exactly once. Then try pulse lengths of 50, 100, 200 and 500 ms, and find the shortest reliable one. Keep about 2× that as the default.
- [ ] ~~**If there's a status line:** wire opto #2 to GPIO27 ([09](../09-kvm-control-hardware.md)), then `gpioget -c gpiochip0 27` while on each port.~~ No status line.
- [ ] If the opto won't toggle the switch: re-check the polarity, then measure the voltage across the opto output while it's on (it should be under 0.4 V). Fall back to a photoMOS relay or a relay module.

**Record:** [Results § KVM control](#kvm-control). Also save a photo of the wiring to `hardware/kvm/`: [optocoupler-wiring.jpg](../../hardware/kvm/optocoupler-wiring.jpg) (2026-11-24).

**Done when:** 20 out of 20 pulses toggle correctly, and the status line's existence is known (yes or no).

---

### 0.8 USB and power discovery on the PCs (`spikes/UsbDiscover`)

**Why:** confirm the KVM's USB devices really disappear and reappear ([R3](../08-risks-and-open-questions.md)), and that display-off events arrive on these PCs ([R6](../08-risks-and-open-questions.md)). This spike becomes the agent's `list`, `discover` and detection code in Phase 3.

**What to build** (`net10.0-windows`, with `UseWindowsForms` for a hidden message window):
- **`UsbDiscover list`:** print every present USB device from WMI `Win32_PnPEntity` (`DeviceID LIKE 'USB\\VID_%'`): VID, PID, name, and DeviceID.
- **`UsbDiscover discover`:**
  1. Take a snapshot, then prompt "Switch the KVM to the *other* PC, then press Enter".
  2. Snapshot again and print the devices that **disappeared**.
  3. Prompt "Switch back, press Enter", and print the devices that **reappeared**.
  4. Write the result to `discover-<machine>.json`.
- **`UsbDiscover watch`:** a hidden window that logs, with timestamps:
  - `WM_DEVICECHANGE` arrivals and removals (`RegisterDeviceNotification`, USB device interface)
  - `PowerModeChanged` (Suspend, Resume)
  - `PBT_POWERSETTINGCHANGE` for `GUID_CONSOLE_DISPLAY_STATE` (off, on, dimmed)

  It logs to the console and to `watch-<machine>.log`.

**Steps** (on **Home**, then on **Work**)
- [x] `powercfg /a`: record whether **"Standby (S0 Low Power Idle)"** (Modern Standby) or S3 is available. **Home ✓** (S3). **Work ✓** (S0 Low Power Idle, Network Connected) (2026-11-24)
- [x] `UsbDiscover discover`: record the devices that move. Look for the **keyboard**, the **mouse**, and the **KVM's hub chip**. **Home ✓ Work ✓** (2026-11-24)
- [x] Repeat `discover` three times. Check that the same devices move every time, and that nothing *stays* on both PCs (which would mean emulation). **Home ✓ Work ✓** (2026-11-24)
- [x] `UsbDiscover watch`, then: **Home ✓ Work ✓** (2026-11-24)
  - [x] Switch the KVM away and back. Record the event latency and how many events arrive (this sets the debounce). **Home ✓** (2026-11-24). Work: not separately measured (same KVM and devices).
  - [x] Let the display time out (set the display timeout to 1 minute temporarily). Does `GUID_CONSOLE_DISPLAY_STATE = off` arrive? **Home ✓ Work ✓** (2026-11-24)
  - [x] Sleep the PC (Start → Sleep), then wake it. Which events arrive? With Modern Standby, does `Suspend` arrive at all? **Home ✓ Work ✓** (2026-11-24)
  - [x] Lock the PC (Win+L), and note whether the display-state events differ. **Home ✓ Work ✓** (2026-11-24)
- [x] **Choose the matchers:** keyboard and mouse VID/PIDs, the hub VID/PID, or both. Prefer the hub if it moves reliably. **Home ✓ Work ✓** (2026-11-24)

**Record:** [Results § USB and power discovery](#usb-and-power-discovery), and commit `discover-*.json` to `hardware/kvm/`.

**Done when:** a stable set of VID/PIDs moves with the KVM on both PCs, and you know which event reliably signals "asleep" on each PC.

---

### 0.9 Wrap-up

- [x] Fill in every Results table below.
- [x] Record the decisions in [Decisions made](#decisions-made), and copy them into the decisions log in [08](../08-risks-and-open-questions.md#decisions-log).
- [x] Update the docs listed in [Docs to update when done](#docs-to-update-when-done).
- [x] Mark Phase 0 ✅ in [README.md](README.md) and tick it in the roadmap.
- [x] Write the Phase 1 doc: already written early as [phase-1-skeleton-clock.md](phase-1-skeleton-clock.md).
- [x] Commit.

---

## Results

### Power

| Measurement | Value |
|---|---|
| LRS-35-12 output, unloaded | Not measured. The bucks were set before connecting, but the readings weren't recorded. No under-voltage under 5 min of full load (`get_throttled` bits 0/16 clear). |
| Buck 1, unloaded / at the Pi GPIO under `stress-ng` | Not measured. The bucks were set before connecting, but the readings weren't recorded. No under-voltage under 5 min of full load (`get_throttled` bits 0/16 clear). |
| Buck 2, unloaded / with display at full brightness | Not measured. The bucks were set before connecting, but the readings weren't recorded. No under-voltage under 5 min of full load (`get_throttled` bits 0/16 clear). |
| `vcgencmd get_throttled` after 5 min of stress | **`0xe0008`** (2026-11-24, `stress-ng --cpu 4` for 300 s, bare board): **no under-voltage** (bits 0/16 clear, so the power rail is fine), but the **soft temperature limit** was active (bit 3) and frequency capping/throttling occurred (bits 17–19). **Thermal, not power.** Needs a heatsink or fan before the throttle criterion passes (risk R27). **With stick-on heatsinks** (fresh boot, same test): **`0x80008`**, peak **83.2 °C**. The soft limit was still reached, but no frequency capping or throttling occurred (bits 17–18 clear). Heatsinks alone aren't enough for 5 min of 4-core stress in still air. |
| Peak SoC temperature under stress | **84.2 °C** bare (82.3 °C at the end; 56 °C idle). **83.2 °C with heatsinks** (51.6 °C idle) |
| Buck temperatures after 10 min (warm / hot?) | Not measured. The bucks were set before connecting, but the readings weren't recorded. No under-voltage under 5 min of full load (`get_throttled` bits 0/16 clear). |

### OS and network

| Item | Value |
|---|---|
| OS release / kernel | Raspberry Pi OS Lite 64-bit, **Debian 13 (trixie)**; kernel **6.18.60+rpt-rpi-v8** (2026-11-03); firmware 2026-09-14 |
| libgpiod version | **v2.2.1** (`gpioset -t 200ms,0 -c gpiochip0 17=1` syntax) |
| Pi IP (DHCP reservation) | **192.168.1.132** (a placeholder; the real address is reserved on the router), 2026-11-24 |
| Wi-Fi power save off? | **Yes**: `802-11-wireless.powersave = disable` on `netplan-wlan0-Example WiFi`; `/sbin/iw dev wlan0 get power_save` → off. (`iw` isn't on the user's PATH; use `/sbin/iw`.) |
| Ping from PC: average / maximum ms | **11 / 46 ms**, 1 of 50 lost (Home PC to the Pi over Wi-Fi, after the stress test) |

### Display and touch

| Item | Value |
|---|---|
| Waveshare config worked as-is? (changes, if any) | No. `video=HDMI-A-1:320x1480M@60` gave a smeared, cut-off edge. `video=HDMI-A-1:320x1480,rotate=90` (EDID mode 320x1480 @ 57.68 Hz) is clean. The `hdmi_*` lines don't matter under KMS. |
| Final `rotate=` value (mounting direction) | `90` (console landscape and readable; confirm once the panel is mounted) |
| DRM card with HDMI-A-1 | `card1` (`card1-HDMI-A-1`, `card1-HDMI-A-2`), which matches the `/dev/dri/card1` default in the app and the spike |
| Touch device name / VID:PID | `WaveShare WaveShare (USB 1-1.2)`, `0712:000a`, `/dev/input/event0`, capabilities: `touch`, size 512×293 mm (as reported), calibration: identity, seat0 |
| Raw touch at TL / TR / BL / BR (as mounted) | libinput %, x/y: TL `4.78/99.12`, TR `2.10/1.42`, BL `89.09/99.19`, BR `89.14/1.22`. Touch uses the panel's native portrait axes: landscape left→right = touch y 100→0, top→bottom = touch x 0→100. As a libinput matrix that's `0 -1 1 1 0 0` (landscape x = 1 − y, landscape y = x). (factory setting, before any Rotate Touch holds) |
| Rotate Touch button: works? persists across power cycle? setting used | One press: **no change**. The taps afterwards (TL `5.76/99.22`, TR `2.51/1.07`, BL `91.92/98.83`, BR `93.73/1.32`) map the same way as before. The short axis reached ~94 %, so the earlier 89 % was finger placement, not scaling. **A 4 s hold works**: it moves touch one 90° step. After one hold: TL `99.02/93.48`, TR `1.10/95.97`, BL `99.54/7.44`, BR `1.07/7.54`, i.e. the axes now run along landscape but upside down (matrix equivalent `-1 0 1 0 -1 1`). **Two more holds give upright landscape**: TL `0.76/3.42`, TR `98.68/3.39`, BL `0.41/93.92`, BR `97.95/95.05`. libinput's identity matrix then matches the rotated console, so no udev rule is needed if the setting persists. **Survives a reboot**: TL `0.51/6.05`, TR `98.71/2.51`, BL `0.81/90.80`, BR `98.36/95.34`. Unplugging only the display's 5 V input doesn't cut its power (see [Screen off](#screen-off), B: back-powering). If the reboot didn't cut all power, confirm after a full `poweroff` and unplugging the supply. In 0.5 it was put back to **factory (portrait)** with a 4th hold, because Avalonia rotates touch itself (see [Avalonia DRM](#avalonia-drm)). **Setting used: factory.** |
| ON/OFF button: short press / long press behaviour | Short press toggles the backlight off and on. Each long press changes brightness by one step. Not yet checked: whether either setting survives a full power cycle. |

### Avalonia DRM

| Item | Value |
|---|---|
| Avalonia version | **12.1.6** |
| Rotation API name (if any) | `DrmOutputOptions.Orientation` (`Avalonia.Platform.SurfaceOrientation`: `Rotation0/90/180/270`), passed through `StartLinuxDrm(args, card, connectorsForceProbe, options)`. Whether libinput touch follows the orientation is what the panel test decides. |
| Strategy A (backend): render OK? touch OK? | **Yes, both**, with `--rotation 270` and the board's Rotate Touch at **factory** (portrait). `--rotation 90` came out upside down: Avalonia's direction is the opposite of the console's `rotate=90`. Avalonia rotates touch along with the output, so when the board's touch was set to landscape (0.4) it got rotated twice and the axes swapped. With factory touch, all four corner buttons hit and the crosshair and trail follow the finger. |
| Strategy B (root + udev): render OK? touch OK? | Not tested. A works. |
| **Chosen strategy** | **A (backend)**, `Rotation` = 270, libinput identity matrix, no udev rule, Rotate Touch at factory. Set as the app default (`DisplayOptions`, both appsettings files). |
| Runs as `deskdashboard` user? | **Yes.** It's a system user with the groups `video,render,input,gpio`, run with `sudo -u`. No permission errors on `/dev/dri` or `/dev/input`, and touch works. |
| Idle CPU % / RSS MB / first frame s | **0.28 %** of one core over 60 s idle. **RSS 165 MB** (over the 150 MB target): Pss_File 104 MB (mapped ReadyToRun assemblies and Mesa), Pss_Anon only 44 MB, and the Pi had 1.5 GB available, so this is accepted. Recheck with the real app. First frame **2.8 s** on the first cold run, **0.88–0.94 s** warm. |
| Clean exit and restart ×5? | **Yes**: 5/5 restarts (SIGTERM) as `deskdashboard`, each new first frame 0.88 s, no errors. Quit returns to the text console. A second instance started while one runs fails with `drmModeSetCrtc failed` (EACCES): only one process can hold the display. |

### Screen off

| Item | Value |
|---|---|
| A: HDMI unplugged, backlight dark? Delay? | Not tested (cable couldn't be unplugged). The software tests below cover it. |
| A: `fb0/blank` = 4, backlight dark or only black? | **Backlight dark.** The connector's DPMS goes `Off`, and `echo 0` restores it. The console came back correctly. |
| A: touch works while dark? | **Yes**: 6 taps logged by `libinput debug-events` during a 30 s blank. |
| A: time to picture after the signal returns | Looked immediate (not measured). In the spike, a new frame was rendered right after DPMS on. |
| A: DRM DPMS from the Avalonia spike OK? | **Yes.** Avalonia has no DPMS API. The spike finds Avalonia's DRM master fd in `/proc/self/fd` and calls `drmModeConnectorSetProperty(fd, connector, "DPMS", 3/0)` ([Dpms.cs](../../spikes/AvaloniaDrmHello/Dpms.cs)). It woke on a 10 s timer and on a tap, and Avalonia kept rendering with no errors. The waking tap is also delivered to the UI, so the app must swallow it. |
| B: relay module part / trigger level | Not tested: A was chosen, and B would fail (back-powered via touch USB) |
| B: back-powering while off (LED lit? voltage on the 5 V input) | **Yes, fully.** With the display's 5 V input unplugged, the panel stays on, picture and all (seen in 0.4, 2026-11-24). Most likely it's fed by the Pi through the touch USB cable. The HDMI 5 V pin can't supply enough for the backlight. To confirm: unplug the 5 V input and the touch USB together. A relay on the 5 V input alone won't darken the screen. |
| B: touch works while off? | Not tested (see above) |
| B: time to picture after power returns; 10/10 cycles OK? | Not tested (see above) |
| **Chosen method** | **A: DRM DPMS off/on from inside the app**, with tap-to-wake (touch keeps working while dark). No relay, no soldering. B (relay) isn't needed, and the board is back-powered through the touch USB anyway. |
| Brightness set with long press on ON/OFF (level) | Left at the factory level so far. Set one once the panel is mounted. |

### KVM control

| Item | Value |
|---|---|
| Wire colours → T / R / S | Cable has **red, black, white** wires. Mapping to T/R/S not recorded (not needed). |
| Button shorts which pair | **Red–black**: shorting them switches the KVM. |
| Voltages T–S / R–S / T–R (port 1 selected) | Red to black **+3 V** (red is positive). Other pairs not measured. |
| Voltages T–S / R–S / T–R (port 2 selected) | Not measured. The status-line check (white to black on each port) found nothing. |
| Status line present? Which conductor? | **No.** White to black just floats (no steady voltage) on either port. The selection has to come from the agents (closed loop), not a status line. |
| Button short-circuit current | Not measured |
| Optocoupler part / module? | **Module**: "bestep" 1-channel PC817C isolation board (sold as LBTODH "3-5 V 12 V 24 V"). Input: INPUT+ / INPUT−, R1 = **1 kΩ** (measured 0.98 kΩ), red indicator LED. Output: VCC / OUT / GND, with R2 pull-up from VCC to OUT. Wiring: INPUT+ → GPIO17 (pin 11), INPUT− → GND (pin 9), OUT → KVM **red**, output GND → KVM **black**, **VCC unconnected**, white taped off. On 3.3 V the indicator LED lights brightly. |
| Opto output voltage when on | Not measured. On an ohmmeter (nothing else connected), OUT–GND reads OL when off and about 2.5 kΩ when on. That's enough to trigger the KVM. |
| 20/20 pulses OK? | **Yes, 20/20 at 200 ms, with presses ≥ 5 s apart.** Checked automatically from the dev PC: its HID keyboard/mouse count goes 6 → 3 when the KVM leaves it, and Windows notices 2.5–3.1 s after the pulse. A run with presses 2.3 s apart scored 10/20, either because the check came too early or because the KVM ignores presses during a switch. The app should keep presses ≥ 3 s apart and wait ≥ 5 s for confirmation. |
| Shortest reliable pulse / chosen default | 50 ms: 0/4. **100 ms: 4/4**, 200 ms: 20/20, 500 ms: 4/4. **Default 200 ms** (2× the shortest reliable). |

### USB and power discovery

| Item | Home | Work |
|---|---|---|
| Modern Standby (S0) or S3? | **S3** (+ hibernate); S0 Low Power Idle not supported (HOME-DESKTOP-PC) | Laptop (WORK-LAPTOP). **Modern Standby: "Standby (S0 Low Power Idle) Network Connected"**, + hibernate, Fast Startup; S3 not available. "Network Connected" means the network can stay up while it's "asleep", so the agent could keep heartbeating, which is why display off is the asleep signal. |
| Devices that move with the KVM (VID:PID, name) | **046D:C52B** Logitech Unifying receiver; **1A2C:4324** keyboard; the KVM hub (next row). The same 9 USB entries moved in 3/3 rounds ([discover-HOME-DESKTOP-PC.json](../../hardware/kvm/discover-HOME-DESKTOP-PC.json)). | **Same as Home**: 046D:C52B, 1A2C:4324 and the KVM hub, the same 9 USB entries in 3/3 rounds ([discover-WORK-LAPTOP.json](../../hardware/kvm/discover-WORK-LAPTOP.json)). The devices are plugged into the KVM, so they're the same on both PCs. |
| KVM hub VID:PID (if visible) | **05E3:0610** (Genesys USB 2 hub) + **05E3:0626** (USB 3 hub). The only Genesys hubs on this PC. Visible to WMI, but they don't raise `GUID_DEVINTERFACE_USB_DEVICE` notifications. | **05E3:0610** + **05E3:0626**, same as Home |
| Anything that stays on both PCs? | **No.** Nothing appeared only while away, and everything that left came back. No emulation. | **No** |
| Events per switch / time to settle | 2 USB-device notifications per switch (receiver + keyboard), 9–400 ms apart. Removal about 2.7 s after the press, arrival about 1.9–2.3 s after (mostly the KVM's own switch time). **Debounce about 1 s.** | Not measured separately (same KVM and devices as Home; `watch` wasn't running during the switches) |
| Display-off event arrives? | **Yes**: `CONSOLE_DISPLAY_STATE off` at the 1-minute timeout, `on` when woken | **Yes**, and the PC **locks itself** 0.1 s after display off (probably company policy) |
| Suspend event arrives? | **Yes**: `PowerModeChanged Suspend` + `WM_POWERBROADCAST suspend` (preceded by `SessionLock`), and `Resume` on wake. On resume, a non-KVM gamepad (2DC8:301C/310A) re-enumerates, so the agent must filter to the matchers. The KVM devices didn't churn. | **No.** Start → Sleep logged only display `off` + `SessionLock`, then `on` + `SessionUnlock` on wake ([watch-WORK-LAPTOP.log](../../hardware/kvm/watch-WORK-LAPTOP.log)). No Suspend/Resume and no USB events. |
| Lock changes display state? | **No**: Win+L only gives `SessionLock`/`SessionUnlock`; the display stays on | **No**: Win+L gives lock/unlock only |
| **Chosen matchers** | Present if **any** of `05E3:0610`, `046D:C52B`, `1A2C:4324` is present. Use device notifications on the receiver and keyboard as the trigger, debounce 1 s, then confirm with a WMI snapshot that includes the hub. "Asleep" = `Suspend`, or display `off`. | Same matchers as Home. **"Asleep" = display `off`** (the only signal on sleep). Also stop heartbeating on `SessionLock` + display off. |

## Decisions made

*(Filled in during the phase.)*

| Decision | Value | Reason |
|---|---|---|
| Rotation value and strategy | **270, strategy A (backend)**, touch board at factory | Avalonia's 90 is the opposite of the console's `rotate=90`; Avalonia rotates touch itself (0.5) |
| DRM card | `/dev/dri/card1` *(later: `/dev/dri/by-path/platform-gpu-card`, because card0/card1 swap between boots)* | HDMI-A-1 is on card1 (0.4) |
| Touch calibration matrix (if strategy B) | None (identity) | Strategy A (0.5) |
| Screen-off method (A DPMS, B relay, C fallback) | **A: DPMS from inside the app**, tap to wake | Backlight goes dark, touch keeps working; a relay wouldn't work (back-powered via touch USB) (0.6) |
| KVM pulse length | **200 ms**, presses ≥ 3 s apart | 100 ms is the shortest reliable; 2.3 s spacing was unreliable (0.7) |
| KVM status input (GPIO27) used? | **No** | The white wire floats; no status line (0.7) |
| USB matchers per PC | **Both PCs**: `05E3:0610`, `046D:C52B`, `1A2C:4324` (present if any is present) | The same devices hang off the KVM, and 3/3 stable rounds on each PC (0.8) |
| "Asleep" signal per PC | Home: `Suspend` (S3), plus display `off`. **Work: display `off` only** (laptop, Modern Standby S0 Network Connected: no Suspend event on Sleep) | 0.8 watch. Using display `off` on both keeps the agent uniform. |

## Notes and surprises

*(Anything unexpected, plus workarounds.)*

**2026-11-24: Avalonia 12 notes (from building the spike and the Phase 1 app)**

- Avalonia 12 is out; the plan's 11.x sketches still apply, with small API changes. `IsHoldingEnabled` and `IsHoldWithMouseEnabled` are now attached properties (`InputElement.SetIsHoldingEnabled(...)`), and `HoldingRoutedEventArgs` no longer carries a position. `Avalonia.Diagnostics` isn't published for 12.
- .NET needs **libicu** on the Pi for globalization (IANA time zones, culture data). The spike sets `InvariantGlobalization` so it runs on a bare Pi OS Lite; the app doesn't, and `deploy/pi/setup.sh` installs whichever `libicuNN` the release ships.

**2026-10-29: driver board observations** ([photo](../../hardware/display/driver-board-back.png))

| Item | What's on it | Relevance |
|---|---|---|
| Main chip | **Toshiba TC358779XBG**: HDMI to MIPI DSI/LVDS bridge | Supports the custom `hdmi_timings`, which this chip consumes |
| Touch controller | 48-pin QFP MCU next to the **Touch** micro-USB | The touch USB device, the source of the VID:PID in 0.4 |
| EEPROM | FT24C02A (2 Kbit) | Probably holds the EDID. It explains why the display may need `hdmi_force_hotplug`/custom timings anyway |
| Power micro-USB | Bottom left, with a 3-pad footprint labelled **Power** above it | The 3 A buck feeds this port. The 3 pads may allow a soldered connection instead of a micro-USB plug. **Continuity-test them against the USB 5 V and GND before using them.** |
| Unpopulated headers | 4-pin and 6-pin rows along the top edge | Purpose unknown (probably programming or debug). Not used, and nothing gets connected to them. |
| Buttons | **Rotate Touch**, **ON/OFF** | Tested in 0.4 |
| HP jack | 3.5 mm HDMI-audio out | Not used (option for future alert sounds) |
| Backlight driver | Left edge ([close-up](../../hardware/display/driver-board-closeup-backlight.png)): a 6-pin chip marked **`LPS`** (LowPower Semi, probably an LED boost driver), a **10 µH coil `100`**, a Schottky diode `SL`, a **`2R00` (2 Ω) current-sense resistor**, and small resistors `472` (4.7 kΩ), `20E` (EIA-96: 1.58 MΩ), `10E` (1.24 MΩ), `823` (82 kΩ) and `103` (10 kΩ). Chip marking `LPS`/`FtFs1` | The PWM-mod resistor is the one feeding the chip's EN/PWM pin. Find it by tracing (0.6). **Working hypothesis:** `472` is the series resistor from the MCU's dimming signal (remove it, and wire GPIO18 to its EN-side pad); `20E` is EN's pull-down (keep it, so the backlight stays off while GPIO18 is undriven). A `1AM` transistor (probably MMBT3904) lower right may be part of the MCU's dimming path |
| Silkscreen | Part outlines only, **no reference designators** (no `R12` style labels) | Identify the mod resistor by its position relative to the coil and chips |

### PWM mod (shelved)

Shelved on 2026-10-29: the parts are too small to hand-solder comfortably. The investigation is kept here in case the mod is done later, with help or better tools. It would add real dimming. Wire to **GPIO18 (pin 12)** and use `dtoverlay=pwm,pin=18,func=2`.

- [ ] *(shelved)* **Photograph** both sides of the display driver board, and save the photos to `hardware/display/`.
  - [x] Component side, whole board: [driver-board-back.png](../../hardware/display/driver-board-back.png) (2026-10-29)
  - [x] Close-up of the centre: [driver-board-closeup-center.png](../../hardware/display/driver-board-closeup-center.png) (2026-10-29). Sharp around the Toshiba chip; the left edge is soft.
  - [x] Close-up of the backlight driver: [driver-board-closeup-backlight.png](../../hardware/display/driver-board-closeup-backlight.png) (2026-10-29). Sharp enough. **The board has no `R…` reference labels**, so the resistor is identified by tracing the circuit (next step) rather than by label.
- [ ] *(shelved)* **Find the driver's EN/PWM pin and the resistor that feeds it** (no soldering yet):
  1. ~~Read the chip marking.~~ Done 2026-10-29 ([macro photo](../../hardware/display/backlight-driver-macro.png)): **`LPS` / `FtFs1`**. "Ft" is the device code; "Fs1" is year, week and batch. The exact part isn't confirmed, but it's a LowPower WLED boost driver in the same family as the LP3320, LP3323 and LP3302. **Provisional pinout** (LP3320-family SOT23-6): 1 LX, 2 GND, 3 FB, 4 **EN**, 5 NC/OVP, 6 VIN.
     - The text is upside down in the photo, so pin 1 is **top right**, next to the coil. Pins 1-2-3 run right to left along the top; 4-5-6 run left to right along the bottom.
     - So **EN is probably the bottom-left pin**, next to the `20E` and `472` resistors.
     - **Check the orientation:** with power off, pin 1 (LX) should beep to the coil, and pin 2 should beep to ground (the HDMI shell).
     - A 250 mV FB reference across `2R00` gives about 125 mA of LED current, which fits this family.
  2. With the display running, measure the DC voltage on that pin while you **long-press ON/OFF** to change the brightness. If the voltage moves with brightness, that's the dimming input: the touch MCU drives it with PWM, so a meter reads the average.
  3. With power off, use continuity mode from the EN pin to the pads of nearby resistors (`472`, `103`, `823`, `20E`). The resistor between the EN pin and the MCU or transistor side is the one the mod removes. Its **EN-side pad** is where GPIO18 goes.
  4. **Never touch `2R00`**: it's the LED current-sense resistor (2 Ω).
  - [ ] Other side, if the board can be taken off without stressing the panel's flex cables
- [ ] *(shelved)* Compare your board with the Waveshare wiki's "PWM dimming" photos. Identify **your board revision**, the **resistor to remove**, and the **pad**. The wiki marks these in its photos: a red box around the resistor, and a green pad (old revision) or yellow pad (new revision). These are annotation colours, not the component colours. **Caution:** the wiki's photos are labelled *7.9inch HDMI LCD*, so match by silkscreen reference and layout, not by position alone. If it's still unclear, ask Waveshare support (send them the photo) **before** desoldering anything.
- [ ] *(shelved)* Remove the resistor. Solder a thin wire from the pad to a Dupont lead, then connect it to **GPIO18, physical pin 12**.
- [ ] *(shelved)* Power up *before* configuring PWM. Note whether the backlight is **on, off, or flickering** while GPIO18 is undriven. This decides what you see during boot before the app starts.
- [ ] *(shelved)* Add `dtoverlay=pwm,pin=18,func=2` to `config.txt`, and reboot.
- [ ] *(shelved)* Sweep the duty cycle from the shell. On a Pi 4 with this overlay, the channel is `pwmchip0/pwm0`; check with `ls /sys/class/pwm/`.

  ```bash
  cd /sys/class/pwm/pwmchip0
  echo 0 | sudo tee export
  echo 1000000 | sudo tee pwm0/period          # 1 kHz
  for d in 0 100000 250000 500000 750000 1000000; do
    echo $d | sudo tee pwm0/duty_cycle; echo 1 | sudo tee pwm0/enable; sleep 3
  done
  ```

- [ ] *(shelved)* Note the **polarity**: does duty 0 mean dark, or full brightness?
- [ ] *(shelved)* Find the **lowest usable** duty (still readable at night).
- [ ] *(shelved)* Listen for **coil whine** and look for flicker, including through your phone camera. If you find either, retry at 20 kHz (`period=50000`) and at 25 kHz.
- [ ] *(shelved)* Measure the display rail current at 0%, 50% and 100%, if your meter can (useful for the power budget).


## Exit criteria

- [x] A rotated, touch-correct Avalonia window on the panel, running as a non-root user
- [x] GPIO17 toggles the KVM 20/20 times
- [x] A known set of USB IDs tracks the KVM selection on both PCs
- [x] The Pi can turn the screen fully dark and back on (method from 0.6), and tap-to-wake works or a workaround is chosen
- [x] An "asleep" signal is identified for each PC
- [x] ~~Throttle check `0x0` under load~~ **Accepted deviation** (2026-11-24): no under-voltage; the 4-core stress test reaches the 80 °C soft limit even with heatsinks. The dashboard's real load is about 0.3 % CPU, so this was accepted rather than adding a fan (R27).

## Docs to update when done

| Doc | What changes |
|---|---|
| [02-raspberry-pi-setup.md](../02-raspberry-pi-setup.md) | Verified config.txt/cmdline.txt, rotation, DRM card, the touch rule (or its removal), the screen-off wiring (relay on GPIO22, if used), buck voltages; remove 🔬 markers |
| [03-dashboard-app.md](../03-dashboard-app.md) | The chosen rotation strategy and exact Avalonia API, and the measured performance |
| [05-kvm-agent.md](../05-kvm-agent.md) | Real VID/PIDs in the config example, debounce value, which power and display events to rely on |
| [09-kvm-control-hardware.md](../09-kvm-control-hardware.md) | Real T/R/S mapping, polarity, pulse length, status line yes or no, the chosen screen-off method, a wiring photo link |
| [04-widgets.md](../04-widgets.md) | Screen-power defaults, if the measurements suggest changes |
| [08-risks-and-open-questions.md](../08-risks-and-open-questions.md) | Close or adjust R1–R3, R6, R7, R10 and R12; add new risks; log the decisions |
| [07-roadmap.md](../07-roadmap.md) | Tick the Phase 0 items |
| [README.md](../README.md) | Add `spikes/` and `hardware/` to the repo layout |
