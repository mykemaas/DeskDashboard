---
title: "The agent's shutdown must not await on the UI thread after Avalonia's loop ends"
author: Mike
date: 2026-11-27
branch: main
cost: { minutes: 42, tokens: 1039347 }
id: l-476d9f18
scope: repo
status: active
src: agent
touches:
  - plan/phases/phase-8-agent-redesign.md
  - plan/05-kvm-agent.md
  - plan/08-risks-and-open-questions.md
  - plan/10-web-admin.md
  - plan/agent-design/README.md
  - Directory.Packages.props
  - src/DeskDashboard.KvmAgent/AgentWindow.cs
  - src/DeskDashboard.KvmAgent/DeskDashboard.KvmAgent.csproj
---

## Decided
After `AgentApp.Run` returns (Avalonia's loop has ended), the agent's clean-up runs on the thread pool, never awaited on the UI thread. That thread's SynchronizationContext is still Avalonia's dispatcher, which no longer runs, so `DisposeAsync().AsTask().GetAwaiter().GetResult()` there waits forever. A background thread then calls Environment.Exit after 3 s in case anything else holds the process. A named event (Local\DeskDashboard.KvmAgent.Stop, `KvmAgent.exe stop`) asks a running agent to exit cleanly; the installer signals it before killing.

## Watch out
The hang was invisible for a day: updates still worked because the installer kills the old agent, so only Exit and Settings › Restart showed it (Restart's new copy found the old one still holding the single-instance mutex and quit). If "KvmAgent stopped" is missing from the log after an exit, look for an await on the UI thread after the loop.

## In the code
- src/DeskDashboard.KvmAgent/Program.cs: the end of Run (clean-up, deadline, last-resort exit), StopEventName, `stop`.
- src/DeskDashboard.KvmAgent/Installer.cs: AskToStop, used by StopRunning.
