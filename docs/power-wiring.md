# Power wiring

One 12 V supply feeds two buck converters: one for the Pi, one for the display. The KVM stays on its own adapter.

Background and the power budget: [plan/02-raspberry-pi-setup.md § Power](../plan/02-raspberry-pi-setup.md#power-mean-well-lrs-35-12--buck-converters) and [phase 0 § 0.2](../plan/phases/phase-0-hardware-spikes.md#02-bench-power).

## Safety first

> ⚠ **The Mean Well LRS-35-12 has exposed screw terminals at mains voltage (L, N, ⏚).** Mains can kill.
>
> - Do all mains wiring with the cord **unplugged**.
> - Fit the terminal cover, or mount the supply in an enclosure.
> - Use a fused, earthed IEC inlet, or an earthed cord with strain relief.
> - **Connect earth (⏚).**
> - Never touch the board while it's powered. Don't adjust the `+V ADJ` trim pot with power on; leave it at 12 V. The bucks do the 5 V conversion.
>
> If you're not confident wiring mains, have someone qualified do that part.

## Parts

| Part | Notes |
|---|---|
| Mean Well **LRS-35-12** | 12 V, 3 A, 36 W, enclosed, screw terminals |
| Buck converter 1, **5 A** | Feeds the Pi |
| Buck converter 2, **3 A** | Feeds the display |
| Inline fuse holders, **2 A** and **1.5 A** | On the 12 V feed to each buck |
| USB-C pigtail | Buck 1 to the Pi |
| Cable to the display's **Power** port | Buck 2 to the display |
| Wire, 20 AWG or heavier | Keep the 5 V runs short |

## Wiring

```mermaid
flowchart LR
    Mains["Mains AC<br/>L / N / earth"] --> PSU["Mean Well LRS-35-12<br/>12 V, 3 A"]
    PSU -->|"12 V via 2 A fuse"| B1["Buck 1 (5 A)<br/>5.1–5.2 V"]
    PSU -->|"12 V via 1.5 A fuse"| B2["Buck 2 (3 A)<br/>5.0 V"]
    B1 -->|"USB-C pigtail"| Pi["Raspberry Pi 4"]
    B2 -->|"Power port"| LCD["Waveshare display"]
    Pi -->|"HDMI0"| LCD
    LCD -->|"USB touch"| Pi
    Adapter["KVM's own 12 V adapter"] --> KVM["KVM switch"]
```

- **Pi rail:** prefer the **USB-C pigtail**; it keeps the Pi's input protection. Feeding 5 V into GPIO pins 2/4 (5 V) and 6 (GND) also works, but it bypasses the Pi's polyfuse, so that rail then needs its own fuse.
- **Grounds:** the Pi and display grounds join through the HDMI and USB cables. That's fine, because both bucks share the supply's negative. The KVM's signal is isolated by the optocoupler ([kvm-interface.md](kvm-interface.md)).
- **Keep the KVM on its own adapter.** Its USB 3.0 hub powers your peripherals, which could push the total past 36 W. Measure it before ever moving it onto this supply.
- **No relay for the display.** The screen is turned off in software (DPMS). A relay on the display's 5 V wouldn't work anyway: the display board stays powered through the touch USB cable.

## Steps

1. With the cord unplugged, wire mains to **L**, **N** and **⏚** on the LRS-35-12. Fit the cover.
2. Wire **+V → 2 A fuse → buck 1 input**, and **+V → 1.5 A fuse → buck 2 input**. Both bucks' input negatives go to **−V**.
3. Plug in the supply with **nothing connected to the bucks' outputs**. Check the supply's output is about 12 V.
4. With a multimeter on each buck's output, and still no load, set:
   - **Buck 1 to 5.15 V** (the target is 5.1–5.2 V at the Pi under load)
   - **Buck 2 to 5.00 V**

   Bucks often ship set to something random, so never skip this.
5. Unplug. Check the USB-C pigtail's polarity with the meter (VBUS positive, GND negative) before it goes near the Pi.
6. Connect the Pi to buck 1, boot it, and measure 5 V between GPIO pin 2 or 4 and pin 6 **under load**. Aim for 5.05 V or more; raise buck 1 slightly if it's lower.
7. Connect the display to buck 2. Its backlight should come on (with "no signal" until the Pi drives HDMI).
8. After ten minutes, feel the bucks. Warm is fine; too hot to touch is not.

## Check the Pi isn't under-volted

After the OS is installed ([pi-setup.md](pi-setup.md)), run a stress test and read the throttle flags:

```bash
sudo apt install -y stress-ng
stress-ng --cpu 4 --timeout 300s
vcgencmd get_throttled
vcgencmd measure_temp
```

`throttled=0x0` is perfect. Otherwise, look at the **under-voltage bits**, which are what this wiring controls:

| Bit | Mask | Means |
|---|---|---|
| 0 | `0x1` | Under-voltage **now** |
| 16 | `0x10000` | Under-voltage **has occurred** since boot |

If either is set, raise buck 1 a little (staying within 5.1–5.2 V at the Pi) or use shorter, thicker wire.

Other bits are about temperature, not power. On this build, 5 minutes of 4-core stress with stick-on heatsinks gave `0x80008`: the soft temperature limit was reached (bits 3 and 19), but there was no under-voltage. That was accepted ([risk R27](../plan/08-risks-and-open-questions.md)).

Day to day, the dashboard watches this for you: a badge appears on the clock card if the Pi is under-volted, throttling or at 80 °C or more, and the admin **Status** page shows the flags.
