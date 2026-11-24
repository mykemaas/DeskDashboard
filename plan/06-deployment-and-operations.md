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
2. scp/rsync artifacts/pi/* → $User@$PiHost:/opt/deskdashboard/  (rsync via WSL if available, else scp -r)
3. ssh: chmod +x /opt/deskdashboard/DeskDashboard.App
4. if FirstTime: copy deploy/pi/deskdashboard.service, udev rules, default appsettings.Production.json
                 (never overwrite existing /etc/deskdashboard/* files)
                 systemctl daemon-reload && systemctl enable deskdashboard
5. ssh: sudo systemctl restart deskdashboard
6. tail the first ~20 lines of journalctl to confirm startup
```

Give the deploy user passwordless sudo for these commands only (a `/etc/sudoers.d/deskdashboard` file):

```
pi ALL=(root) NOPASSWD: /bin/systemctl restart deskdashboard, /bin/systemctl stop deskdashboard, /bin/systemctl start deskdashboard, /bin/journalctl -u deskdashboard *
```

## Pi bootstrap: `deploy/pi/setup.sh`

Automates [02-raspberry-pi-setup.md](02-raspberry-pi-setup.md) steps 2–9. It is idempotent, so it is safe to re-run:

- apt packages
- `config.txt` and `cmdline.txt` edits, guarded by marker comments, with a backup of the originals
- service user, directories, and permissions
- systemd unit, the getty@tty1 disable, and the udev rule if Option B
- journald limits and optional Bluetooth disable

Run it with `scp deploy/pi/setup.sh pi@deskdash.local: && ssh pi@deskdash.local 'sudo bash setup.sh'`.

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
- Optional: the systemd watchdog (`WatchdogSec=30`). The app pings it through `sd_notify` from the UI thread, so a frozen UI triggers a restart. Use the `Microsoft.Extensions.Hosting.Systemd` package (`UseSystemd()`).
- Optional: enable the Pi hardware watchdog (`dtparam=watchdog=on`, plus `RuntimeWatchdogSec=15` in `/etc/systemd/system.conf`).

## CI (Phase 5)

GitHub Actions, on every push and PR:

- `dotnet build` and `dotnet test` (including Avalonia.Headless view tests)
- Publish artifacts: `deskdashboard-linux-arm64.tar.gz` and `KvmAgent-win-x64.zip`
- On tags: create a GitHub Release with both artifacts. A future `update.sh` on the Pi can pull the latest release.
