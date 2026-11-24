# AvaloniaDrmHello (Phase 0.5 spike)

Throwaway test app for [phase 0.5](../../plan/phases/phase-0-hardware-spikes.md#05-avalonia-drm-spike-spikesavaloniadrmhello).
It answers one question: does Avalonia render through DRM/KMS, rotated to 1480×320 landscape, with touch landing in the right place?

## Options

| Option | Default | Meaning |
|---|---|---|
| `--drm` | off | Render through DRM/KMS (on the Pi). Without it, the app opens a 1480×320 desktop window. |
| `--card <path>` | `/dev/dri/by-path/platform-gpu-card` | DRM device for the display controller (vc4). The by-path link is stable; `card0`/`card1` can swap between boots. |
| `--rotation 0\|90\|180\|270` | `270` | How far to rotate the 1480×320 UI onto the 320×1480 panel |
| `--strategy backend\|root` | `backend` | `backend` = `DrmOutputOptions.Orientation` (strategy A). `root` = `LayoutTransformControl` (strategy B, which needs the udev touch matrix). |
| `--fps` | off | Count frames continuously. Leave it off when measuring idle CPU. |

Avalonia version: **12.1.6**. The rotation API for strategy A is `DrmOutputOptions.Orientation`, of type `Avalonia.Platform.SurfaceOrientation` (`Rotation0`, `Rotation90`, `Rotation180`, `Rotation270`).

## Build and run

```powershell
# Windows sanity check
dotnet run --project spikes/AvaloniaDrmHello

# Publish for the Pi
dotnet publish spikes/AvaloniaDrmHello -c Release -r linux-arm64 --self-contained -p:PublishReadyToRun=true -o artifacts/spike-drm
scp -r artifacts/spike-drm pi@<ip>:~/spike-drm
```

The Pi needs the packages from [02 §2](../../plan/02-raspberry-pi-setup.md#2-base-system) first (`libgbm1 libegl1 libgles2 libdrm2 libinput10 libfontconfig1 fonts-dejavu-core`). The spike uses invariant globalization, so it doesn't need `libicu`.

```bash
# On the Pi, over SSH. The app appears on the panel.
chmod +x ~/spike-drm/AvaloniaDrmHello
~/spike-drm/AvaloniaDrmHello --drm --card /dev/dri/by-path/platform-gpu-card --rotation 270 --strategy backend   # the result of Phase 0.5
~/spike-drm/AvaloniaDrmHello --drm --card /dev/dri/by-path/platform-gpu-card --rotation 270 --strategy root
```

## What to check

- The four corner buttons say TL, TR, BL and BR, and sit in those corners of the panel **as mounted**. Tapping one flashes **that** button.
- The crosshair and the drag trail follow your finger, with no mirroring or swapped axes.
- The info line shows a `1480×320` surface. The console logs `first frame after N ms` and each pointer event, with its coordinates.
- **Screen off 10 s** (phase 0.6 A) sets the HDMI connector's DPMS to off through Avalonia's DRM fd ([Dpms.cs](Dpms.cs)). The screen wakes after 10 s, or straight away on a tap. The log shows `DPMS off via fd N`, `wake (timer|tap)`.
- **Quit** returns to the console. Run it five times in a row.

**Phase 0.5 result:** `--rotation 270 --strategy backend` is upright with correct touch, provided the board's Rotate Touch is at factory (portrait). Avalonia rotates touch itself, so don't rotate it on the board too.

Record the results in the phase 0 doc's **Results § Avalonia DRM** table.

If the screen stays black or the app exits with a DRM error (e.g. `drmModeGetResources failed`, which means the path is the v3d node), check `ls -l /dev/dri/by-path`, and check that your user is in the `video` and `render` groups.
