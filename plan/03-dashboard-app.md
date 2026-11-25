# 03: Dashboard App (`DeskDashboard.App` + `DeskDashboard.Core`)

## Startup and platform selection

```csharp
// Program.cs (sketch)
public static int Main(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddDeskDashConfig();            // appsettings + /etc/deskdashboard + env
    builder.Services.AddDeskDashCore(builder.Configuration);
    builder.Services.AddBuiltInWidgets();                 // Clock, Weather, Kvm
    builder.Services.AddDeskDashAdmin();                  // Blazor admin site (see 10-web-admin.md)
    builder.WebHost.UseUrls(builder.Configuration["Api:Urls"] ?? "http://0.0.0.0:80");

    var app = builder.Build();
    app.MapDeskDashApi();                                 // /api/v1/...
    app.MapDeskDashAdmin();                               // / (Blazor)
    app.StartAsync().GetAwaiter().GetResult();            // non-blocking host start

    var avalonia = BuildAvaloniaApp(app.Services);
    var useDrm = args.Contains("--drm") || IsHeadlessLinux();
    var exit = useDrm
        ? avalonia.StartLinuxDrm(args, card: cfg.DrmCard, scaling: 1.0 /*, orientation */)
        : avalonia.StartWithClassicDesktopLifetime(args);

    app.StopAsync().GetAwaiter().GetResult();
    return exit;
}
```

- On **desktop (dev)**, the main window is 1480×320 with no resizing. An optional `--frame` flag draws a bezel so the window looks like the real panel.
- On **DRM (Pi)**, the app takes the whole screen, with no cursor and no window chrome.

## Rotation and touch mapping

The panel's native mode is **320×1480 portrait**. The dashboard is designed at **1480×320 landscape**. Two strategies. **Phase 0.5 chose A** (2026-11-24): `Rotation` = 270, the board's Rotate Touch left at factory, no udev rule.

| | A: Avalonia output rotation (**chosen**) | B: Rotated root visual |
|---|---|---|
| How | Pass an orientation to the DRM backend: `DrmOutputOptions.Orientation` (`SurfaceOrientation.Rotation90` etc.) in `StartLinuxDrm(args, card, connectorsForceProbe, options)`. Confirmed on the panel with Avalonia 12.1.6: output and touch both rotate. Avalonia's 90 is the opposite direction to the console's `rotate=90`, so the panel as mounted uses **270**. | Root `LayoutTransformControl` with `RotateTransform(90)` hosting a 1480×320 `DashboardView` |
| Touch | Avalonia transforms its input to match (confirmed; the touch board must stay at its factory portrait setting) | libinput calibration matrix (udev rule) rotates the raw touch coordinates. Hit-testing then works through the transform. |
| Pros | Clean; no layout trickery | Works on any Avalonia version |
| Cons | Depends on version/API support | Adds a udev rule and an extra render transform |

The setting lives in config as `Display:Rotation` (**270** for the current mount; 90 if the panel is flipped) and `Display:RotationStrategy` (`Backend` | `RootTransform`). Rotation can also be changed from the admin site, so flipping the screen's mounting is only a settings change.

## Widget framework (`DeskDashboard.Core`)

### Concepts

- **Widget type:** a class of widget, such as `clock` or `weather`. It is registered once.
- **Widget instance:** a configured placement of a type, with its own options. For example, two clocks for two time zones.
- **Data service:** shared, long-lived data provider (see [01-architecture.md](01-architecture.md)).
- **Page:** a full-screen arrangement of widget instances. There can be several pages; you swipe between them.
- **Detail view (overlay):** an optional full-screen view a widget opens on tap, for example the hourly forecast.
- **Context panel (slide-in):** a panel pushed by a PC's agent when a matching app is active. It slides in over the page from the right ([11](11-context-panels.md)). The root view has three layers: **Pages**, then the **Context panel**, then **Overlays**.

### Abstractions (sketch)

