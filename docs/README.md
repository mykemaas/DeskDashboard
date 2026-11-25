# DeskDashboard docs

How to build, set up and maintain the desk panel. These pages say **what to do**. For **why** it's built this way, follow the links into [plan/](../plan/README.md), which is the design record.

| Doc | What it covers |
|---|---|
| [pi-setup.md](pi-setup.md) | Flash the Pi, set up the display and touch, deploy the app, first-run admin password, where settings live, screen power and night mode |
| [power-wiring.md](power-wiring.md) | The Mean Well supply, the two buck converters, fuses and earth, and checking the Pi isn't under-volted |
| [kvm-interface.md](kvm-interface.md) | The 3.5 mm cable and optocoupler that let the Pi press the KVM's button on GPIO17, and how to test it |
| [agent-install.md](agent-install.md) | Installing the Windows agent on Home and Work, its command line, launchers and panels, and the Slack and Claude Code integrations |
| [adding-a-widget.md](adding-a-widget.md) | Writing a new widget: options, view model, view, registration, layout and tests |

## Where the reasoning lives

| Topic | Plan doc |
|---|---|
| Overall architecture, processes and data flow | [plan/01-architecture.md](../plan/01-architecture.md) |
| Pi setup as verified in Phase 0 | [plan/02-raspberry-pi-setup.md](../plan/02-raspberry-pi-setup.md) |
| Dashboard app: rotation, touch, layout config | [plan/03-dashboard-app.md](../plan/03-dashboard-app.md) |
| Widgets and screen-power rules | [plan/04-widgets.md](../plan/04-widgets.md) |
| The Windows agent | [plan/05-kvm-agent.md](../plan/05-kvm-agent.md) |
| Build, deploy, config layering | [plan/06-deployment-and-operations.md](../plan/06-deployment-and-operations.md) |
| Risks and the decisions log | [plan/08-risks-and-open-questions.md](../plan/08-risks-and-open-questions.md) |
| KVM control hardware and screen-off options | [plan/09-kvm-control-hardware.md](../plan/09-kvm-control-hardware.md) |
| Web admin site | [plan/10-web-admin.md](../plan/10-web-admin.md) |
| Context panels | [plan/11-context-panels.md](../plan/11-context-panels.md) |
| Slack | [plan/12-slack.md](../plan/12-slack.md) |
| Claude Code usage | [plan/13-claude-code-usage.md](../plan/13-claude-code-usage.md) |
| Measurements from the hardware spikes | [plan/phases/phase-0-hardware-spikes.md](../plan/phases/phase-0-hardware-spikes.md) |
| What each phase built and tested | [plan/phases/README.md](../plan/phases/README.md) |

For developing on Windows (running the app in a window, tests, regenerating the theme), see the repo [README](../README.md).
