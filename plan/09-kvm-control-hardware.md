# 09: KVM Control Hardware (Pi → VP-SW223)

## Goal

Let the dashboard **switch the KVM**: tap "Home" or "Work" on the touchscreen, or press the agent's hotkey.

## What the switch offers

According to the VPFET SW223 manual, switching happens two ways:

- The front-panel **SW** button, which toggles between PC1 and PC2
- An **External Controller Kit**: a wired button plugged into the switch's **Control** port. It also toggles.

There are **no documented keyboard hotkeys, IR, RS-232, or network control**. So the Pi will **simulate a press of the external button** with a GPIO pin and an isolating switch element wired in parallel with the button.

Because the button **toggles** (it isn't "select PC 1"), the Pi must know the current selection. It gets that from the agents (see "Closed-loop switching" below).

## The cable

You have a **3.5 mm TRS (3-conductor) male plug with bare wires** on the other end. It plugs into the KVM's Control port and replaces the external button cable. The three conductors are **Tip (T)**, **Ring (R)** and **Sleeve (S)**.

## Phase 0 investigation (with the physical unit)

1. **Map the wire colours to T, R and S.** With the plug *not* inserted, use the multimeter's continuity mode between each bare wire and each part of the plug. Wire colours aren't standardised, so write the result down.
2. **Learn how the original external button uses T, R and S.** Probe its plug the same way, pressing and releasing the button. Usually the button shorts two of the conductors, for example T to S.
3. **Measure with the KVM powered,** your cable plugged in, and nothing else connected:
   - Measure the DC voltage across each pair (T–S, R–S, T–R). Note which pair the button bridges. The **higher-voltage side** of that pair goes to the optocoupler's **collector**; the lower side (usually S, ground) goes to the **emitter**.
   - **Switch PCs with the front button and measure again.** If the third conductor's voltage changes with the selected PC, it's an **LED/status line**. Then the Pi can **read the true selection directly** (see the input circuit below), which is better than relying on the agents.
4. **The original external button isn't needed.** The dashboard replaces it, and the KVM's front-panel button still works. If you want a physical button too, wire a momentary button in parallel with the optocoupler output on your perfboard.

## Interface circuit (parts purchased: 3.5 mm TRS cable + optocoupler)

**Result (Phase 0.7, 2026-11-24): works, no status line.** The Control cable's **red–black** pair is the button, with red at +3 V. A 1-channel PC817C module (INPUT+/INPUT− with a 1 kΩ resistor; VCC/OUT/GND) is wired as INPUT+ → GPIO17, INPUT− → Pi GND, OUT → red, output GND → black, **VCC unconnected**. 200 ms pulses gave 20/20 toggles, and the shortest reliable pulse is 100 ms. The white wire floats on both ports, so there's **no status line**: opto 2 and GPIO27 aren't used, and the selection comes from the agents.

The optocoupler isolates the Pi from the KVM electrically, so they never share a signal ground. The diagram shows connections, not a schematic. Pin numbers are for a bare PC817.

```mermaid
flowchart LR
    subgraph Pi["Raspberry Pi 4"]
        G17["GPIO17 · pin 11"]
        GND9["GND · pin 9"]
        G27["GPIO27 · pin 13<br/>pull-up on (optional)"]
        GND14["GND · pin 14"]
    end

    subgraph O1["Optocoupler 1 · KVM button"]
        A1["pin 1 · LED anode"]
        K1["pin 2 · LED cathode"]
        C1["pin 4 · collector"]
        E1["pin 3 · emitter"]
    end

    subgraph O2["Optocoupler 2 · status (optional)"]
        A2["LED anode"]
        K2["LED cathode"]
        C2["collector"]
        E2["emitter"]
    end

    subgraph KVM["VP-SW223 Control port · 3.5 mm TRS"]
        HI["Button contact,<br/>higher voltage"]
        LO["Button contact,<br/>KVM ground (usually S)"]
        ST["Status line?<br/>(if found in step 3)"]
    end

    G17 -->|"330 Ω"| A1
    K1 --> GND9
    C1 --> HI
    E1 --> LO

    ST -->|"R for ~5 mA"| A2
    K2 --> LO
    C2 --> G27
    E2 --> GND14
```

- **Opto 1 (button):** about 7 mA flows through the LED from 3.3 V with 330 Ω. If you bought a PC817 **module** board (with an onboard resistor), wire its IN/GND pins to GPIO17/GND instead, and leave out the 330 Ω.
- **Opto 2 (status, optional):** use it only if step 3 finds an LED or status line. GPIO27 reads low when the status line is high, and `ReadSelectedPortAsync` then returns the true port.

- **Polarity matters on the output side.** A transistor optocoupler only conducts one way. Use the multimeter in step 2 to find which contact is positive relative to the other, with the switch powered. Typically one contact sits at 3.3–5 V and the other is ground.
- **Test before trusting it:** with the opto wired in and GPIO low, the switch must still work from its own front button. Then pulse GPIO17 by hand (`gpioset`), as shown below. Each pulse should toggle the switch exactly once.

  ```bash
  gpioset -t 200ms,0 -c gpiochip0 17=1   # libgpiod v2 syntax (as used in Phase 0); on v1: gpioset --mode=time --usec=200000 gpiochip0 17=1
  ```

- GPIO high for **~200 ms** acts as one button press. The duration is configurable.
- **If the optocoupler doesn't toggle the switch:**
  - The voltage across the contacts may be too low for the opto's saturation voltage (about 0.2 V), or the button line may not be a simple pull-up. Fall back to a **photoMOS relay** (AQY212EH or TLP222A), which works in either polarity and with no voltage drop, or to a 3.3 V relay module.
- **Verified (Phase 0.7):** red is +3 V relative to black, so red → OUT (collector side) and black → output GND (emitter side). Wiring photo: [hardware/kvm/optocoupler-wiring.jpg](../hardware/kvm/optocoupler-wiring.jpg).

## Software (`KvmSwitchService` on the Pi)

```csharp
public interface IKvmSwitchDriver               // hardware abstraction
{
    Task PulseAsync(CancellationToken ct);      // one "button press"
    // Optional, if LED lines are available:
    Task<int?> ReadSelectedPortAsync(CancellationToken ct);
}
```

- **Implementations:**
  - `GpioKvmSwitchDriver` uses **`System.Device.Gpio`** (the .NET IoT library) with the libgpiod driver.
  - `FakeKvmSwitchDriver` is for Windows development. It logs, and simulates the agents' reports.
- **Port mapping:** config records which machine is on which KVM port (`"Port": 1` or `2`).
- **Permissions:** the service user needs the **`gpio`** group (added to the setup script).

### Closed-loop switching

```mermaid
flowchart TD
    Start(["SelectAsync(target)"]) --> Same{"Current = target,<br/>confirmed recently?"}
    Same -->|"yes"| Noop(["No-op"])
    Same -->|"no"| Pulse["Pulse GPIO17 for 200 ms"]
    Pulse --> Wait{"Confirmation within 5 s?"}
    Wait -->|"target reports present,<br/>or previous PC reports absent,<br/>or status line = target port"| Ok(["Show 'Switched ✓'"])
    Wait -->|"confirmed the wrong PC<br/>(state was unknown)"| Count{"Fewer than<br/>2 pulses so far?"}
    Count -->|"yes"| Lockout["Wait out 3 s lockout"] --> Pulse
    Count -->|"no"| Unc
    Wait -->|"nothing"| Unc(["Show 'Switched? (unconfirmed)'<br/>stop pulsing"])
```

"Previous PC reports absent" covers a sleeping target PC, which can't report for itself.

- `ToggleAsync()` (from the agent hotkey) just pulses, then confirms.
- **Guard rails:** a 3 s lockout between pulses (Phase 0.7: presses 2.3 s apart were unreliable, ≥ 5 s apart gave 20/20, and a PC sees its USB devices change 2.5–3 s after a press); a maximum of 2 pulses per request; every pulse is logged.

**As built (Phase 3):** `KvmSwitchService` (Core) with `GpioKvmSwitchDriver` (App, `System.Device.Gpio` 4.2.0, pin opened low at startup) and `FakeKvmSwitchDriver` (simulates both agents in Development). Settings: 200 ms pulse, **3000 ms lockout**, **8 s confirm window**, at most 2 presses; one request at a time (a second is refused, not queued). Measured with both agents: **10/10 switches confirmed with one press, 3.8 / 4.1 / 5.0 s** (min / median / max). The hub allows 2 parallel calls per agent, because a hotkey's `Toggle` waits for a report on the same connection.

### API additions (token required)

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/v1/kvm/select/{machineId}` | Switch to a specific PC (closed loop) |
| `POST` | `/api/v1/kvm/toggle` | Press the button once (used by the agent hotkey) |

## Screen backlight (screen power)

**Decision (updated 2026-10-29): no fine soldering.** The PWM backlight mod is **shelved**. The board's backlight driver uses 0603 resistors and a SOT23-6 chip, which are too small to hand-solder comfortably. The board investigation, including the chip, the likely EN pin and the likely resistor, is kept in [phase 0 § PWM mod (shelved)](phases/phase-0-hardware-spikes.md#pwm-mod-shelved) in case it's done later.

**Result (Phase 0.6, 2026-11-24): option A, DPMS.** When the HDMI connector's DPMS is off, the backlight goes fully dark, touch keeps working (so tap-to-wake works), and the picture comes back correctly. The app sets DPMS itself through Avalonia's DRM fd (see [spikes/AvaloniaDrmHello/Dpms.cs](../spikes/AvaloniaDrmHello/Dpms.cs)). No relay is needed. A relay on the display's 5 V wouldn't work anyway, because the board is back-powered through the touch USB. The app must swallow the tap that wakes the screen.

The screen-off method was chosen in Phase 0 task 0.6, testing these in order:

| Option | How | Hardware | Dimming | Verified (Phase 0.6) |
|---|---|---|---|---|
| **A. DPMS (stop the HDMI signal)** | The app sets the DRM connector's `DPMS` property to off. The board sees "no signal" and should turn its backlight off. | None | No | **Chosen.** Backlight goes fully dark; touch still works; picture returns cleanly; works from inside the Avalonia process |
| **B. Relay on the display's 5 V** | A 1-channel relay module (optocoupled input, 3.3 V-compatible) on **GPIO22, pin 15**. The buck #2 +5 V goes to COM, and NC goes to the display, so the display is **on whenever the relay is idle** (boot, crash). | Relay module, screw terminals | No | Not tested. It would fail: unplugging the display's 5 V leaves the board running from the touch USB |
| C. Black overlay | The app draws black | None | No | Always works, but the backlight stays on. Development and fallback mode. |
| *(Shelved)* PWM mod | Remove the resistor feeding the driver's EN pin; GPIO18 PWM | Fine SMD soldering | **Yes** | See the phase 0 notes |

**Brightness without the mod:** set it once with a long press on the display's ON/OFF button. Night mode is a darker software palette.

**Touch-to-wake:** if the chosen method also kills touch, then a tap can't wake the screen. It still wakes automatically when either PC wakes. A tap on the dark screen does nothing, and the Admin Screen page has an "on" button.

**App (as built, Phase 6):** `IScreenPower` implementations: `DrmDpmsScreenPower` (A) and `BlackOverlayScreenPower` (C, also the fallback if DPMS fails); B was never built. `Screen:Method` = `Auto` (DPMS on the panel, black overlay in a desktop window), `Dpms`, `BlackOverlay` or `None`.

**Pin map:**

| Pin | Use |
|---|---|
| GPIO17 (pin 11) | KVM button (opto #1) |
| GPIO27 (pin 13) | KVM status, optional (opto #2) |
| GPIO22 (pin 15) | Display power relay (only if screen-off option B is chosen) |
| GPIO18 (pin 12) | *Reserved:* backlight PWM, if the shelved mod is ever done |
| GND (pins 9, 14) | Ground |

## Parts

- ✅ 3.5 mm TRS plug with bare wires
- ✅ Optocoupler
- 330 Ω resistor (not needed with a PC817 module)
- *Optional:* a second optocoupler, for the KVM status line, if one exists
- *Optional:* a momentary push button wired in parallel, if you want a physical button too
- Dupont jumpers, small perfboard or breadboard
- *Only if needed:* AQY212EH photoMOS relay as a fallback
- *(Screen-off option B, only if needed)* a 1-channel 5 V relay module with an optocoupled input and a high/low trigger jumper (works from 3.3 V)
