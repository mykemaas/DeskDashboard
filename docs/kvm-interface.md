# KVM interface

The KVM switch has no network or serial control, only a **Control** port for an external push button. The Pi "presses" that button through an optocoupler on GPIO17. The button **toggles** between the two PCs, so the Pi learns which PC is selected from the agents ([agent-install.md](agent-install.md)), not from the switch.

Background, the investigation and the fallbacks: [plan/09-kvm-control-hardware.md](../plan/09-kvm-control-hardware.md) and [phase 0 § 0.7](../plan/phases/phase-0-hardware-spikes.md#07-kvm-control-interface). Wiring photo: [hardware/kvm/optocoupler-wiring.jpg](../hardware/kvm/optocoupler-wiring.jpg).

## Parts

- A **3.5 mm TRS plug with bare wires** (red, black, white), into the KVM's **Control** port
- A **1-channel PC817C optocoupler module**: input side `INPUT+` / `INPUT−` with a 1 kΩ resistor on the board; output side `VCC` / `OUT` / `GND`
- Dupont jumpers

With a module that has its own input resistor, no extra resistor is needed. (A bare PC817 needs a 330 Ω resistor in series with its LED; see [plan/09](../plan/09-kvm-control-hardware.md#interface-circuit-parts-purchased-35-mm-trs-cable--optocoupler).)

## The cable

Measured on this KVM with the cable plugged in and the KVM powered:

| Wire | Role |
|---|---|
| **Red** | Button contact, **+3 V** relative to black |
| **Black** | Button contact, KVM ground |
| White | Not used. It floats on both ports, so there is **no status line** to read the selected PC. |

Shorting red to black toggles the KVM once.

## Wiring

Do this with the Pi powered off.

```mermaid
flowchart LR
    subgraph Pi["Raspberry Pi 4"]
        G17["GPIO17 (pin 11)"]
        GND["GND (e.g. pin 9)"]
    end
    subgraph Opto["PC817C module"]
        INP["INPUT+"]
        INN["INPUT−"]
        OUT["OUT"]
        OG["GND (output side)"]
        VCC["VCC: not connected"]
    end
    subgraph KVM["KVM Control port (3.5 mm)"]
        RED["Red (+3 V)"]
        BLK["Black (ground)"]
    end
    G17 --> INP
    INN --> GND
    OUT --> RED
    OG --> BLK
```

| From | To |
|---|---|
| Module `INPUT+` | Pi **GPIO17**, physical pin 11 |
| Module `INPUT−` | Pi **GND** (pin 9 is next to it) |
| Module `OUT` | Cable **red** |
| Module output `GND` | Cable **black** |
| Module `VCC` | **Nothing** |

Polarity matters on the output side: the transistor only conducts one way, so red (the positive contact) goes to `OUT` and black to `GND`. The Pi and the KVM never share a ground; that's the point of the optocoupler.

## Test it by hand

1. Plug the 3.5 mm plug into the KVM's **Control** port. Check the KVM's own front button still switches PCs with the Pi idle.
2. The dashboard holds GPIO17 while it runs, so stop it first:

   ```bash
   sudo systemctl stop deskdashboard
   ```

3. Pulse GPIO17 high for 200 ms. Pi OS trixie ships libgpiod v2 (check with `gpioset --version`):

   ```bash
   gpioset -t 200ms,0 -c gpiochip0 17=1
   ```

   On an older OS with libgpiod v1 the syntax is `gpioset --mode=time --usec=200000 gpiochip0 17=1`.

4. Each pulse must toggle the KVM **exactly once**. Leave at least 3 s between pulses; presses 2.3 s apart were unreliable.
5. Start the dashboard again: `sudo systemctl start deskdashboard`.

Measured on this hardware: 200 ms pulses toggled 20 out of 20 times; 100 ms is the shortest pulse that worked reliably.

If it doesn't toggle: check red and black aren't swapped, and that the service user is in the `gpio` group (`groups deskdashboard`). The fallback parts (a photoMOS relay such as AQY212EH, which works in either polarity) are in [plan/09](../plan/09-kvm-control-hardware.md#interface-circuit-parts-purchased-35-mm-trs-cable--optocoupler).

## How the dashboard uses it

When you tap Home or Work on the panel, the Pi pulses GPIO17 and waits for the agents to confirm the switch: the target PC reports its keyboard and mouse present, or the previous PC reports them gone. If nothing confirms it, the panel shows the switch as unconfirmed and stops pressing. If the wrong PC is confirmed (the state was unknown), it presses once more.

The settings, in the `Kvm:Switch` section (defaults shipped in [appsettings.json](../src/DeskDashboard.App/appsettings.json)):

| Setting | Default | Meaning |
|---|---|---|
| `GpioPin` | `17` | BCM GPIO number |
| `PulseMilliseconds` | `200` | How long one "press" lasts |
| `LockoutMilliseconds` | `3000` | Minimum gap between presses |
| `ConfirmSeconds` | `8` | How long to wait for an agent to confirm |
| `MaxPulses` | `2` | Presses per request, at most |

Which PC is on which KVM port is set on the admin **KVM** page (Home = port 1, Work = port 2 by default). That page also has **Switch to Home**, **Switch to Work** and **Press button once**, which is a quick end-to-end test without touching the command line.

With both agents running, switches were confirmed in 3.8–5.0 s (median 4.1 s) with a single press.