```csharp
public interface IWidgetDescriptor
{
    string TypeId { get; }                    // "clock"
    string DisplayName { get; }               // "Clock"
    Type ViewModelType { get; }               // ClockWidgetViewModel
    Type? OptionsType { get; }                // ClockWidgetOptions (bound from config)
    WidgetSizeHint SizeHint { get; }          // min/preferred width in px at 320px height
}

public abstract partial class WidgetViewModel : ObservableObject, IAsyncDisposable
{
    public string InstanceId { get; internal set; } = "";
    [ObservableProperty] private WidgetStatus _status = WidgetStatus.Loading;
    [ObservableProperty] private DateTimeOffset? _lastUpdated;

    public virtual Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;

    // Touch hooks: default no-op; override for interactive widgets
    public virtual void OnTap(Point p) { }
    public virtual void OnLongPress(Point p) { }
    public virtual bool HasDetailView => false;
    public virtual WidgetViewModel? CreateDetailViewModel() => null;

    protected void OnUi(Action a) => Dispatcher.UIThread.Post(a);
    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

- **Views** are located by convention through a `ViewLocator`: `XxxWidgetViewModel` maps to `XxxWidgetView.axaml`. They use compiled bindings (`x:DataType`) for speed and trimming safety.
- **Registration:**

  ```csharp
  services.AddWidget<ClockWidgetViewModel, ClockWidgetOptions>("clock", "Clock", minWidth: 280);
  ```

  This adds the descriptor plus transient VM registration. The data services are registered separately: `services.AddWeatherService(config)`.
- **WidgetHost control:** wraps every widget instance. It provides the common chrome (rounded card, title, stale/error badge), gesture handling (tap, long-press, swipe), and error isolation. If a widget's view model throws, the host shows an error card instead of taking down the dashboard.

### Layout configuration

The layout is driven by config, so new arrangements don't need code. In `appsettings.json` / `/etc/deskdashboard/appsettings.Production.json`:

```json
{
  "Dashboard": {
    "Pages": [
      {
        "Id": "home",
        "Widgets": [
          { "Type": "clock",   "Id": "clock-main", "Width": "400",
            "Options": { "Format24h": false, "ShowSeconds": false, "ShowDate": true } },
          { "Type": "weather", "Id": "weather-home", "Width": "*",
            "Options": { "Location": "desk", "ForecastDays": 3 } },
          { "Type": "kvm",     "Id": "kvm", "Width": "360" }
        ]
      }
    ]
  }
}
```

- `Width` accepts fixed pixels (`"400"`) or star sizing (`"*"`, `"2*"`). This maps directly onto a `Grid` with `ColumnDefinitions`.
- With only 320 px of height, layouts are **one horizontal row per page**, with optional vertical splitting inside a widget. A later option is a `"Rows"` split, where a column holds two half-height widgets.
- Config reload: `IOptionsMonitor` watches the files, and the dashboard rebuilds the page when they change. Edits from the **web admin site** ([10](10-web-admin.md)) or over SSH appear without a restart.

### Home layout mock (1480×320)

Pixel-accurate mockups of every page and state, and a clickable prototype, are in [design/](design/README.md).

```
┌───────────────────┬──────────────────────────────────────┬───────────────────────┐
│                   │  ☀  72°F  Sunny          H 78 L 61   │ ┌───────────────────┐ │
│     10:42         │  Feels 70  · Wind 6 mph NW · 💧 10%  │ │ ▶ HOME            │ │
│      AM           │  ─────────────────────────────────── │ └───────────────────┘ │
│                   │  Tue ☀ 78/61  Wed ⛅ 74/58  Thu 🌧 66/55│ ┌───────────────────┐ │
│ Tuesday, Oct 27   │                                       │ │   WORK   · asleep │ │
│                   │                                       │ └───────────────────┘ │
└───────────────────┴──────────────────────────────────────┴───────────────────────┘
      ~400 px                       ~672 px (*)                     ~360 px
