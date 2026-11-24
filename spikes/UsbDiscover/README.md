# UsbDiscover (Phase 0.8 spike)

Throwaway Windows tool for [phase 0.8](../../plan/phases/phase-0-hardware-spikes.md#08-usb-and-power-discovery-on-the-pcs-spikesusbdiscover).
It answers two questions on each PC: which USB devices move with the KVM, and which Windows events reliably mean "asleep".
Its code becomes the agent's `list`, `discover` and detection code in Phase 3.

## Commands

| Command | What it does |
|---|---|
| `UsbDiscover list` | Every present USB device from WMI `Win32_PnPEntity`: VID:PID, name, DeviceID |
| `UsbDiscover discover [--rounds N] [--settle s] [--pi pi@deskdash.local]` | Snapshots the USB devices, switches the KVM away and back, and prints what disappeared and reappeared. Without `--pi` you press the KVM's front button and it detects each switch from the USB changes, with no keypress (the keyboard moves with the KVM). With `--pi` it presses the KVM button through the Pi over SSH (`gpioset` on GPIO17), always twice per round, so it ends on the PC it started on. Writes `discover-<machine>.json`. Exit code 0 means the same devices moved every round. |
| `UsbDiscover watch` | A hidden window that logs USB device arrivals and removals, suspend and resume, console display state (off, on, dimmed) and session lock/unlock, with timestamps, to the console and `watch-<machine>.log`. Ctrl+C to stop. |

## Build and run

```powershell
dotnet build spikes/UsbDiscover -c Release
$exe = "spikes/UsbDiscover/bin/Release/net10.0-windows/UsbDiscover.exe"
& $exe discover --rounds 3 --pi pi@deskdash.local   # needs SSH key access to the Pi
& $exe watch
```

On a PC without SSH access to the Pi, leave out `--pi`. Start it, then press the KVM front button to go to the other PC, wait about 10 s, and press it again to come back. Repeat for each round. It beeps each time it detects a settled switch.

Record the results in the phase 0 doc's **Results § USB and power discovery** table, and commit `discover-*.json` to `hardware/kvm/`.
