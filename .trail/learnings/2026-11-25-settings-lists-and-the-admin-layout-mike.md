---
title: Settings lists and the admin Layout page
author: Mike
date: 2026-11-25
branch: main
cost: { minutes: 1, tokens: 3575 }
id: l-7348748c
scope: repo
status: active
src: agent
touches:
  - "src/DeskDashboard.Core/Layout/DashboardLayout.cs#ActiveSection"
  - "src/DeskDashboard.Core/Settings/SettingsStore.cs#RemoveSectionAsync"
---

Never save a list from the admin site over a list that appsettings.json also ships: .NET configuration merges arrays by index across files, so saving 2 pages over the shipped 3 leaves the shipped page 3 in place. That's why the admin Layout page saves a separate CustomLayout section (DashboardLayout.ActiveSection prefers it when it has Pages) and Reset to default removes it with SettingsStore.RemoveSectionAsync. Kvm:Machines only works because the count always matches. Also: configuration reads JSON true back as the string "True", so LayoutDraft.FromConfiguration normalises booleans before the options form compares them.