```

## Touch interaction model

| Gesture | Default behaviour |
|---|---|
| **Tap** on a widget | `OnTap`. If `HasDetailView`, opens the detail overlay. |
| **Long-press** (≈600 ms) | `OnLongPress`. Reserved for widget-specific actions; later, a quick-settings sheet. |
| **Horizontal swipe** on the dashboard | Next or previous page (snap). Page dots at the bottom edge. |
| **Tap outside / ✕ button** in an overlay | Close the overlay |
| **Inactivity (configurable, ~30 s)** | Overlays close and the dashboard returns to the home page |

**As built (Phase 2):** a widget raises the `WidgetHost.DetailRequested` routed event on tap; `MainView` asks `IOverlayService.Open(content)` and `OverlayHost` (top layer of `MainView`) draws it: 72 % scrim, sheet inset 12 px, 56 px close button, 30 s inactivity close, 160 ms opacity fade-in, instant close. Long-press is detected by `WidgetHost` itself (600 ms, 10 px slop; the following tap is swallowed), because Avalonia's `Holding` gesture checks the element under the pointer, not the host. Overlays open with no visible delay on the Pi.
| **Swipe right on a context panel** | Dismiss it until the app is re-entered; ◀ minimises it to an edge tab |
| **Tap while the screen is off** | Wakes the screen for N seconds. The tap is **swallowed**, so it can't trigger a widget action by accident. |

### Actions (controls)

Widgets that *control* things (the KVM first, then media, Home Assistant, and others) don't talk to hardware directly. They call **action services**, such as `KvmSwitchService.SelectAsync("work")`. The same services are reachable from:

- the touchscreen (widgets)
- the HTTP API (agents, hotkeys, scripts)
- the web admin site (buttons)

Every action shows feedback right away: a pressed state, then "Switching…", then the confirmed or unconfirmed result. It is also logged.

- Targets are at least **56 px**, because the screen is small and you'll be reaching over a keyboard.
- Visual feedback on press: a subtle scale or opacity animation.
- There is no on-screen keyboard in v1. All text config is done through the config file and SSH. If a future widget needs text entry, add a minimal on-screen keyboard control.
- Gesture implementation uses Avalonia's built-in `Tapped` and `Holding` events, plus a small custom swipe recogniser on the page container, or a `Carousel`/`ScrollViewer` with snap points.

## Theming and visuals

The full design system (tokens, type scale, night palette, motion, and component specs) is in [design/01-design-system.md](design/01-design-system.md) and [design/02-components.md](design/02-components.md). The summary:


- **Dark theme by default** (a desk light source should be dim), with high-contrast large numerals.
- Fluent theme base plus `Resources/Theme.axaml` with the design tokens: colours, corner radius, spacing, font sizes and motion. It's generated from the mockups' `tokens.css` by `tools/gen-theme.cs`, so don't edit it by hand ([design/01 § Mapping to Avalonia](design/01-design-system.md#mapping-to-avalonia-themeaxaml)).
- **Embedded fonts** (for example Inter, plus a weather icon font or SVG icon set) so rendering doesn't depend on Pi fonts.
- **Night mode:** a scheduled or sunrise/sunset-based dim palette (`NightModeService`; built in Phase 6). The switch cross-fades over 2 s by laying a snapshot of the old palette over the new one and fading it out (`NightFade`). There is no hardware dimming, because the PWM mod is shelved ([09](09-kvm-control-hardware.md#screen-backlight-screen-power)). The panel brightness is set once with its ON/OFF long press.
- Burn-in is not a concern on LCD, but a slow 1–2 px pixel shift of the whole content each hour is cheap and future-proof.

## Performance budget (Pi 4)

- Idle CPU under 5%. The UI only redraws on change: the clock ticks once per second, or once per minute when seconds are hidden. **Measured (Phase 7):** 2.3 % of one core at steady state; 6–7 % in the first ~20 min after start (JIT warm-up).
- Memory under 250 MB working set, including the Blazor admin site. Measured in Phase 2: ~300 MB RSS, but only ~120 MB is heap and GPU buffers; the rest is mapped library pages the kernel can drop (see phase-2 Results).
- Avoid continuous animations. Run anything animated, like a weather icon, at a low frame rate or not at all.
- Startup from service start to first frame under 5 s. Self-contained ReadyToRun publishing helps.

**Measured in Phase 0.5** (the DRM spike: a static test screen, Avalonia 12.1.6, self-contained ReadyToRun, running as `deskdashboard`): idle CPU **0.28 %** of one core, RSS **165 MB** (104 MB of it file-backed code; 44 MB anonymous), first frame **2.8 s** cold and **0.9 s** warm. **Real app (Phase 1, 2026-11-24, Kestrel but no Blazor yet):** idle CPU 1.3 % with seconds shown, RSS 192 MB, first frame 1.6 s warm and 5.9 s on a cold boot. **Phase 2 (2026-11-25, with weather and the admin site):** ~300 MB RSS (75 MB heap, 42 MB GPU, the rest mapped libraries), 5 % of one core with the admin Status page open, first frame 2.7–2.9 s warm and 8.1 s on a cold boot.

## Embedded HTTP API (port 80, alongside the admin site)

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/v1/kvm/report` | KVM agent reports (token) |
| `POST` | `/api/v1/kvm/select/{machineId}` | Switch the KVM to a PC, closed loop (token or admin) |
| `POST` | `/api/v1/kvm/toggle` | Press the KVM button once; used by the agent hotkey (token or admin) |
| `GET` | `/api/v1/kvm/state` | Current computed KVM and power state |
| `POST` | `/api/v1/screen/{on\|off}` | Manual screen control (admin) |
| `WS` | `/hubs/agent` | SignalR hub for agents: reports in; volume, mute and launch commands out; launcher lists and volume changes in (token) |
| `POST` | `/api/v1/pc/{machineId}/launch/{launcherId}`, `/pc/{machineId}/volume` | Control endpoints used by the admin site and scripts (token or admin) |
| `GET` | `/api/v1/health` | Liveness and version. Can be used by an uptime monitor. |
| `GET` | `/api/v1/screenshot` | PNG render of the current UI (used by the admin Status page) |
| `POST` | `/api/v1/dashboard/page/{id}` | *(Future)* switch page remotely, for example from Home Assistant |
