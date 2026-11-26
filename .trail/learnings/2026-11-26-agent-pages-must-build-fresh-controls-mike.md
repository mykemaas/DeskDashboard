---
title: "Agent pages must build fresh controls on every rebuild, and UI exceptions must not end the agent"
author: Mike
date: 2026-11-26
branch: main
cost: { minutes: 1, tokens: 955 }
id: l-faac1619
scope: repo
status: active
src: agent
touches:
  - src/DeskDashboard.KvmAgent/Ui/PanelsPage.cs
  - src/DeskDashboard.KvmAgent/Ui/LaunchersPage.cs
  - src/DeskDashboard.KvmAgent/Ui/AgentUi.cs
---

## Decided
The agent's code-built Avalonia pages rebuild their content often (switching panels, tabs, undo). Every rebuild creates new controls; a control kept in a field is reused only if it's placed once and never re-added. An unhandled exception on Avalonia's UI thread ends the whole agent process (KVM reports, hotkey, panels all stop), so the app marks UI-thread exceptions handled and logs them.

## Watch out
"The Control already has a parent" crashes the agent when a page re-adds a field control (a preview, a list) into a new container while the old container still holds it. Taking the old container out of the tree doesn't detach its children. Recreate the control, or build the container once and cache it.

## In the code
- src/DeskDashboard.KvmAgent/Ui/PanelsPage.cs: ButtonsTab creates `_preview` and `_buttonList` fresh each time.
- src/DeskDashboard.KvmAgent/Ui/LaunchersPage.cs: the split view is built once (`_split`).
- src/DeskDashboard.KvmAgent/Ui/AgentUi.cs: `Dispatcher.UIThread.UnhandledException` → host.ReportUiError (logged), Handled = true.
- tests/DeskDashboard.KvmAgent.Tests/AgentUiTests.cs: headless tests open every panel, tab and button, and empty and refill Launchers; they fail on this bug.
