DeskDashboard KVM agent
=======================

Tells the DeskDashboard panel whether this PC has the KVM's keyboard and mouse, and whether it's awake,
lets you switch the KVM with Ctrl+Alt+Win+K, and runs this PC's volume and launchers from the panel.

Install (or update)
  1. Unzip this whole folder anywhere (Downloads is fine).
  2. Double-click KvmAgent.exe and confirm. No admin rights are needed.
     It copies itself to %LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent, puts this PC's settings in
     %LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json, sends a test report to the Pi, and makes the agent
     start when you sign in (a Task Scheduler task for your user).
  3. A monitor icon appears in the tray (it may be under the ^ arrow):
       blue, filled  this PC has the keyboard and mouse
       grey          the other PC has them
       amber         the Pi doesn't know which PC has them
       red           the agent can't reach the Pi

Use
  Ctrl+Alt+Win+K       switch the KVM to the other PC
  Tray icon menu       Switch KVM, Launchers & Panels…, Release stuck keys, Send test report, Open config folder,
                       View log, Exit

Slack and Claude Code (tray icon → Launchers & Panels… → Integrations)
  Slack       shows this PC's Slack DMs and mentions on the panel, read from the notifications Slack shows here.
              Message text stays on this PC unless you turn previews on.
  Claude Code Connect adds ddstatus.exe (in this package) as Claude Code's status line, so the panel can show your
              usage; your own status line keeps running behind it. Disconnect restores your settings
              (a backup is kept as %USERPROFILE%\.claude\settings.json.ddbak).

Remove
  From a command prompt:  "%LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent\KvmAgent.exe" uninstall
  (then delete that folder).

Work laptops: if endpoint protection or company policy blocks the agent, ask IT to approve KvmAgent.exe (and
ddstatus.exe) and the folder above rather than working around it.

The appsettings.json in this package contains this PC's token for the Pi. Keep it to this PC.
