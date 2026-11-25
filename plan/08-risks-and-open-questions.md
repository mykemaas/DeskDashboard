# 08: Risks and Open Questions

## Risks

| # | Risk | Likelihood | Impact | Mitigation |
|---|------|-----------|--------|-----------|
| R1 | Avalonia's DRM backend can't rotate output and input cleanly on this panel | ~~Medium~~ **Closed** | High | **Closed 2026-11-24 (Phase 0.5):** strategy A works with `Rotation` = 270, touch included, as the non-root `deskdashboard` user. Was: Phase 0 spike. Fallback B (root `RotateTransform` plus libinput calibration matrix). Last resort: run Avalonia under the `cage` Wayland kiosk compositor with Xwayland/X11 and rotate using `wlr-randr --transform 90`. |
| R2 | The odd 320×1480 HDMI timing doesn't come up under KMS | ~~Low–Med~~ **Closed** | High | **Closed 2026-11-24 (Phase 0.4):** the panel's EDID has its native mode (320x1480 @ 57.68 Hz); `video=HDMI-A-1:320x1480,rotate=90` picks it. `M@60` made a CVT mode with the wrong blanking (smeared edge). No custom EDID needed. Was: Waveshare's `hdmi_timings` plus a `video=` mode in cmdline. Fallback: a custom EDID file (`drm.edid_firmware=`). |
| R3 | The KVM keeps some USB devices enumerated on both PCs (emulation) | ~~Low (the SW223 switches a USB 3 hub)~~ **Closed** | High | **Closed 2026-11-24 (Phase 0.8):** on both PCs the KVM hub (05E3:0610/0626), the receiver and the keyboard leave and come back, 3/3 rounds each, and nothing stays on both. Was: `discover` mode proves this in Phase 0. Fallbacks: read the **KVM's LED lines** from the control port (see [09](09-kvm-control-hardware.md)), or use input activity (`GetLastInputInfo`). |
| R4 | The external-controller port isn't a simple contact closure (for example, it uses an analog or digital protocol) | Low–Med | High for KVM control | Phase 0 investigation ([09](09-kvm-control-hardware.md)). A photoMOS relay handles either polarity. If it's a data protocol, capture it with a cheap logic analyser and emulate it with GPIO. |
| R5 | Toggle-only switching gets out of sync | ~~Medium~~ **Closed** | Medium | **Closed 2026-11-25 (Phase 3):** closed-loop confirmation through both agents: 10/10 switches confirmed with one press (median 4.1 s); the retry press and the ambiguity warning cover the rest. Was: Closed-loop confirmation through the agents (or the LED lines), a maximum of 2 pulses, and a lockout. |
| R6 | **Modern Standby** PCs keep heartbeating while "asleep" | **Confirmed on Work** | Medium (screen won't turn off) | **2026-11-24 (Phase 0.8):** the Work laptop (Modern Standby, "S0 Low Power Idle Network Connected") sends no Suspend on Sleep, only display off + lock; Home (S3) sends Suspend. The agent treats **display off** as asleep on both. Was: Treat **display off** as asleep (`GUID_CONSOLE_DISPLAY_STATE`). The agent runs in the user session for this reason ([05](05-kvm-agent.md)). |
| R7 | The no-solder screen-off methods fall short: DPMS leaves the backlight on, the relay back-powers the board, or touch dies while the screen is off | ~~Medium~~ **Closed** | Medium | **Closed 2026-11-24 (Phase 0.6):** DPMS turns the backlight fully dark, touch keeps reporting, and the picture returns. The relay option would have failed (back-powered through the touch USB). Was: Test A then B in Phase 0 task 0.6. If touch dies, wake on PC activity instead. The black overlay is the last fallback. The PWM mod stays possible with help ([09](09-kvm-control-hardware.md#screen-backlight-screen-power)). |
| R8 | **Wi-Fi**: power-save latency and drops on the Pi | Medium | Medium (late KVM updates, missed control requests) | Disable Wi-Fi power save ([02](02-raspberry-pi-setup.md) §2), DHCP reservation, agent retry with backoff. Status badge on the dashboard when Wi-Fi is down. |
| R9 | SD card wear or corruption from power loss | Medium (long-term) | Medium | Minimal writes, limited journald, optional overlay FS, USB SSD option. |
| R10 | Buck converter set wrong or sagging under load (Pi undervoltage, SD corruption) | ~~Medium~~ **Low** | High | **2026-11-24 (Phase 0):** 5 min of full CPU load showed **no under-voltage** (`get_throttled` bits 0/16 clear). Buck voltages weren't recorded. Was: Set the voltage with a meter before connecting; 5.1–5.2 V at the Pi; at least 3 A continuous; thick, short wires; fuse each rail; check `vcgencmd get_throttled` under load. The LRS-35-12's 36 W covers the Pi and display (about 28 W worst case); the KVM stays on its own adapter. |
| R14 | **Remote launch and key injection are code-execution paths** onto the PCs | Medium | High | Launchers and panels are **configured only on each PC**; the Pi sends only **ids**; the agent rejects unknown ids; agent token required; LAN-only. |
| R17 | Keystrokes land in the wrong window (focus changed just before the tap) | Medium | Medium | The agent re-checks the active profile and foreground window before `SendInput`, and refuses if they don't match; "Confirm" for destructive buttons (Leave meeting). |
| R18 | SC2 ignores injected chat typing (raw input, elevation), or some 2010-era cheat codes changed | Low–Med | Medium (SC2 panel) | Scan-code typing with a tuned delay; run SC2 non-elevated; Phase 5 spike verifies each code; codes are editable in `panels.json`. Single-player only, so there are no ToS concerns. |
| R19 | Zoom shortcuts only work when Zoom is focused | High | Low–Med | Enable Zoom's "global shortcut" options; `WindowExists` matching; v2 UI Automation for state. |
| R21 | **Teams shortcuts only work when Teams is focused**, and Windows may block the agent from bringing it to the front | High | Medium (Teams panel) | `Win+Alt+K` for mute (no focus needed); `"Focus": "Profile"` with restore for the rest; refuse with `NotForeground` rather than type into the wrong window; Phase 5 spike ([11](11-context-panels.md#microsoft-teams-caveats)) |
| R22 | `MicInUse` (microphone privacy records) misses a Teams call, or Windows changes the format | Low–Med | Medium | Fallback: a window-title regex, or UI Automation looking for the meeting controls |
| R20 | Panel flickers in and out on Alt-Tab | ~~Medium~~ **Low** | Low | ~1.5 s debounce (both ways); priority rules; `WindowExists` mode for meeting apps. **2026-11-25 (Phase 5):** built; a tap that arrives before the debounce catches up is refused unless the profile still matches at that moment. |
| R23 | ~~The Windows notification listener needs package identity and user consent~~ **Now: Windows' notification database is undocumented** and a Windows update could change it; Slack's toast format could change too | Medium | Medium (Slack feed) | **2026-11-25 (Phase 5B):** the database is read instead of using the listener (no package identity, admin or consent). The agent reports "Can't read Windows' notifications" rather than failing silently, and parses defensively (unparsable toasts are skipped). Fallbacks: the listener with a signed sparse package, or source B (Slack API). |
| R24 | Work Slack content reaching the Pi (privacy, employer policy) | Medium | Medium | Previews off by default on Work; the Pi keeps notifications in memory only; per-PC opt-out; nothing leaves Work without being turned on there |
| R25 | Claude Code limits come only from the **status line JSON**: no reading without a running session, Team and Enterprise may lack `rate_limits`, and managed settings may block the relay | Medium | Medium (Claude widget) | Show the reading's age; treat a passed `resets_at` as a reset; fall back to cost-only via OpenTelemetry; say clearly when limits are unavailable. **2026-11-25 (Phase 5B):** also, **only the `claude` CLI in a terminal draws a status line**; sessions hosted by VS Code or the desktop app never run it. A subscription without readings shows telemetry's sessions and this month's usage at API prices ("Usage est.") and says limits need a terminal session. Telemetry starts only in sessions begun after Connect. |
| R26 | Editing the user's `~/.claude/settings.json` (status line, telemetry env) breaks their setup | Low–Med | Medium | Opt-in Connect; wrap, don't replace, the existing status line; back up to `settings.json.ddbak`; Disconnect restores; never touch managed settings or an existing telemetry destination. **Built 2026-11-25 (Phase 5B)** with tests for wrap, reconnect, restore and managed settings. 🔬 Check on each PC that the wrapped status line (`ddstatus --tee \| (yours)`) still renders. |
| R27 | **The Pi overheats under sustained load** (bare board in an enclosure) | Low (accepted) | Medium (throttling, slow UI) | Found in Phase 0 (2026-11-24): 5 min of `stress-ng --cpu 4` on the bare board reached **84 °C** and hit the soft temperature limit (`throttled=0xe0008`), with no under-voltage. The dashboard idles at about 0.3 % CPU, so real use should stay cool, but fit a **heatsink** (or a heatsink case) and leave the enclosure vents open. Re-run the stress check after fitting. **With stick-on heatsinks: 83.2 °C**, soft limit still reached but no throttling. Next step if needed: a small 5 V fan, switched by `dtoverlay=gpio-fan`. **Accepted 2026-11-24:** not pursued, because the real load is tiny. |
| R28 | **The Work laptop's corporate policy blocks the agent** (unsigned exe in `%LOCALAPPDATA%`, Task Scheduler tasks, or a global hotkey) | ~~Low–Med~~ **Closed** | High for Work (no reports from Work) | **Closed 2026-11-25 (Phase 3.9):** installed on Work from the admin site's package with install.cmd, no policy problems. Was: The Phase 0.8 spike exe ran on Work without trouble. No admin rights needed; a Startup-folder shortcut if Task Scheduler is blocked; the Pi still infers "Work selected" when Home reports absent ([04](04-widgets.md#kvm-kvm-phase-3)). Checked in Phase 3.9. |
| R29 | **Windows blocks the agent from bringing a window to the front** (`IfRunning: Activate`, focus-stealing rules for background processes) | ~~Medium~~ **Low** | Low–Med (the app starts but stays behind) | **2026-11-25 (Phase 4):** a synthetic Alt press before `SetForegroundWindow` worked for Notepad on Home and Zoom on Work ("Brought Zoom to the front"); if Windows still refuses, the launcher launches instead. Was: Phase 4.3: try `AllowSetForegroundWindow`/`SetForegroundWindow` after the agent receives the command; fallbacks are a brief synthetic Alt key or `AttachThreadInput`; worst case it launches another instance or flashes the taskbar button. |
| R30 | **Core Audio quirks:** default-device changes (headset), exclusive-mode apps, or NAudio callbacks on a COM thread | Low–Med | Medium (slider out of step) | Phase 4.2: re-subscribe on `IMMNotificationClient` default-device changes, push full state after each change, test with the flyout and a headset. |
| R15 | All three devices on Wi-Fi: dropouts delay commands and reports | Medium | Medium | SignalR auto-reconnect; immediate "offline" feedback on the panel; Pi power-save off; set Windows networks to Private. |
| R16 | Mains wiring on the open-frame PSU | Low | High (safety) | Terminal cover or enclosure, earth connected, fused inlet, strain relief. |
| R12 | The optocoupler's output can't pull the button line low enough (polarity or voltage) | ~~Low–Med~~ **Closed** | Medium | **Closed 2026-11-24 (Phase 0.7):** a PC817C module (1 kΩ input, 3.3 V drive) pulls the button line (red +3 V, black) and gives 20/20 toggles at 200 ms. Was: Measure first. Fallback: AQY212 photoMOS or a relay module ([09](09-kvm-control-hardware.md)). |
| R13 | Admin site misconfiguration (bad settings break the dashboard) | Medium | Medium | Validate on save, keep `settings.json.bak`, provide an **Import/Restore** page. If `settings.json` is invalid at startup, fall back to the backup or defaults and show a banner. |
| R11 | Avalonia version changes break the DRM or touch behaviour | Low | Medium | Pin package versions; test upgrades on the Pi first. |

## Answered (2026-10-28)

| Question | Answer | Effect on the plan |
|---|---|---|
| PC operating systems | **Windows 11** (all) | Agent is Windows-only. No Linux or macOS detectors are planned. |
| Mounting | **Landscape** | 1480×320 layout as planned. 90° vs 270° depends on which edge the connectors face; set it during install, as a config value only. |
| Units | **°F, 12-hour** | Defaults |
| Weather location | **Latitude/longitude in config** | `Weather:Locations:desk` |
| Pi network | **Wi-Fi** | Power-save off, DHCP reservation, agent uses the IP |
| KVM names | **Home / Work** | Machine IDs `home` / `work` |
| Control | **Yes; KVM for sure** | New [09-kvm-control-hardware.md](09-kvm-control-hardware.md) (GPIO-driven button press), tap-to-switch widget, agent hotkey, a general "actions" pattern for future controls |
| Screen power | **Off when both PCs are asleep** | New Screen Power service, the agent reports display and sleep state, a backlight-control spike |
| KVM interface parts | **Phono cable + optocoupler purchased** | The optocoupler on GPIO17 is the main interface; photoMOS is the fallback |
| Power | **Mean Well PSU + buck converters**, separate rails for the Pi and display | Power section in [02](02-raspberry-pi-setup.md#power-mean-well--buck-converters) |
| Configuration | **Web page on the LAN** for location, time zone, and more | New [10-web-admin.md](10-web-admin.md) (Blazor admin site on port 80) |

## Answered (2026-10-29)

| Question | Answer | Effect on the plan |
|---|---|---|
| Backlight solder mod | ~~OK~~ **Withdrawn 2026-10-29**: the parts are too small to hand-solder | Screen-off through DPMS or a display power relay instead; no hardware dimming |
| Power supply | **Mean Well LRS-35-12** (12 V, 3 A, 36 W) | Power budget and mains-safety notes in [02](02-raspberry-pi-setup.md#power-mean-well-lrs-35-12--buck-converters); KVM stays on its own adapter |
| KVM cable | **3.5 mm TRS male plug, bare-wire end** | T/R/S mapping and status-line check in [09](09-kvm-control-hardware.md) |
| PC networking | **Both on Wi-Fi** | No Wake-on-LAN; SignalR reconnect handling |
| More controls | **Volume, mute, and program launchers, customisable for each PC** | Agent command channel, PC Controls widget, admin PC Controls page, Phase 4 |

## Answered (2026-10-29, later)

| Question | Answer | Effect on the plan |
|---|---|---|
| KVM ports | **Port 1 = Home, Port 2 = Work** | Config defaults |
| Buck converters | **5 A for the Pi, 3 A for the display** | Both have good headroom |
| Launcher configuration | **Configured on each PC** | The admin site's editing and approval flow is dropped; the admin view is read-only |
| New feature | **Context-aware slide-in panels** (StarCraft, Zoom controls) | New [11-context-panels.md](11-context-panels.md), Phase 5 |
| StarCraft II panel | **Cheat codes**; casual single-player, not ranked | Grouped cheats template, `Chat` action, `Toggle` and `Confirm` buttons |

## Still open

1. **Zoom buttons:** is the list in [11](11-context-panels.md) right? Do you also want reactions (they need extra shortcuts or UI Automation)?
2. **Teams buttons:** is mute, camera, share, raise hand, blur and leave the right set? Do you want the incoming-call (Accept / Decline) panel?
3. **Slack:** which workspaces are on which PC? Is the Windows-notifications source acceptable, or do you want the Slack API (it may need your Slack admin's approval on Work)? Should previews be on for Home?
4. **Claude Code:** how is each PC signed in (subscription, API key, gateway, cloud)? Do Home and Work use the same Claude account? For API mode, what monthly budget should Work show?
5. **GitHub widget scope (future):** a personal account, an organisation, or specific repos? Which matters most: PRs to review, CI status, or contribution activity?

## Decisions log

| Date | Decision | Notes |
|------|----------|-------|
| 2026-10-27 | Avalonia + DRM on Pi OS Lite, single-process host with embedded Kestrel | Initial plan |
| 2026-10-27 | KVM selection via USB presence agents that push to the Pi | Validate in Phase 0 |
| 2026-10-28 | Agent is a **per-user tray app** started at logon (not a Windows Service) | Needed for display-state detection (Modern Standby), the global hotkey, and future media controls |
| 2026-10-28 | KVM control by **simulating the external controller button** with GPIO17 and a photoMOS relay, with closed-loop confirmation | The switch has no hotkeys or serial control |
| 2026-10-28 | Screen turns off when all PCs are Asleep, DisplayOff, or Offline; touch wakes it temporarily | Backlight mechanism decided in Phase 0 |
| 2026-10-28 | **Blazor Server admin site** in the same process on port 80; settings in `/var/lib/deskdashboard/settings.json` with live reload | Time zone and reboot through D-Bus + polkit; Wi-Fi settings deliberately excluded |
| 2026-10-28 | Separate 5 V rails from a Mean Well PSU through buck converters | Optocoupler keeps the KVM signal isolated |
| 2026-10-29 | ~~Screen-off and dimming through Waveshare's PWM backlight mod on GPIO18~~ | Superseded the same day (below) |
| 2026-10-29 | **No fine soldering: PWM mod shelved.** Screen-off by A: DRM DPMS, else B: a relay on the display 5 V (GPIO22), chosen in Phase 0. Brightness set once on the panel; night mode is a software palette | The backlight driver's 0603/SOT23-6 parts are too small to hand-solder |
| 2026-11-24 | **Display mode:** `video=HDMI-A-1:320x1480,rotate=90` with no `M`/refresh, so the EDID mode (57.68 Hz) is used | Phase 0.4. `M@60` built a CVT mode with wrong blanking |
| 2026-11-24 | **Rotation:** strategy A (`DrmOutputOptions.Orientation`), `Display:Rotation` = **270**, touch board's Rotate Touch at factory, no udev rule | Phase 0.5. Avalonia rotates touch itself; its 90 is opposite to the console's |
| 2026-11-24 | **Screen off: DRM DPMS from inside the app**, tap to wake; no relay | Phase 0.6. Backlight dark, touch alive; the board is back-powered via touch USB |
| 2026-11-25 | **After DPMS on, check rendering and kick a lost page flip** (restart if still stuck); DPMS off waits 300 ms | Avalonia 12.1.6 waits with no timeout for the flip of a frame drawn while dark, freezing the picture (Phase 6). Revisit if Avalonia adds a timeout or a blanking API |
| 2026-11-24 | **KVM control: PC817C optocoupler module** on GPIO17 (replaces the photoMOS plan), 200 ms pulse, ≥ 3 s between presses, 5 s confirmation window, no status line | Phase 0.7. 20/20 toggles; 50 ms fails, 100 ms works |
| 2026-11-24 | **KVM detection:** present if any of `05E3:0610` (KVM hub), `046D:C52B`, `1A2C:4324` is present (both PCs), 1 s debounce. **Asleep = display off** on both PCs (plus Suspend where it arrives) | Phase 0.8. Work is Modern Standby (S0, Network Connected) and sends no Suspend |
| 2026-11-24 | **Admin site as built:** MudBlazor 9.12.0; login and first-run setup are static SSR forms; cookie auth (30-day sliding), login rate limit 5/min; data-protection keys in the data dir | Phase 2.7 |
| 2026-11-25 | **Workstation GC** for the App (the Web SDK defaults to Server GC); memory judged by heap + GPU buffers (~120 MB), not raw RSS (~300 MB, mostly mapped libraries) | Phase 2.10 |
| 2026-11-25 | **Overlays fade in** over 160 ms (opacity only) and close instantly; the 250 ms slide stays for context panels | Phase 2.10, after the panel check showed no animation |
| 2026-11-25 | **One agent token per machine** instead of a shared secret | Phase 3 plan: the token identifies the machine, and each PC can be rotated alone |
| 2026-11-25 | **KVM switching as built:** lockout 3000 ms, confirm window 8 s, at most 2 presses, one request at a time; Suspend/Shutdown offline at once and Suspend stays Asleep; Unknown carries the last known PC | Phase 3; confirmations measured at 3.8–5.0 s |
| 2026-11-25 | **Agent distribution:** a per-PC zip from the admin KVM page (self-contained single-file exe, install.cmd, config); per-user Task Scheduler task with laptop-safe settings | Phase 3.9; no admin rights or file copying needed on the Work laptop |
| 2026-11-25 | **PC Controls as built:** page 2 with swipe (compositor-animated, 60+ fps on the Pi), commands as SignalR client results with the PC's own answer, Core Audio through a thin COM interop (not NAudio), launchers only by id from each PC's own launchers.json | Phase 4 |
| 2026-11-25 | **The agent installs itself** (double-click `KvmAgent.exe`; Task Scheduler COM API), no scripts in the package; agent builds report `0.1.0+<short commit>` | Work's SentinelOne quarantined the old `install.cmd`; IT approved the agent |
| 2026-11-25 | **Hotkey switches wait for the keys to be released**, and modifiers still down when the keyboard returns are released | Stuck Ctrl/Alt/Win after a switch (found on the panel) |
| 2026-10-29 | **SignalR agent hub** for two-way Pi ↔ PC messaging (agent connects outbound) | HTTP report endpoint kept as a fallback |
| 2026-10-29 | **Launchers and context panels are configured only on each PC** (`launchers.json`, `panels.json`, tray editor); the Pi sends only ids | Security boundary; replaces the earlier admin-proposal idea |
| 2026-10-29 | **Context panels:** matched on the PC by process and title, with Foreground or WindowExists modes and priority; slide-in layer on the Pi | Shares the action model with launchers |
| 2026-11-24 | **Design system and mockups** in [design/](design/README.md). Home layout is Clock 400 · Weather * · KVM 360. "Fill means confirmed" for the KVM. Night mode is a warm, low-luminance palette on pure black | Draft; validate legibility, contrast and motion on the real panel in Phase 1 |
| 2026-11-24 | **Microsoft Teams context panel** (new Teams only): `MicInUse` matching, `Win+Alt+K` for mute, and focus-then-restore for the other shortcuts; optional incoming-call panel; button `Style` (Positive/Danger) | Teams has no global shortcuts and its window titles are unreliable |
| 2026-11-25 | **Context panels as built (Phase 5):** panels.json beside launchers.json (per user); the "still in front" check only for Foreground profiles (and after `Focus: Profile`); every tap re-checks the match; swipe right turns back a page, dismisses on the first | Zoom on Work and SC2 on Home passed; Teams carried |
| 2026-11-25 | **Slack and Claude Code as built (Phase 5B):** Slack from Windows' notification database (read-only), not the listener; settings per PC in integrations.json; `ddstatus.exe` relay piped in front of the user's own status line; a localhost OTLP receiver for cost; a subscription without limit readings falls back to telemetry at API prices | No package identity or admin needed; VS Code sessions draw no status line. Exit test carried |
| 2026-11-24 | **Slack notifications** through the agent: Windows notification listener by default, Slack API optional; previews off by default; in memory only on the Pi. **Claude Code usage** from the status line relay (limits) plus optional OpenTelemetry (cost), with the mode from `claude auth status`; new Phase 5B and a third "Work" page | The status line is the only documented source of the 5-hour and weekly limits; Slack admin approval isn't needed for the default source |
| 2026-11-24 | **`Theme.axaml` is generated** from the mockups' `tokens.css` by `tools/gen-theme.cs` (a .NET 10 single-file app), with a `--check` mode for the build. The Night variant is a C# `ThemeVariant` referenced with `x:Static` | One source for the mockups and the app, so they can't drift. Avalonia rejects custom variant names as string keys |
