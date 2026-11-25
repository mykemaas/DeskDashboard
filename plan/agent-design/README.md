# Agent design: the PC agent's tray, window and setup

A redesign of the Windows agent's UI (`DeskDashboard.KvmAgent`): the tray icon and menu, a new status flyout, one main window replacing the "Launchers & Panels" editor, a settings page for everything that's hand-edited today, and a setup wizard. The panel's own design is in [../design/](../design/README.md); this is its desktop sibling.

**Status:** 📝 Draft for review (2026-11-25). Nothing here is built. It needs your decisions in [§ Decisions to make](#decisions-to-make) before it becomes a phase.

## Mockups

Open [mockups/index.html](mockups/index.html) in a browser (no build; works from disk). Each page has **Light / Dark** and **Home / Work** switches at the top: the window follows Windows' light or dark setting, and its accent is *this PC's* colour from the panel (blue on Home, amber on Work).

| Page | Shows |
|---|---|
| [01-tray.html](mockups/01-tray.html) | Tray icon states, the new left-click **status flyout**, the right-click menu, Windows notifications |
| [02-overview.html](mockups/02-overview.html) | **Overview**: this PC, both PCs on the KVM, the Pi link, what's on the panel now, quick actions with feedback; disconnected state |
| [03-launchers.html](mockups/03-launchers.html) | **Launchers**: "On the panel" and "Under More" groups, a preview of the panel's tiles, the details pane |
| [04-panels.html](mockups/04-panels.html) | **Panels**: profiles, "when it shows", a **live preview of the panel** you click to edit, the button editor with a picker for every action type, multi-step actions |
| [05-integrations.html](mockups/05-integrations.html) | **Integrations**: Slack and Claude Code with live health, settings that apply at once |
| [06-settings.html](mockups/06-settings.html) | **Settings**: connection, this PC, hotkey, KVM devices, startup and tray, advanced; **About & logs** with an in-window log viewer |
| [07-setup.html](mockups/07-setup.html) | **Setup wizard** (install from the downloaded package), its failure state, and uninstall |
| [08-dialogs.html](mockups/08-dialogs.html) | Key recorder (chords and sequences), icon picker, app picker, find KVM devices, unsaved-changes prompt |

## What's wrong today (and what fixes it)

From an inventory of the current UI (WinForms, code-built). The worst problems, each with its fix:

| Today | New design |
|---|---|
| No status anywhere except the tray colour and a tooltip | A **status flyout** on left-click, and an **Overview** page |
| Double-clicking the tray icon switches the KVM: easy to do by accident | Left-click opens the flyout; switching is a deliberate button (or the hotkey) |
| "Release stuck keys", "Send test report" give no feedback; "View log" opens a folder | Every action answers in place (inline result line or toast); logs open **in the window** |
| A failed hotkey, a bad config or a lost Pi link are only in the log; a bad config exits silently | Windows notifications with a fix-it button, and the same message on the Overview |
| appsettings.json (Pi address, token, hotkey, KVM devices) is hand-edited; device discovery is CLI only | A **Settings** page, a **hotkey recorder**, and a **Find devices** wizard |
| "Launchers & Panels" window also holds Integrations; one Save/Revert bar acts on pages you can't see; Integrations saves instantly | One window, **"DeskDashboard Agent"**. Two clear save models: documents (Launchers, Panels) get a **per-page save bar** that names what's unsaved; settings (Integrations, Settings) apply at once, like Windows Settings |
| No column headers (WinForms dark mode draws them blank) | Real lists with headers, in both themes |
| Free-text where a picker belongs: launcher ids, volume, mute, icon names; Multi actions "edit panels.json" | Typed editors for every action: launcher dropdown with icons, volume slider, mute segmented control, icon picker grid, a step list for Multi |
| Key recorder: one chord, no Win key, no sequences | Records **sequences** (`Ctrl+K, S`) and Win combos (via a low-level hook while recording) |
| "Test in 3 s" ignores the focus options | Test runs the action exactly as the panel would |
| Hidden settings: `NotifyWhenNotSelected`, `WorkingDirectory`, action timings | Shown under "Advanced" expanders, where they belong |
| Validation shows the first error in the status bar | Errors sit on the field, and the save bar says how many |
| Install and uninstall: message boxes; uninstall is CLI only | A three-step **setup wizard**, and **Uninstall** in Settings |

## Design principles

1. **Status first.** The agent exists to keep the panel right. Its first screen answers "is it working?" before anything else.
2. **Native to Windows 11.** Fluent controls, Mica, rounded corners, light and dark, Segoe UI Variable. It should look like it shipped with Windows, not like a 2005 utility.
3. **One family with the panel.** The accent is this PC's colour on the panel; previews show the panel's real tiles and buttons; the icon set is the panel's.
4. **Say what happened.** Every action ends with a visible result. Every error says what to do.
5. **Pickers, not syntax.** Nobody should need to know `shell:AppsFolder`, launcher ids or `Ctrl+Shift+M` spelling to set things up.
6. **Nothing hidden in JSON.** Anything the files hold has a place in the UI (advanced options behind expanders).

## Information architecture

```mermaid
flowchart LR
    Tray["Tray icon"] -- "left-click" --> Flyout["Status flyout"]
    Tray -- "right-click" --> Menu["Menu"]
    Flyout -- "Open agent" --> Win
    Menu -- "Open DeskDashboard Agent" --> Win
    subgraph Win["DeskDashboard Agent window"]
        direction TB
        O["Overview"] --- L["Launchers"] --- P["Panels"] --- I["Integrations"] --- S["Settings"] --- A["About & logs"]
    end
    Toast["Windows notifications"] -- "fix-it button" --> S
```

- **Tray left-click:** status flyout (both PCs, switch button, volume, what's on the panel, Slack and Claude Code at a glance).
- **Tray right-click:** Switch KVM (with its hotkey), Open DeskDashboard Agent, Release stuck keys, Send test report, Open log, Exit.
- **Window** (one instance; 1080×720 default, 800×560 minimum): a left navigation pane with Overview, Launchers, Panels, Integrations, Settings, and About & logs in the footer.

## Visual system

| Token | Light | Dark | Use |
|---|---|---|---|
| Mica base | `#F3F3F3` | `#202020` | Window background (Mica on Windows 11, solid fallback) |
| Card | `#FFFFFF` | `#2B2B2B` | Cards, list surfaces |
| Card, secondary | `#F9F9F9` | `#323232` | Nested surfaces, hover |
| Stroke | `#E5E5E5` | `#3A3A3A` | 1 px card and control borders |
| Text / secondary / tertiary | `#1A1A1A` / `#5C5C5C` / `#8A8A8A` | `#FFFFFF` / `#C5C5C5` / `#8B8B8B` | |
| Accent, Home | `#0F7FB8` | `#4FC3F7` | This PC's accent when it's Home (the panel's `--home`, darkened for light theme contrast) |
| Accent, Work | `#A35F00` | `#FFB74D` | This PC's accent when it's Work |
| Success / caution / critical | `#0F7B0F` / `#9D5D00` / `#C42B1C` | `#6CCB5F` / `#FCE100` / `#FF99A4` | Status pills, InfoBars (Windows' own values) |

- **Type:** Segoe UI Variable. Caption 12, Body 14, Body strong 14/600, Subtitle 20/600, Title 28/600.
- **Shape:** 8 px windows, flyouts, cards; 4 px controls. 1 px strokes, no heavy shadows (flyouts and menus get Windows' elevation shadow).
- **Spacing:** 4 px grid; cards 16 px padding, 4 px apart in settings lists, 24 px page margins.
- **Icons:** the panel's line set (24 px grid, 2 px stroke) at 16 and 20 px, plus a few agent-only ones.
- **Motion:** Windows defaults: flyouts slide 8 px and fade in 167 ms; page transitions are a short fade. Nothing loops.

## Behaviour notes

- **Save models.** Launchers and Panels are documents: edits collect in a draft, and a save bar appears at the bottom of *that page* ("3 unsaved changes in Panels · Revert · Save"). Leaving the page or closing the window with changes asks first. Integrations and Settings apply each change at once and say so ("Saved"). Ctrl+S saves the current page.
- **Validation.** Problems sit on the field (red border and a line of text). The save bar lists the count and jumps to the first. A new profile is created with its process already chosen (from a running app or a template), so it's never invalid on arrival.
- **Remove** is immediate, with **Undo** in the save bar (it's still a draft until Save).
- **Test** runs the real action, focus options included, after a 3-2-1 countdown in the button itself.
- **Windows notifications** (not balloons), each with one action: switch failed ("Try again"), Pi unreachable for over a minute ("Open agent"), hotkey taken ("Choose another"), config problem ("Open settings"). They're never repeated within 10 minutes.
- **Accessibility.** Every status uses an icon and a word, not colour alone. Full keyboard navigation; the panel preview has a list alternative. Contrast meets WCAG AA in both themes.

## Decisions to make

| # | Question | Recommendation |
|---|---|---|
| 1 | **UI toolkit.** WinForms can't reach this look (no Mica, no Fluent controls, dark mode is experimental). | **Avalonia 12**, the panel's toolkit: Fluent theme in light and dark, Mica on Windows 11, single-file publish, and the agent can render the **panel's real views** (context panel, launcher tiles) for its previews. Costs: a larger exe (roughly +25 MB), and the tray flyout is a borderless window we position ourselves. Alternative: WPF on .NET 10 with its built-in Fluent theme (smaller, more native, but no shared views). |
| 2 | Keep the global hotkey's default (`Ctrl+Alt+Win+K`)? | Yes, but make it editable in Settings |
| 3 | Should the agent offer to update itself when the Pi has a newer package? | Later: show "Update available" in About once the Pi reports its package version |
| 4 | Tray double-click: nothing, or open the window? | Open the window (switching stays deliberate) |

## If it goes ahead

A phase of its own (after Phase 7), roughly: shell and navigation, Overview and tray flyout, Settings (with devices and hotkey), Launchers, Panels (the largest: action editors, preview, recorder), Integrations, setup wizard; the agent's non-UI code (`AgentCore`, collectors, stores) stays as it is behind view models.
