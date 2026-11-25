<#
.SYNOPSIS
    Installs, updates or removes the DeskDashboard KVM agent for the current user (plan/05-kvm-agent.md § Install and update).

.DESCRIPTION
    No admin rights needed. Copies KvmAgent.exe to %LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent, puts the config in
    %LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json, registers a Task Scheduler task that starts the agent at
    logon (restarting it every minute if it exits), and starts it. If Task Scheduler is blocked (company policy), it
    falls back to a shortcut in the Startup folder.

    The package downloaded from the admin site's KVM page holds this script, KvmAgent.exe and that PC's
    appsettings.json side by side: run install.cmd (or this script) from the unzipped folder.

.EXAMPLE
    .\install-agent.ps1                                  # install or update from this folder
    .\install-agent.ps1 -ConfigPath .\kvmagent-work.appsettings.json
    .\install-agent.ps1 -Uninstall                       # remove the task and the exe (keeps the config)
#>
[CmdletBinding()]
param(
    [string]$ConfigPath,
    [switch]$Uninstall,
    [switch]$RemoveConfig,
    [switch]$NoStart
)

$ErrorActionPreference = "Stop"
$taskName = "DeskDashboard KVM agent"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\DeskDashboard\KvmAgent"
$configDir = Join-Path $env:LOCALAPPDATA "DeskDashboard\KvmAgent"
$installedExe = Join-Path $installDir "KvmAgent.exe"
$installedConfig = Join-Path $configDir "appsettings.json"
$shortcut = Join-Path ([Environment]::GetFolderPath("Startup")) "DeskDashboard KVM agent.lnk"

function Stop-Agent {
    try { Stop-ScheduledTask -TaskName $taskName -ErrorAction Stop } catch { }
    Get-Process KvmAgent -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } |
        Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

if ($Uninstall) {
    Write-Host "Removing the DeskDashboard KVM agent..."
    Stop-Agent
    try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop; Write-Host "  task removed" } catch { }
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force; Write-Host "  startup shortcut removed" }
    if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force; Write-Host "  $installDir removed" }
    if ($RemoveConfig -and (Test-Path $configDir)) { Remove-Item $configDir -Recurse -Force; Write-Host "  $configDir removed" }
    Write-Host "Done."
    return
}

# ---- Sources -------------------------------------------------------------------------------------------------------
$sourceExe = Join-Path $PSScriptRoot "KvmAgent.exe"
if (-not (Test-Path $sourceExe)) { throw "KvmAgent.exe isn't next to this script ($PSScriptRoot). Unzip the whole package first." }
if (-not $ConfigPath) {
    $candidate = Get-ChildItem $PSScriptRoot -Filter "*appsettings.json" -File | Select-Object -First 1
    if ($candidate) { $ConfigPath = $candidate.FullName }
}
if (-not $ConfigPath -and -not (Test-Path $installedConfig)) {
    throw "No config: download this PC's agent package (or config) from the admin site's KVM page."
}

# Files downloaded from the Pi carry the mark of the web; SmartScreen would block the exe.
Get-ChildItem $PSScriptRoot -File | Unblock-File -ErrorAction SilentlyContinue

# ---- Copy ----------------------------------------------------------------------------------------------------------
Write-Host "Installing the DeskDashboard KVM agent for $env:USERNAME..."
Stop-Agent
New-Item -ItemType Directory -Force $installDir, $configDir | Out-Null
Copy-Item $sourceExe $installedExe -Force
Write-Host "  exe:    $installedExe ($((Get-Item $installedExe).VersionInfo.ProductVersion))"
if ($ConfigPath) {
    $resolved = (Resolve-Path $ConfigPath).Path
    if ($resolved -ne $installedConfig) {
        if (Test-Path $installedConfig) { Copy-Item $installedConfig "$installedConfig.bak" -Force }
        Copy-Item $resolved $installedConfig -Force
    }
}
$config = (Get-Content $installedConfig -Raw | ConvertFrom-Json).Agent
Write-Host "  config: $installedConfig (this PC is '$($config.MachineId)', reporting to $($config.DashboardUrl))"

# ---- Check it can reach the Pi -------------------------------------------------------------------------------------
Write-Host "  testing..."
$test = & $installedExe test 2>&1 | Out-String
Write-Host (($test -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { "    $_" }) -join "`n")
if ($LASTEXITCODE -ne 0) { Write-Warning "The test report didn't get through. The agent is installed anyway and keeps retrying; check the Pi's address and token." }

# ---- Start at logon ------------------------------------------------------------------------------------------------
$registered = $false
try {
    $user = if ($env:USERDOMAIN) { "$env:USERDOMAIN\$env:USERNAME" } else { $env:USERNAME }
    $action = New-ScheduledTaskAction -Execute $installedExe -WorkingDirectory $installDir
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    # Laptops: keep running on battery; no 72 h time limit; restart every minute if it exits.
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal `
        -Description "Reports this PC's KVM and power state to the DeskDashboard Pi; Ctrl+Alt+Win+K switches the KVM." -Force | Out-Null
    $registered = $true
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
    Write-Host "  starts at logon: Task Scheduler task '$taskName'"
} catch {
    Write-Warning "Couldn't register a scheduled task ($($_.Exception.Message)). Using a Startup-folder shortcut instead."
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($shortcut)
    $link.TargetPath = $installedExe
    $link.WorkingDirectory = $installDir
    $link.Description = "DeskDashboard KVM agent"
    $link.Save()
    Write-Host "  starts at logon: $shortcut"
}

if (-not $NoStart) {
    if ($registered) { Start-ScheduledTask -TaskName $taskName } else { Start-Process $installedExe -WorkingDirectory $installDir }
    Start-Sleep 2
    $running = Get-Process KvmAgent -ErrorAction SilentlyContinue
    if ($running) { Write-Host "  running (look for the monitor icon in the tray; hotkey Ctrl+Alt+Win+K)" } else { Write-Warning "The agent didn't start. Logs: $configDir\logs" }
}
Write-Host "Done. To remove it: .\install-agent.ps1 -Uninstall"
