---
title: "Claude Code limits need the status line relay, and a project's own status line hides it"
author: Mike
date: 2026-11-26
branch: main
cost: { minutes: 18, tokens: 134916 }
id: l-4974eff5
scope: repo
status: active
src: agent
touches:
  - src/DeskDashboard.KvmAgent/Integrations/IntegrationStatus.cs
  - src/DeskDashboard.KvmAgent/Ui/IntegrationsPage.cs
  - src/DeskDashboard.StatusRelay/Program.cs
  - tests/DeskDashboard.KvmAgent.Tests/IntegrationStatusTests.cs
  - plan/phases/phase-8-agent-redesign.md
  - src/DeskDashboard.KvmAgent/Integrations/ClaudeConnector.cs
  - src/DeskDashboard.KvmAgent/Integrations/SlackCollector.cs
  - src/DeskDashboard.KvmAgent/Program.cs
  - src/DeskDashboard.KvmAgent/Ui/AgentUi.cs
  - src/DeskDashboard.KvmAgent/Ui/AgentUiHost.cs
---

## Decided
Claude Code's session and week limits reach the panel only through the status line relay (ddstatus.exe). A project's own status line, in its .claude/settings.local.json or settings.json, wins over the user's ~/.claude/settings.json, so in such a project the relay never runs and the panel gets no limits, while cost events (OpenTelemetry, set in the user's env) still arrive. Trail's statusline (node .trail/statusline.cjs in settings.local.json) is a common case. The agent finds those projects from ~/.claude.json's "projects" and, on a click, puts the relay in front of their command in each project's settings.local.json (never the committed settings.json); Disconnect restores them.

## Watch out
"Connected" plus cost events arriving does not mean the status line runs. The relay writes %LOCALAPPDATA%\DeskDashboard\KvmAgent\ddstatus-last.txt on every run; no file means Claude Code never ran it. Feeding the relay a sample JSON by hand proves the relay-to-agent pipe, not Claude Code. ~/.claude.json lists the same folder twice with different casing.

## In the code
- src/DeskDashboard.StatusRelay/Program.cs: Mark() writes the last-run note.
- src/DeskDashboard.KvmAgent/Integrations/ClaudeConnector.cs: ProjectStatusLines, ConnectProjects, DisconnectProjects.
- src/DeskDashboard.KvmAgent/Integrations/IntegrationStatus.cs: RelayRun and NoLimits explain missing limits.
