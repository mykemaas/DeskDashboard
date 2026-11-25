@echo off
rem Installs (or updates) the DeskDashboard KVM agent for this user from this folder. No admin rights needed.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-agent.ps1" %*
pause
