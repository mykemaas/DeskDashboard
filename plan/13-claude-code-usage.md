# 13: Claude Code Usage Widget

## Goal

A widget showing Claude Code usage for **each PC**, in the form that matches how Claude Code is signed in on that PC:

| How the PC is signed in | The widget shows |
|---|---|
| **Claude subscription** (Pro, Max, Ultra; Team and Enterprise seats 🔬) | **Current session** (rolling 5-hour window) and **weekly** limit: % used and reset time |
| **Claude apps gateway with a spend limit** | **Spent of limit** for the period, exactly as the gateway reports it |
| **API key or Console billing** (`ANTHROPIC_API_KEY`, `apiKeyHelper`) | **Spent of budget** for the month, estimated from this PC's usage, against a budget you set |
| **Bedrock, Vertex or Foundry** | The same as API key, labelled with the platform. Exact spend lives in that cloud's billing console. |

Every mode also shows **active sessions**: the ones that have been used in the last few minutes, with model, context-window % and session cost.

## What Claude Code exposes (checked against the docs, 2026-11-24)

| Source | Documented? | Gives us | Notes |
|---|---|---|---|
| **Statusline JSON** (stdin of a custom `statusLine` command) | Yes ([statusline](https://code.claude.com/docs/en/statusline.md#available-data)) | `rate_limits.five_hour` and `rate_limits.seven_day` (`used_percentage`, `resets_at` in epoch seconds); `rate_limits.spend_limit` (gateway only: `used_percentage`, `used_usd`, `limit_usd`, `period`, `resets_at`); `cost.total_cost_usd` (an estimate at list price); `session_id`, `session_name`, `model`, `context_window.used_percentage` | **The only documented source of the 5-hour and weekly limits.** `rate_limits` appears for Pro, Max and Ultra, and only after the session's first API response. Each window can be missing on its own. Updates only while an interactive session is running. |
| **`claude auth status`** | Yes ([cli-reference](https://code.claude.com/docs/en/cli-reference.md)) | JSON with `authMethod`: `claude.ai`, `oauth_token`, `api_key`, `api_key_helper`, `third_party`, `none` | Decides the mode. It doesn't say which subscription tier. |
| **OpenTelemetry** | Yes ([monitoring-usage](https://code.claude.com/docs/en/monitoring-usage.md)) | `claude_code.cost.usage` (USD), `claude_code.token.usage`, `claude_code.session.count`; `claude_code.api_request` events with `cost_usd` and tokens | Cost and tokens for every session, including headless ones. **No limit data.** Settable through `env` in `~/.claude/settings.json`. |
| `/usage` command | Interactive only | The plan usage bars, usage-credit spend against limit (Team and Enterprise) | No machine-readable output is documented, so we don't scrape it |
| `~/.claude/stats-cache.json`, session transcripts (`.jsonl`) | Format undocumented, "changes between versions" | — | Not used |
| `~/.claude/.credentials.json` | — | — | **Never read.** It holds live tokens. |
| Usage and Cost Analytics API (Admin) | Yes | Organisation spend by product and actor | Needs an admin or `read:analytics` key, and lags 1–24 h. Optional source for spend mode only. |

## How the agent collects it

```mermaid
flowchart LR
    CC["Claude Code sessions<br/>on this PC"] -- "stdin JSON on every update" --> SL["ddstatus.exe<br/>(statusLine command)"]
    SL -- "named pipe" --> Agent["KvmAgent<br/>ClaudeUsageCollector"]
    SL -- "prints the user's own<br/>status line unchanged" --> CC
    CC -- "OTLP http/json (optional)" --> OTLP["Agent's local OTLP receiver<br/>127.0.0.1:4318"]
    OTLP --> Agent
    Auth["claude auth status<br/>(every 10 min)"] --> Agent
    Agent -- "ClaudeUsage (numbers only)" --> Pi["Pi: ClaudeUsageService"]
```

### 1. Statusline relay (main source)

- When you turn it on in the agent editor (**Claude Code → Connect**), the agent sets `statusLine` in `%USERPROFILE%\.claude\settings.json` to a tiny relay, `ddstatus.exe`.
  - The relay is a trimmed single-file exe that starts in about 30 ms (NativeAOT would be ~10 ms but needs the C++ build tools). A status line runs often.
  - **Your existing status line keeps working.** If one was configured, the agent saves it, and the new command runs it *after* the relay in the same shell: `"…/ddstatus.exe" --tee | (your command)`; the relay passes stdin through. Disconnecting puts the original setting back. *(As built, Phase 5B; the plan had the relay start the command itself, which means guessing Claude Code's shell.)*
  - The relay sends the JSON to the agent over a named pipe (`\\.\pipe\DeskDashboard.ClaudeStatus`), fire-and-forget, so a missing agent never slows Claude Code down.
- The agent keeps the latest reading per session and for the account:
  - **Limits** (`five_hour`, `seven_day`, `spend_limit`) are account-wide, so the newest reading from any session wins.
  - **Sessions** are kept for 10 minutes after their last update ("active"). Each one carries its name, model, context % and cost.
- **Only the `claude` CLI in a terminal draws a status line** (found in Phase 5B). Sessions hosted by the VS Code extension or the desktop app never run it, so they give no limit readings. A subscription PC without readings shows telemetry's active sessions and this month's usage valued at API prices ("Usage est.", labelled), and says limits need a terminal session.
- **If managed settings set `statusLine`** (common on work PCs), the relay can't be installed. The agent detects this and falls back to OpenTelemetry alone, so the widget shows cost but no limits for that PC, and says so.

### 2. OpenTelemetry (optional, for cost)

- **Connect** can also add to `~/.claude/settings.json`'s `env`: `CLAUDE_CODE_ENABLE_TELEMETRY=1`, `OTEL_METRICS_EXPORTER=otlp`, `OTEL_LOGS_EXPORTER=otlp`, `OTEL_EXPORTER_OTLP_PROTOCOL=http/json`, and `OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4318`.
- The agent runs a minimal **OTLP/HTTP JSON receiver** on localhost only. It sums `claude_code.api_request` costs per session, per day and per calendar month.
- It keeps the data flowing **through the agent**, so the PC still decides what leaves it. Attributes like `user.email` and prompt text never go to the Pi.
- It covers headless (`claude -p`) runs too, which have no status line, and VS Code and desktop app sessions.
- Claude Code reads `env` only when a session starts: sessions already running at Connect send nothing until they're restarted (on Home, telemetry arrived after restarting VS Code).
- If telemetry is already configured to go somewhere else (an employer's collector, through managed settings), the agent doesn't touch it, and spend mode uses the status line's `cost.total_cost_usd` instead.

### 3. Choosing the mode

`claude auth status` runs every 10 minutes and whenever the relay reports a new session:

| `authMethod` | Mode |
|---|---|
| `claude.ai`, `oauth_token` | **Subscription.** If the status line carries `spend_limit` instead of windows, **Gateway spend**. |
| `api_key`, `api_key_helper` | **API spend** |
| `third_party` | **Cloud spend** (Bedrock, Vertex or Foundry) |
| `none` | **Not signed in** |

`Claude:Mode` in the agent config overrides the detection.

### Spend and budget in API mode

- **Spent:** this PC's Claude Code cost this calendar month, summed from OpenTelemetry (or the status line). It's an **estimate at list price**, and it only covers this PC, so the widget always labels it "est.".
- **Budget:** a monthly amount you enter in the agent editor (`Claude:MonthlyBudgetUsd`). The widget calls it a *budget*, not a *limit*, because the real limits are set in the Console and can't be read without an admin key.
- **Optional exact spend:** if you have an Admin API key (Console) or a `read:analytics` key (Enterprise), the agent can query the Usage and Cost Analytics API for your own usage (`product` = Claude Code, filtered to your actor) every 15 minutes. That's exact but 1–24 hours behind, so the widget shows "exact as of 6:00 AM" plus today's estimate on top. The key stays on that PC, encrypted with DPAPI.

## Freshness and resets

The numbers only change when Claude Code runs on that PC, but subscription limits are **shared** with Claude on the web, the desktop app and the other PC. So:

- Every reading shows its age ("as of 14 min ago") once it's older than 5 minutes.
- **After a window's `resets_at` passes**, the widget shows that window as reset (0%, "reset at 3:40 PM"), muted until a new reading arrives. A window resets on schedule whatever happened elsewhere.
- **Same account on both PCs:** if the admin site's **"Home and Work use the same Claude account"** is on, the Pi merges the two PCs' limit readings and always shows the newest. The widget then shows one shared pair of meters, plus each PC's active sessions.

## Widget (`claude-usage`)

Lives on the **Work page** (page 3), 620 px wide, one row per PC (like the KVM buttons). Mockups: [design/mockups/11-claude-code.html](design/mockups/11-claude-code.html).

| Mode | Row content |
|---|---|
| Subscription | Two meters: **Session** (5 h) and **Week**: % used, a bar, "resets 3:40 PM" or "resets Mon 9:00 AM". Model-specific weekly limits aren't in the status line JSON, so they aren't shown. |
| Gateway spend | One meter: **$42.10 of $100** · monthly · resets Dec 1 |
| API or cloud spend | One meter: **$18.40 est. of $50 budget** · November, plus "today $2.10" |
| Not connected / not signed in | One line saying what to do ("Connect Claude Code in the agent's editor") |

- **Thresholds:** a bar turns `--warn` at 75% and `--danger` at 90%. A row whose session window is at 90% or more also shows a small badge on that PC's KVM button, so you notice before you hit the limit.
- **Active sessions:** a small "2 active" chip on the row. Tap the widget for the detail overlay: every active session with name, model, context % and cost, the data source, and the reading's age.
- **Compact variant** (`claude-usage-mini`, 300 px): one PC (the selected one), session and week meters only. It fits in place of the KVM column on the home page, if you prefer.

## Contracts

```csharp
enum ClaudeMode { Subscription, GatewaySpend, ApiSpend, CloudSpend, NotSignedIn, NotConnected }

record UsageWindow(double UsedPercent, DateTimeOffset ResetsAt);
record SpendReading(decimal UsedUsd, decimal? LimitUsd, string Period, bool IsEstimate,
                    string LimitSource, DateTimeOffset? ExactAsOf);  // LimitSource: "gateway" | "budget" | "none"
record ClaudeSessionDto(string SessionKey, string? Name, string Model, double ContextPercent,
                        decimal CostUsd, DateTimeOffset LastActivity);   // SessionKey: a hash of session_id

record ClaudeUsageDto(string MachineId, ClaudeMode Mode, string? Platform, DateTimeOffset AsOf,
                      UsageWindow? Session, UsageWindow? Week, SpendReading? Spend,
                      IReadOnlyList<ClaudeSessionDto> ActiveSessions, string Sources);  // e.g. "statusline+otel"

// Agent → Pi (hub): ClaudeUsage(ClaudeUsageDto), sent on change, at most every 10 s
```

## Risks and unknowns

- 🔬 **Team and Enterprise seats:** the docs list `rate_limits` only for Pro, Max and Ultra, though Team and Enterprise seats have the same kind of windows. If the field is absent, those PCs show cost and sessions but no meters.
- The status line's field set can change between Claude Code versions. The relay is defensive: unknown or missing fields just mean "no reading".
- Editing the user's `settings.json` is opt-in, it keeps a backup (`settings.json.ddbak`), and Disconnect restores it.
- More: R25 and R26 in [08](08-risks-and-open-questions.md).
