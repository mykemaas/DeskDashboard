# Phases

Detailed, working plans for each roadmap phase. The roadmap ([../07-roadmap.md](../07-roadmap.md)) says **what** each phase delivers. A phase doc here says **how**: ordered tasks, exact steps, what to record, and when it's done.

## Status

| Phase | Doc | Status | Started | Finished |
|---|---|---|---|---|
| 0: Hardware and feasibility spikes | [phase-0-hardware-spikes.md](phase-0-hardware-spikes.md) | ✅ Done | 2026-10-29 | 2026-11-24 |
| 1: Skeleton, Clock, boot-to-dashboard | [phase-1-skeleton-clock.md](phase-1-skeleton-clock.md) | ✅ Done (offline boot and design checklist carried to Phase 2) | 2026-11-24 | 2026-11-24 |
| 2: Weather, touch framework, admin site basics | [phase-2-weather-touch-admin.md](phase-2-weather-touch-admin.md) | ✅ Done (night-palette checks carried to Phase 6) | 2026-11-24 | 2026-11-25 |
| 3: KVM detection, agent, control | [phase-3-kvm.md](phase-3-kvm.md) | ✅ Done | 2026-11-25 | 2026-11-25 |
| 4: PC Controls | [phase-4-pc-controls.md](phase-4-pc-controls.md) | ✅ Done (headset check outstanding) | 2026-11-25 | 2026-11-25 |
| 5: Context panels | [phase-5-context-panels.md](phase-5-context-panels.md) | ✅ Done (Teams spike and test carried) | 2026-11-25 | 2026-11-25 |
| 5B: Slack and Claude Code usage | [phase-5b-slack-claude.md](phase-5b-slack-claude.md) | ✅ Done (exit test and `rate_limits` spike carried) | 2026-11-25 | 2026-11-25 |
| 6: Screen power, multi-page, polish | [phase-6-screen-power-polish.md](phase-6-screen-power-polish.md) | ✅ Done (idle CPU with the screen on carried to Phase 7) | 2026-11-25 | 2026-11-25 |
| 7: Hardening and CI | [phase-7-hardening-ci.md](phase-7-hardening-ci.md) | ✅ Done | 2026-11-25 | 2026-11-25 |
| 8: Agent redesign | [phase-8-agent-redesign.md](phase-8-agent-redesign.md) | ✅ Done | 2026-11-25 | 2026-11-27 |
| 9: Calendar / next meeting | [phase-9-calendar.md](phase-9-calendar.md) | 🚧 In progress (exit test to run) | 2026-11-27 | |
| 10: Wi-Fi recovery on the panel | [phase-10-wifi-recovery.md](phase-10-wifi-recovery.md) | 🚧 In progress (built; panel test to run) | 2026-12-09 | |

Status key: ⏳ Not started · 📝 Planned (doc written) · 🚧 In progress · ✅ Done · ⏸ Blocked

## How phase docs work

1. **Before a phase starts:** write `phase-N-<slug>.md` from the template below. Turn the roadmap bullets into ordered tasks with concrete steps.
2. **While working:**
   - Tick the checkboxes.
   - Fill in the **Results** tables with real measurements and values, not "worked".
   - Add problems and their fixes to **Notes and surprises**.
3. **When the phase finishes,** update the plan so it describes reality:
   - Set the status, start date and finish date in the table above.
   - Update the plan documents listed in the phase's **"Docs to update"** section, replacing 🔬 *verify* markers with the verified values.
   - Add the decisions to the decisions log in [../08-risks-and-open-questions.md](../08-risks-and-open-questions.md), and close or adjust the risks.
   - Tick the matching items in [../07-roadmap.md](../07-roadmap.md).
   - Write the next phase's doc. Whatever this phase learned usually changes it.

## Template

```markdown
# Phase N: <Name>

**Status:** 📝 Planned · **Roadmap:** [07-roadmap.md § Phase N](../07-roadmap.md)

## Goal
## Prerequisites
## Task order (mermaid flowchart of dependencies)
## Tasks
### N.1 <Task>
**Why:** … **Steps:** … **Record:** … **Done when:** …
## Results
## Decisions made
## Notes and surprises
## Exit criteria
## Docs to update when done
```
