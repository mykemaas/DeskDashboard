DeskDashboard KVM agent
=======================

Tells the DeskDashboard panel whether this PC has the KVM's keyboard and mouse, and whether it's awake,
and lets you switch the KVM with Ctrl+Alt+Win+K.

Install (or update)
  1. Unzip this whole folder anywhere (Downloads is fine).
  2. Double-click install.cmd. No admin rights are needed.
     It copies the agent to %LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent, puts this PC's settings in
     %LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json, sends a test report to the Pi, and makes the agent
     start when you sign in.
  3. A monitor icon appears in the tray (it may be under the ^ arrow):
       blue, filled  this PC has the keyboard and mouse
       grey          the other PC has them
       amber         the Pi doesn't know which PC has them
       red           the agent can't reach the Pi

Use
  Ctrl+Alt+Win+K       switch the KVM to the other PC
  Tray icon menu       Switch KVM, Release stuck keys, Send test report, Open config folder, View log, Exit

Remove
  powershell -ExecutionPolicy Bypass -File install-agent.ps1 -Uninstall

The appsettings.json in this package contains this PC's token for the Pi. Keep it to this PC.
