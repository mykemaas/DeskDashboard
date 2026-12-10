# DeskDashboard

A 1480×320 touch dashboard on a Raspberry Pi 4, written in C# with Avalonia and ASP.NET Core. The plan, design and phase status are in [plan/](plan/README.md).

## Layout

| Path | What |
|---|---|
| `src/DeskDashboard.App` | The Pi's single process: Avalonia UI, host, Kestrel API |
| `src/DeskDashboard.Core` | Widget framework, layout model, settings store, shared services |
| `src/DeskDashboard.Widgets` | Built-in widgets (Clock so far) |
| `tests/` | xUnit v3 tests; widget view models run under Avalonia headless |
| `spikes/` | Throwaway Phase 0 programs. Never referenced by `src/`. |
| `deploy/pi/` | systemd unit, `setup.sh`, polkit rule, bootstrap config |
| `deploy/scripts/deploy.ps1` | Build and deploy to the Pi in one command |
| `tools/gen-theme.cs` | Generates `Theme.axaml` from the design tokens |

## Develop on Windows

```powershell
dotnet run --project src/DeskDashboard.App     # 1480×320 window; API on http://localhost:5080/api/v1/health
dotnet test DeskDashboard.slnx
dotnet run tools/gen-theme.cs                  # after changing plan/design/mockups/assets/tokens.css
```

The build fails if `Theme.axaml` is out of date with the tokens; run `gen-theme` to fix it. Settings edited at runtime go to `%LOCALAPPDATA%\DeskDashboard\settings.json`.

## Deploy to the Pi

```powershell
./deploy/scripts/deploy.ps1 -PiHost deskdash.local -FirstTime   # once: runs deploy/pi/setup.sh with sudo
./deploy/scripts/deploy.ps1                                      # every time after
```

Set the panel's rotation and DRM card in `/etc/deskdashboard/appsettings.Production.json` on the Pi (`Display:Rotation`, `Display:RotationStrategy`, `Display:DrmCard`).

## Licence

[MIT](LICENSE). Two things in the repo keep their own licences, with their notices in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md): the Inter font files (SIL Open Font License 1.1) and the icon paths taken from [Lucide](https://lucide.dev) (ISC).
