# 11: Context Panels

## Goal

When you're in a particular app on the **selected PC**, a matching panel of buttons **slides in** on the dashboard. For example:

- **StarCraft II (single-player):** buttons for the **cheat codes** (god mode, resources, no fog, instant win, …)
- **Zoom meeting:** mute and unmute, video, record, chat, participants, share, raise hand, reactions
- **Slack huddle:** mute, camera, leave ([Slack huddle profile](#slack-huddle-profile)). Slack *notifications* are covered in [12-slack.md](12-slack.md).
- **Microsoft Teams meeting or call:** mute, camera, share, raise hand, background blur, leave. An optional second panel shows **Accept / Decline** for an incoming call ([Teams](#microsoft-teams-profiles)).
- *(More examples you could build)* VS Code: build, run tests, debug, terminal. OBS: start or stop recording, switch scenes.

When you leave the app, the panel slides away and the normal dashboard returns.

A big advantage: the touchscreen is a **separate device**, so tapping it never steals keyboard focus from the game or app. The keystrokes land in the window you're already using.

## Where things live

Panels are **configured on each PC**, just like launchers (see [05](05-kvm-agent.md#program-launchers-separate-for-each-pc)). Home and Work have their own panels. The Pi only displays buttons and sends "button X was tapped".

```mermaid
sequenceDiagram
    participant App as App on PC (e.g. Zoom)
    participant Agent as KvmAgent on PC
    participant Pi as Pi (hub + ContextPanelService)
    participant UI as Dashboard UI
    actor You

    App->>Agent: Foreground or window change (SetWinEventHook)
    Agent->>Agent: Match panels.json profiles locally<br/>(process, title, mode, priority, 1.5 s debounce)
    Agent->>Pi: ActiveProfileChanged(zoom-meeting: labels, icons)
    Pi->>UI: Slide in panel, if this is the selected PC
    You->>UI: Tap "Mute"
    UI->>Pi: Tap on zoom-meeting / mute
    Pi->>Agent: InvokeButton(zoom-meeting, mute)
    Agent->>Agent: Re-check profile still active<br/>and its window still in front
    alt still matches
        Agent->>App: SendInput Alt+A
        Agent-->>Pi: Ok
        Pi-->>UI: Show ✓
    else focus changed
        Agent-->>Pi: NotForeground (nothing sent)
        Pi-->>UI: Show ⚠
    end
    App->>Agent: Meeting window closes
    Agent->>Pi: ActiveProfileChanged(none)
    Pi->>UI: Slide panel away
```

- **Matching happens on the PC.** Window titles and process names never leave the PC. Only "profile `zoom-meeting` is active", with its button labels and icons, is sent.
- **Only the selected PC's panel is shown**, because that's the PC your keyboard is on. Switch the KVM, and the panel follows that PC's active profile.

## Profile definition (`panels.json`, beside `launchers.json` in `%LOCALAPPDATA%\DeskDashboard\KvmAgent`)

**As built (Phase 5):** the agent's `Panels/` folder ([phase-5 § 5.2–5.4](phases/phase-5-context-panels.md)). Besides the fields below, a profile takes `HeaderNote` and `Hint` (one header line each), and an action takes `FocusSettleMs`. Button icons are the panel's built-in names (the `IconXxx` set in `Icons.axaml`, e.g. `mic-off`, `share`, `users`, `gem`), an emoji, or a PNG file (`custom:x.png`, relative to the config folder). The starter templates are embedded in the agent and imported from the editor (Add ▾). `KvmAgent panels --watch` shows the matching live.

```json
{
  "Profiles": [
    {
      "Id": "zoom-meeting",
      "Name": "Zoom",
      "Match": {
        "Process": "Zoom.exe",
        "WindowTitle": "^(Zoom Meeting|Zoom Webinar)",
        "Mode": "WindowExists"
      },
      "Priority": 100,
      "Buttons": [
        { "Id": "mute",   "Label": "Mute",         "Icon": "mic-off",  "Action": { "Keys": "Alt+A" } },
        { "Id": "video",  "Label": "Video",        "Icon": "video",    "Action": { "Keys": "Alt+V" } },
        { "Id": "share",  "Label": "Share",        "Icon": "screen",   "Action": { "Keys": "Alt+S" } },
        { "Id": "chat",   "Label": "Chat",         "Icon": "chat",     "Action": { "Keys": "Alt+H" } },
        { "Id": "people", "Label": "Participants", "Icon": "people",   "Action": { "Keys": "Alt+U" } },
        { "Id": "record", "Label": "Record",       "Icon": "record",   "Action": { "Keys": "Alt+R" } },
        { "Id": "hand",   "Label": "Raise hand",   "Icon": "hand",     "Action": { "Keys": "Alt+Y" } },
        { "Id": "leave",  "Label": "Leave",        "Icon": "phone-off","Action": { "Keys": "Alt+Q" }, "Confirm": true, "Style": "Danger" }
      ]
    },
    {
      "Id": "sc2-cheats",
      "Name": "StarCraft II Cheats",
      "Match": { "Process": "SC2_x64.exe", "Mode": "Foreground" },
      "Priority": 50,
      "Game": true,
      "Groups": [
        { "Name": "Combat", "Buttons": [
          { "Id": "god",     "Label": "God mode",      "Icon": "shield",  "Action": { "Chat": "TerribleTerribleDamage" }, "Toggle": true },
          { "Id": "fog",     "Label": "No fog",        "Icon": "eye",     "Action": { "Chat": "TookTheRedPill" },         "Toggle": true },
          { "Id": "cool",    "Label": "No cooldowns",  "Icon": "bolt",    "Action": { "Chat": "HanShotFirst" },           "Toggle": true },
          { "Id": "heal",    "Label": "Fast heal",     "Icon": "heart",   "Action": { "Chat": "ImADoctorNotARoachJim" },  "Toggle": true }
        ]},
        { "Name": "Economy", "Buttons": [
          { "Id": "min",     "Label": "+5000 minerals","Icon": "custom:minerals.png", "Action": { "Chat": "SpectralTiger" } },
          { "Id": "gas",     "Label": "+5000 gas",     "Icon": "custom:gas.png",      "Action": { "Chat": "RealMenDrillDeep" } },
          { "Id": "both",    "Label": "+5000 both",    "Icon": "coins",   "Action": { "Chat": "WhoRunBartertown" } },
          { "Id": "free",    "Label": "Free units",    "Icon": "tag",     "Action": { "Chat": "MoreDotsMoreDots" },       "Toggle": true },
          { "Id": "supply",  "Label": "No supply",     "Icon": "house",   "Action": { "Chat": "Bunker55AliveInside" },    "Toggle": true }
        ]},
        { "Name": "Tech", "Buttons": [
          { "Id": "tech",    "Label": "All tech",      "Icon": "tree",    "Action": { "Chat": "SoSayWeAll" } },
          { "Id": "upg",     "Label": "All upgrades",  "Icon": "up",      "Action": { "Chat": "IAmIronMan" } },
          { "Id": "fast",    "Label": "Fast build",    "Icon": "clock",   "Action": { "Chat": "CatFoodForPrawnGuns" },    "Toggle": true }
        ]},
        { "Name": "Game", "Buttons": [
          { "Id": "win",     "Label": "Win now",       "Icon": "trophy",  "Action": { "Chat": "WhatIsBestInLife" },       "Confirm": true, "Style": "Danger" },
          { "Id": "lose",    "Label": "Lose now",      "Icon": "flag",    "Action": { "Chat": "LetsJustBugOutAndCallItEven" }, "Confirm": true, "Style": "Danger" },
          { "Id": "nowin",   "Label": "Keep playing",  "Icon": "infinity","Action": { "Chat": "TyuHasLeftTheGame" } },
          { "Id": "nodef",   "Label": "Never lose",    "Icon": "life",    "Action": { "Chat": "NeverGiveUpNeverSurrender" } },
          { "Id": "song",    "Label": "Terran Up the Night", "Icon": "music", "Action": { "Chat": "OverEngineeredCodPiece" } }
        ]},
        { "Name": "Story", "Buttons": [
          { "Id": "credits", "Label": "+5M credits",   "Icon": "coins",   "Action": { "Chat": "WhySoSerious" } },
          { "Id": "missions","Label": "All missions",  "Icon": "map",     "Action": { "Chat": "LeaveYourSleep" } },
          { "Id": "research","Label": "All research",  "Icon": "flask",   "Action": { "Chat": "HoradricCube" } },
          { "Id": "cine",    "Label": "Cinematics",    "Icon": "film",    "Action": { "Chat": "EyeOfSauron" } },
          { "Id": "news",    "Label": "UNN news",      "Icon": "tv",      "Action": { "Chat": "StayClassyMarSara" } }
        ]}
      ]
    }
  ]
}
```

Zoom's shortcuts can be checked or changed in Zoom → Settings → Keyboard Shortcuts.

### Microsoft Teams profiles

Teams needs two things Zoom doesn't. Both are described under [Match rules](#match-rules) and [Action types](#action-types-shared-with-launchers):

- **`MicInUse`** to detect that you're in a meeting or call. The main window and the meeting window are both `ms-teams.exe`, and their titles are too varied to tell apart reliably.
- **`"Focus": "Profile"`** on buttons. Teams has no global shortcuts, so the agent brings the meeting window to the front, sends the keys, and gives focus back.

These two profiles go in the same `Profiles` array as Zoom's:

```json
{
  "Id": "teams-meeting",
  "Name": "Teams",
  "Match": { "Process": "ms-teams.exe", "Mode": "WindowExists", "MicInUse": true },
  "Priority": 100,
  "Buttons": [
    { "Id": "mute",  "Label": "Mute",       "Icon": "mic-off",   "Action": { "Keys": "Win+Alt+K" } },
    { "Id": "cam",   "Label": "Camera",     "Icon": "video",     "Action": { "Keys": "Ctrl+Shift+O", "Focus": "Profile", "RestoreFocus": true } },
    { "Id": "share", "Label": "Share",      "Icon": "screen",    "Action": { "Keys": "Ctrl+Shift+E", "Focus": "Profile" } },
    { "Id": "hand",  "Label": "Raise hand", "Icon": "hand",      "Action": { "Keys": "Ctrl+Shift+K", "Focus": "Profile", "RestoreFocus": true } },
    { "Id": "blur",  "Label": "Blur",       "Icon": "blur",      "Action": { "Keys": "Ctrl+Shift+P", "Focus": "Profile", "RestoreFocus": true } },
    { "Id": "leave", "Label": "Leave",      "Icon": "phone-off", "Action": { "Keys": "Ctrl+Shift+H", "Focus": "Profile" }, "Confirm": true }
  ]
},
{
  "Id": "teams-incoming",
  "Name": "Incoming Teams call",
  "Match": { "Process": "ms-teams.exe", "WindowTitle": "🔬 set in the Phase 5 spike", "Mode": "WindowExists" },
  "Priority": 150,
  "NotifyWhenNotSelected": true,
  "Buttons": [
    { "Id": "video",   "Label": "Accept with video", "Icon": "video",     "Style": "Positive", "Action": { "Keys": "Ctrl+Shift+A", "Focus": "Profile" } },
    { "Id": "audio",   "Label": "Accept audio",      "Icon": "phone",     "Style": "Positive", "Action": { "Keys": "Ctrl+Shift+S", "Focus": "Profile" } },
    { "Id": "decline", "Label": "Decline",           "Icon": "phone-off", "Style": "Danger",   "Action": { "Keys": "Ctrl+Shift+D", "Focus": "Profile" } }
  ]
}
```

- **Mute uses `Win+Alt+K`.** This is Windows 11's system-wide mute shortcut for apps that support the taskbar microphone integration, which new Teams does. It works without focusing Teams, so muting never pulls you out of the window you're in. The fallback is `Ctrl+Shift+M` with `"Focus": "Profile"`.
- Share and Leave don't restore focus: Share opens Teams' share picker, and after Leave there's nothing left to return to.
- **The incoming-call profile is optional** and comes after the spike. It needs a reliable way to detect the call notification, either a window title or UI Automation. Its priority (150) beats the meeting profile, so an incoming call during a meeting still shows Accept / Decline. Decline doesn't use `Confirm`: declining by mistake costs little, and waiting for a second tap would let the call ring out.
- **`NotifyWhenNotSelected`:** panels normally appear only for the selected PC. With this flag, a call ringing on the *other* PC marks that PC's KVM button ("Teams call ringing · tap to switch") and shows a toast. Tapping switches the KVM, and the call panel appears.
- The shortcuts are the defaults in new Teams (`ms-teams.exe`) on Windows. 🔬 Verify each one in the Phase 5 spike. Classic Teams (`Teams.exe`) is retired and not supported.
- Not in the template: chat, participants and reactions don't have dependable default shortcuts in new Teams. Add them later with UI Automation if they're wanted.

**StarCraft II cheat codes:**
- The codes come from Blizzard's official list (Wings of Liberty era, published 2010). They work in **single-player only**.
- Using any cheat (except `OverEngineeredCodPiece`) **disables achievements** until you start a new campaign or load an earlier save. The panel shows this as a one-line note in its header.
- **Verified 2026-11-25 (Phase 5):** typed by the agent as scan codes at a 10 ms character delay from a normal-privilege agent, every button worked on Home (which campaigns were tried wasn't recorded).
- 🔬 Verify each code still works in the current client. Some may differ in the Heart of the Swarm and Legacy of the Void campaigns. Since codes live in `panels.json` on the PC, fixing or adding one is just an edit there.
- Buttons marked **`Toggle`** (god mode, fog and others) are switched off by entering the same code again. The panel shows a "toggles" badge on those buttons. It can't read the game's actual state, so it doesn't track whether they're currently on.
- Instant win and instant loss use **`Confirm`**, so a stray tap can't end a mission.

### Slack huddle profile

Slack is open all day, so the huddle profile uses `MicInUse` (like Teams) to appear only while you're actually in a huddle. Notifications are separate: see [12-slack.md](12-slack.md).

```json
{
  "Id": "slack-huddle",
  "Name": "Slack huddle",
  "Match": { "Process": "slack.exe", "Mode": "WindowExists", "MicInUse": true },
  "Priority": 90,
  "Buttons": [
    { "Id": "mute",   "Label": "Mute",   "Icon": "mic-off",   "Action": { "Keys": "Ctrl+Shift+Space", "Focus": "Profile", "RestoreFocus": true } },
    { "Id": "camera", "Label": "Camera", "Icon": "video",     "Action": { "Keys": "Ctrl+Shift+V",     "Focus": "Profile", "RestoreFocus": true } },
    { "Id": "leave",  "Label": "Leave",  "Icon": "phone-off", "Action": { "Keys": "Ctrl+Alt+Shift+H", "Focus": "Profile" }, "Confirm": true, "Style": "Danger" }
  ]
}
```

- 🔬 The huddle shortcuts are from memory of Slack's keyboard-shortcut list and must be verified in the Phase 5B spike, including whether they work from any Slack window or only from the huddle window.
- Priority 90 sits below Zoom and Teams (100), so a Zoom or Teams call wins if you're somehow in both.
- Slack can't be muted with `Win+Alt+K` unless it supports Windows 11's call-mute integration. 🔬 Check that too; if it does, mute can skip the focus switch, as with Teams.

### Groups

A profile can either have a flat `Buttons` list (like Zoom), or **`Groups`**. Each group becomes a **tab** along the panel's top edge (Combat · Economy · Tech · Game · Story), and the panel remembers the last tab you used for each profile. With 320 px of height, about 5–6 large buttons fit per tab, which keeps every button big enough to hit without looking.

### Match rules

- **`Process`:** the exe name of the window's process (case-insensitive). Required.
- **`WindowTitle`:** an optional regex. Use it, for example, to show the Zoom panel only during meetings, not in the Zoom home window.
- **`Mode`:**
  - `Foreground`: the profile is active only while the app's window is focused. Good for games and editors.
  - `WindowExists`: the profile is active while a matching window exists anywhere. Good for Zoom: you keep the mute button while you're in VS Code during a call.
- **`MicInUse`** (optional, default `false`): the profile is active only while the app is using the microphone. The agent reads Windows' microphone privacy records (`HKCU\…\CapabilityAccessManager\ConsentStore\microphone`: an app is in use while its `LastUsedTimeStop` is `0`). This is the "you're in a call" signal for Teams, and it works for any calling app. Teams keeps the microphone open while you're muted in a call, so muting doesn't hide the panel. 🔬 Verify this in the Phase 5 spike.
- **`Priority`:** chooses between several matching profiles. For example, Zoom (`WindowExists`, 100) beats VS Code (`Foreground`, 50) during a meeting. When two profiles have the same priority (Zoom and Teams both open), the one whose window was most recently in the foreground wins.
- **Debounce (~1.5 s):** quick Alt-Tabs don't make the panel flicker in and out.

### Action types (shared with launchers)

Launchers and panel buttons share one **action model** on the agent:

| Action | Example | Notes |
|---|---|---|
| `Keys` | `"Ctrl+Shift+M"`, `"Alt+A"`, or a sequence: `"4, V, Shift+Click"` | Sent with `SendInput` to the foreground window. Options: `"DelayMs"` between steps, `"UseScanCodes": true` (needed by many games). |
| `Text` | `"Text": "gg wp"` | Types a string |
| `Chat` | `"Chat": "TerribleTerribleDamage"` | Opens the game's chat box, types the text, and submits it: **Enter → text → Enter**. Options: `"OpenKey"`/`"SubmitKey"` (default Enter), `"CharDelayMs"` (default 10), `"OpenDelayMs"` (default 80, giving the chat box time to open). Used for game cheat codes and console commands. |
| `Launch` | `"Launch": "vscode"` | Runs one of the PC's own launchers |
| `Volume` / `Mute` | `"Mute": "toggle"` | Same as the PC Controls widget |
| `Url` | `"Url": "https://…"` | Opens in the default browser |
| `Multi` | a list of actions | Small, fixed sequences only; there are **no loops or timers** |

**As built (Phase 4):** `AgentAction` in the agent parses exactly this shape (one type key plus options) and `ActionRunner` runs Keys, Text, Chat, Launch, Url, Volume, Mute and Multi (at most 16 steps, no nesting, stops at the first failure); every action ends in a `CommandResult`. Scan-code input exists for Keys/Text/Chat (`UseScanCodes`). **Phase 5** added the focus options below, applied by the panel service (not the runner), and `"Game": true` turns on scan codes for every input step.

**Foreground check, as built:** the "window still in front" check applies to `Foreground` profiles and after `"Focus": "Profile"`. A `WindowExists` profile without `Focus` sends wherever focus is: that's the point of Zoom's global shortcuts and `Win+Alt+K`. Every tap also re-checks that the profile still matches at that moment, not just that it was the last one published.

**Focus options** (for `Keys`, `Text` and `Chat`), used by apps whose shortcuts only work while their window is focused, like Teams:

| Option | Meaning |
|---|---|
| `"Focus": "Profile"` | Before sending, bring the profile's window to the front: the window of the matched process that was most recently in the foreground. A minimised window is restored first. |
| `"RestoreFocus": true` | After sending, give focus back to the window that had it before (and minimise the app's window again if it was minimised). Waits `FocusSettleMs` (default 150) before sending and before restoring. |

Before sending any keys, the agent **checks the profile is still active and its window is still the foreground window**. If not, it refuses, so a late tap can't type into the wrong app. With `"Focus": "Profile"`, the agent checks after it focuses the window instead. If Windows doesn't let the window come to the front, the agent refuses with `NotForeground`, and nothing is typed.

Taking focus is an exception to "the panel never steals focus", so it's only used where the app gives no alternative. Windows restricts which processes may bring a window to the front, so the agent uses the documented workarounds (it has just received input from the hub, and it attaches to the foreground thread's input). 🔬 The Phase 5 spike confirms this works reliably on Windows 11.

## Panel UI on the dashboard

```
 normal dashboard                                    Zoom becomes active on the selected PC
┌─────────┬───────────────────┬────────┐            ┌─────────┬──────────────────────────────┐
│  10:42  │  ☀ 72°  Sunny …   │ ▶ HOME │   ──────►  │  10:42  │ ZOOM ◀  [🎤][📹][🖥][💬][👥][⏺][✋][📞] │
│   AM    │                   │  WORK  │  slides in │   AM    │        (big touch buttons)    │
└─────────┴───────────────────┴────────┘ from right └─────────┴──────────────────────────────┘
```

- **Slide-in** from the right edge (about 250 ms ease-out). It covers everything except the clock by default. The width is configurable: `Wide` (everything but the clock), `Half`, or `Full`.
- **Buttons:** large (at least 120×120 px on a 320 px-high panel), with an icon and label. Wide panels show up to 8–10 buttons; more than that pages horizontally with a swipe.
- **Header tab** shows the profile name and PC ("Zoom · Work"):
  - Tap ◀ to **minimise** the panel to a thin edge tab, and tap the tab to bring it back.
  - **Swipe right** to dismiss it until the app is left and re-entered.
- **Tap feedback:** a press animation, then ✓ on success or ⚠ if the agent refused (for example, the app was no longer focused).
- **Buttons marked `"Confirm": true`** (such as Leave meeting) need a second tap within 2 s.
- **Rules:**
  - The panel auto-hides when the profile deactivates.
  - Overlays (weather detail and others) close when a context panel arrives.
  - If the screen is off, an arriving panel **wakes it**.
- **Dashboard-side settings** (in the admin site) are display-only: enable or disable panels globally, slide-in width, and auto-show vs. "show tab only".

## Configuring panels on each PC

Use the agent's tray menu → **"Panels…"**. The same small editor window also handles launchers. It lets you:

- **Create a profile from the running app:** pick a running app, and the match rule (process name, optional title regex) is filled in for you.
- **Edit buttons:** label; icon (built-in icon set, emoji, or a custom PNG); and action.
- **Record keys:** press the key combo, and it's captured into `Keys`. You can also type it.
- **Test** a button against the current foreground app.
- **Starter templates** ship with the agent: **Zoom**, **Microsoft Teams**, **VS Code**, and **StarCraft II Cheats** (the full set above). Import one and adjust it.
- Changes save to `panels.json` and are pushed to the Pi live.

## StarCraft II and games: caveats

- **Typing into games:** many games read raw keyboard input and ignore Unicode text injection. For profiles marked `"Game": true`, `Keys`, `Text` and `Chat` send **hardware scan codes** (`KEYEVENTF_SCANCODE`). Each character is mapped through the current keyboard layout (`VkKeyScanEx` → `MapVirtualKeyEx`), with Shift for capitals.
  - SC2 cheat codes aren't case-sensitive, but they're typed as written anyway.
  - 🔬 Phase 5 spike: confirm SC2 accepts typed chat from the agent at a 10 ms character delay.
- **Elevation (UIPI):** if the game runs as administrator, a normal-privilege agent **can't** send it input. Run SC2 normally (the default), or run the agent elevated (an install option, off by default).
- **Single-player use:** you play casual single-player, where cheats are an official feature, so there are no ranked or ToS concerns for this panel. Cheats don't work in multiplayer anyway. The agent still has **no loops or timers**: one tap means one action.

## Zoom: caveats and later improvements

- Zoom's shortcuts normally act on the Zoom window. Turn on **"Enable Global Shortcut"** for mute, video and similar in Zoom's keyboard-shortcut settings, so the buttons work even when Zoom isn't focused. That's why the Zoom profile uses `WindowExists`.
- **v1 buttons are stateless toggles.** The panel doesn't know whether you're currently muted.
- **v2 (spike):** read the actual mute and video state.
  - Option one: read the Zoom meeting window's controls with **UI Automation**. Works, but may break when Zoom updates.
  - Option two: use Windows 11's call-mute integration, if Zoom supports it.
  - The mute button would then show red when muted.

## Microsoft Teams: caveats

- **No global shortcuts.** Unlike Zoom, Teams' meeting shortcuts only work when a Teams window is focused, and there's no setting to change that. So the template uses `Win+Alt+K` for mute (system-wide) and `"Focus": "Profile"` for everything else.
  - You'll see a brief focus switch to Teams and back, roughly 300 ms, when you tap Camera, Raise hand or Blur.
  - Share and Leave leave Teams in front, which is what you want.
- **Which window gets the keys:** the most recently focused `ms-teams.exe` window. That's normally the meeting window. If the meeting is in the main window (Teams' "compact" mode), the shortcuts still work, because Teams applies them to the active call from either window. 🔬 Verify.
- **Detecting a meeting:** `MicInUse` rather than window titles. Teams' titles vary with the meeting name, language and version. The side effect: a Teams *mic test* in Settings also shows the panel for a moment, which is harmless.
- **v1 buttons are stateless toggles**, as with Zoom. Windows 11 shows Teams' mute state in the taskbar microphone icon, but there's no public API for reading it.
- **v2 (spike):** read mute, camera and hand state from the meeting window with **UI Automation**, then show the Mute button red when muted. This is the same approach and the same fragility as for Zoom.
- **Later: push-to-talk.** Teams supports holding `Ctrl+Space` to unmute temporarily. A panel button that holds the keys while your finger is down would need a new `Hold` action (key-down on press, key-up on release) and press/release messages from the Pi. Not in v1.

## Contract additions

```csharp
record PanelProfileDto(string ProfileId, string Name, string MachineId,
                       IReadOnlyList<PanelButtonDto> Buttons, PanelPresentation Presentation);
record PanelButtonDto(string Id, string Label, string IconKey, bool Confirm, bool Toggle,
                      PanelButtonStyle Style = PanelButtonStyle.Default);   // icons sent once, cached by hash
enum PanelButtonStyle { Default, Positive, Danger }   // Positive: Accept call; Danger: Leave, Decline, Win now
// PanelProfileDto also carries optional Groups: IReadOnlyList<(string Name, IReadOnlyList<PanelButtonDto> Buttons)>
// and an optional HeaderNote ("Cheats disable achievements")

// Agent → Pi (hub):  ActiveProfileChanged(PanelProfileDto?)   ProfilesUpdated(icons…)
// Pi → Agent (hub):  InvokeButton(profileId, buttonId) → InvokeResult { Ok | NotActive | NotForeground | Error }
```
