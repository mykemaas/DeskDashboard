# 06: Build, Deployment and Operations

## Build

- **SDK:** .NET 10. `global.json` pins the SDK version.
- `Directory.Build.props` sets `Nullable=enable`, `ImplicitUsings`, `TreatWarningsAsErrors` for Release, and common package versions. Central package management goes in `Directory.Packages.props`.
- Dashboard publish profile (`linux-arm64`):

  ```
  dotnet publish src/DeskDashboard.App -c Release -r linux-arm64 --self-contained \
      -p:PublishReadyToRun=true -o artifacts/pi
  ```

  - ReadyToRun gives faster startup on the Pi.
  - Trimming is off at first; Avalonia and reflection-based DI need care. Revisit if the size matters (about 100 MB untrimmed is fine).
  - Native AOT is not a goal for now.

## Dev loop on Windows

1. Run `dotnet run --project src/DeskDashboard.App`. This opens a 1480×320 window with the real layout and real weather.
2. The admin site is at `http://localhost:5080/` in development. Port 80 is used on the Pi only.
3. Run `KvmAgent.exe` locally with `DashboardUrl=http://localhost:5080` for real end-to-end KVM testing on one PC. You can also use a `tools/fake-agents.http` file (VS Code REST Client or the VS `.http` runner) to simulate Home and Work. `FakeKvmSwitchDriver` simulates the switch and `NoOp` screen power stands in for the backlight, so the whole flow works without the Pi.
4. Avalonia DevTools (F12) in Debug builds.
5. Optional: hot reload with the Avalonia previewer or `dotnet watch`.

## Deploy to the Pi: `deploy/scripts/deploy.ps1`

```
param([string]$PiHost = "deskdash.local", [string]$User = "pi", [switch]$FirstTime)
1. dotnet publish (as above) → artifacts/pi
2. tar the build (artifacts/deskdashboard-linux-arm64.tar.gz), scp it to the Pi, unpack into /opt/deskdashboard/
3. ssh: chmod +x /opt/deskdashboard/DeskDashboard.App
4. if FirstTime: copy deploy/pi/deskdashboard.service, udev rules, default appsettings.Production.json
                 (never overwrite existing /etc/deskdashboard/* files)
                 systemctl daemon-reload && systemctl enable deskdashboard
5. ssh: sudo systemctl restart deskdashboard
6. tail the first ~20 lines of journalctl to confirm startup
```

`setup.sh` gives the deploy user passwordless sudo for these commands only (`/etc/sudoers.d/deskdashboard`), and adds it to `systemd-journal` so it can read the log without sudo:

```
pi ALL=(root) NOPASSWD: /usr/bin/systemctl restart deskdashboard, /usr/bin/systemctl stop deskdashboard, /usr/bin/systemctl start deskdashboard, /usr/bin/systemctl status deskdashboard
```

## Pi bootstrap: `deploy/pi/setup.sh`

Automates [02-raspberry-pi-setup.md](02-raspberry-pi-setup.md) steps 2–9. It is idempotent, so it is safe to re-run:

- apt packages
- `config.txt` and `cmdline.txt` edits, guarded by marker comments, with a backup of the originals
- service user, directories, and permissions
- systemd unit, the getty@tty1 disable, and the udev rule if Option B
- journald limits and optional Bluetooth disable

It needs its sibling files (the unit, the polkit rule, `appsettings.Production.json`), so copy the folder: `scp -r deploy/pi pi@deskdash.local:~/deskdash-setup && ssh pi@deskdash.local 'sudo bash ~/deskdash-setup/setup.sh'`, or let `deploy.ps1 -FirstTime` do it.

## Configuration layering (Pi)

Later entries override earlier ones. See [10-web-admin.md](10-web-admin.md):

1. `/opt/deskdashboard/appsettings.json`: defaults shipped with the build
2. `/etc/deskdashboard/appsettings.Production.json`: **bootstrap only** (DRM card, port, logging)
3. `/var/lib/deskdashboard/settings.json`: **everything you edit in the web admin site** (location, time zone, units, machines, token, layout, screen). **Survives deploys.**
4. Environment variables (`/etc/deskdashboard/secrets.env`, optional) and command-line arguments

Back up `settings.json` from the admin site's **System → Export** page.

## Logging and diagnostics

- Console logging goes to journald. Use `journalctl -u deskdashboard -f`.
- Log level is set per category in config. The default is `Information`, and `Warning` for `Microsoft.*`.
- `/api/v1/health` returns the version, uptime, and per-service status (weather last update, KVM last report).
- *(Future)* `/api/v1/screenshot` shows what's on the panel remotely.

## Reliability

- `Restart=always` in systemd. Unhandled exceptions are logged, the process exits, and systemd restarts it within 3 s.
- Widget-level isolation: exceptions in a widget or service are caught and shown on that widget's card. A widget can't crash the app.
- **The systemd watchdog** (built in Phase 7): `WatchdogSec=30`, `WatchdogSignal=SIGKILL`. The app's `WatchdogService` pings `WATCHDOG=1` every 15 s only while the UI thread answers and, with the screen on, a frame renders; a withheld ping is logged with the reason. A hang is restarted in ~35 s. Test it on the Pi: `touch /tmp/deskdash-allow-test-hang && curl -X POST localhost/api/v1/debug/hang-ui/60`, then `rm` the flag.
- Optional: enable the Pi hardware watchdog (`dtparam=watchdog=on`, plus `RuntimeWatchdogSec=15` in `/etc/systemd/system.conf`).

## CI (built in Phase 7)

GitHub Actions ([.github/workflows/](../.github/workflows/)):

- **CI** (Linux, every push and PR): build (the App build includes the theme check) and test Core, Widgets, App, Snapshot and Admin. Failed snapshot renders are uploaded to compare.
- **Agent** (Windows): the agent and the status line relay, only when their code or what they share changes (the repo is private; Windows minutes count double).
- No release builds: `deploy.ps1` from the dev PC deploys (decided in Phase 7).
