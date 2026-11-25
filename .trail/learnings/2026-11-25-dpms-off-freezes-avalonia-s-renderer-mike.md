---
title: "DPMS off freezes Avalonia's renderer"
author: Mike
date: 2026-11-25
branch: main
cost: { minutes: 10, tokens: 48618 }
id: l-7ab79a19
scope: repo
status: active
src: agent
touches:
  - "src/DeskDashboard.App/Screen/Dpms.cs#KickFlip"
  - src/DeskDashboard.App/Views/ScreenLayer.cs
  - src/DeskDashboard.App/Screen/ScreenPowers.cs
---

Any frame Avalonia 12.1.6 draws while DRM DPMS is off freezes the picture for good: DrmOutput.RenderSession.Dispose ignores drmModePageFlip's result and polls the DRM fd with no timeout for the flip event, and a DPMS-off CRTC rejects the flip. Input keeps working, so it looks like touch hits an invisible screen. The clock's minute tick is enough to trigger it, so the Phase 0 spike (nothing changed while dark) never showed it. Fixed by ScreenLayer.CheckRendering: after DPMS on, RequestAnimationFrame; no frame within 600 ms means stuck, so Dpms.KickFlip flips the CRTC to its current fb on Avalonia's own fd (Avalonia's handler accepts any flip event), then a one-frame full-screen repaint replaces the stale picture; restart the app if still stuck. Don't try to stop rendering while dark instead: there is no public API for it. Re-check if Avalonia is upgraded (a timeout or blanking API would make this unnecessary).
